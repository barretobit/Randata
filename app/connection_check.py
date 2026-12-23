"""Connection check: tries several ways of reaching the database server from this host.

Used by `GET /finance/admin/database/check` to find out where a connection
fails and whether another way of connecting works. It works below the MySQL
driver, on plain sockets, because a connection that never opens fails before
any driver, pool or login setting matters. It changes nothing in the database.
"""

import socket
import time
from datetime import datetime, timezone

import requests
from sqlalchemy import text
from sqlalchemy.engine import make_url

from . import db
from .config import DATABASE_URL
from .logging_config import get_logger

logger = get_logger("connection_check")

STANDARD_TIMEOUT_SECONDS = 10
PATIENT_TIMEOUT_SECONDS = 30
SMALL_SEGMENT_BYTES = 1200
# A public MySQL server (UCSC Genome Browser, Germany) that shows whether port
# 3306 works from this host at all. Only its greeting is read, without a login.
COMPARISON_HOST = "genome-euro-mysql.soe.ucsc.edu"
OUTBOUND_ADDRESS_URL = "https://checkip.amazonaws.com"


def _milliseconds_since(start: float) -> int:
    return round((time.monotonic() - start) * 1000)


def _check_socket(host, port, timeout=STANDARD_TIMEOUT_SECONDS, segment_bytes=None, expect_greeting=True) -> dict:
    """Open one connection and, for a MySQL server, wait for its greeting.

    `failed_at` tells the two failures apart: "connect" means the connection
    never opened, "greeting" means it opened but was closed or stayed silent.
    """
    result = {
        "started_at": datetime.now(timezone.utc).isoformat(), "target": f"{host}:{port}", "local_port": None,
        "success": False, "failed_at": "connect", "connect_ms": None, "total_ms": None, "error": None,
    }
    start = time.monotonic()
    try:
        address = socket.getaddrinfo(host, port, socket.AF_INET, socket.SOCK_STREAM)[0][4]
        result["target"] = f"{host} ({address[0]}):{port}"
        with socket.socket(socket.AF_INET, socket.SOCK_STREAM) as connection:
            connection.settimeout(timeout)
            if segment_bytes is not None:
                connection.setsockopt(socket.IPPROTO_TCP, socket.TCP_MAXSEG, segment_bytes)
            connection.connect(address)
            result["connect_ms"] = _milliseconds_since(start)
            result["local_port"] = connection.getsockname()[1]
            if expect_greeting:
                result["failed_at"] = "greeting"
                if not connection.recv(1024):
                    raise ConnectionError("closed by the other side before the greeting")
        result["success"], result["failed_at"] = True, None
    except OSError as error:
        result["error"] = f"{type(error).__name__}: {error}"
    result["total_ms"] = _milliseconds_since(start)
    return result


def _check_login() -> dict:
    """Connect exactly as Randata does: same engine, driver and credentials."""
    result = {"started_at": datetime.now(timezone.utc).isoformat(), "success": False, "error": None}
    start = time.monotonic()
    try:
        with db.engine.connect() as connection:
            connection.execute(text("SELECT 1"))
        result["success"] = True
    except Exception as error:
        # `orig` is the driver's own message, without SQLAlchemy's additions.
        result["error"] = str(getattr(error, "orig", None) or error)
    result["total_ms"] = _milliseconds_since(start)
    return result


def _outbound_address() -> str | None:
    """The public address this request left from; another connection may use another one."""
    try:
        response = requests.get(OUTBOUND_ADDRESS_URL, timeout=STANDARD_TIMEOUT_SECONDS)
        response.raise_for_status()
        return response.text.strip()
    except requests.RequestException:
        return None


def _conclusion(checks: dict) -> str:
    succeeded = {name for name, check in checks.items() if check["success"]}
    if "randata_login" in succeeded:
        return "Randata reaches the database."
    if "database_standard" in succeeded:
        return "The database server answers, but Randata's login fails: see the randata_login error."
    if "database_small_packets" in succeeded:
        return "Only smaller packets got through: connecting with a smaller segment size may help."
    if "database_patient" in succeeded:
        return "Only the longer wait got through: a longer connect_timeout may help."
    if "comparison_mysql_server" not in succeeded:
        return "Neither MySQL server can be reached: port 3306 is probably blocked on the way out of this host."
    if "database_server_web_port" in succeeded:
        return "Port 3306 works from this host, and so does the database server's web port: only port 3306 " \
               "of the database server fails. No connection setting tried here helps."
    return "Port 3306 works from this host, but nothing on the database server can be reached. " \
           "No connection setting tried here helps."


def _log_report(report: dict) -> None:
    """One line for the conclusion and one per check, so the server log stays readable."""
    logger.info(
        "Database connection check: %s Outbound address of this host: %s.",
        report["conclusion"], report["outbound_address"] or "unknown",
    )
    for name, check in report["checks"].items():
        outcome = "succeeded" if check["success"] else f"failed ({check['error']})"
        logger.info(
            "Database connection check, %s: %s after %d ms, target %s.",
            name, outcome, check["total_ms"], check.get("target", "Randata's own login"),
        )


def check_database_connection() -> dict:
    """Run every check, one after the other so they cannot disturb each other (about 70 seconds at worst)."""
    url = make_url(DATABASE_URL)
    host, port = url.host, url.port or 3306
    checks = {
        "database_standard": _check_socket(host, port),
        "database_small_packets": _check_socket(host, port, segment_bytes=SMALL_SEGMENT_BYTES),
        "database_patient": _check_socket(host, port, timeout=PATIENT_TIMEOUT_SECONDS),
        "database_server_web_port": _check_socket(host, 443, expect_greeting=False),
        "comparison_mysql_server": _check_socket(COMPARISON_HOST, 3306),
        "randata_login": _check_login(),
    }
    report = {"conclusion": _conclusion(checks), "outbound_address": _outbound_address(), "checks": checks}
    _log_report(report)
    return report
