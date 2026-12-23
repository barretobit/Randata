"""Logs every attempt to open a database connection, so the server log explains an outage.

SQLAlchemy opens connections deep inside its pool, where a failure only shows
up as a long error in whichever request needed one. `watch()` hooks into that
single place: each opened connection, each failure (with the server's address,
the duration and the probable cause) and each recovery becomes one log line.
A failure also starts the full connection check in the background, at most
once every DIAGNOSIS_INTERVAL_SECONDS.

User names and passwords are never logged by this module itself; the database
server's own "Access denied" message does name the user.
"""

import logging
import socket
import threading
import time

from sqlalchemy import event

# Child of the "randata" logger that logging_config sets up. Not imported from
# there, because logging_config needs app.db, which imports this module.
logger = logging.getLogger("randata.database")

DIAGNOSIS_INTERVAL_SECONDS = 30 * 60

_lock = threading.Lock()
_failures = 0
_failing_since = 0.0
_last_diagnosis: float | None = None


def _probable_cause(error: Exception) -> str:
    """What a failed connection attempt says about where the problem is."""
    code = error.args[0] if error.args else None
    # PyMySQL wraps network errors and keeps the real one here.
    network_error = getattr(error, "original_exception", None) or error
    if isinstance(network_error, socket.gaierror):
        return "the server's host name could not be resolved (DNS)"
    if isinstance(network_error, ConnectionRefusedError):
        return "the server's address answered but refused the connection: the database is down or the port is wrong"
    if isinstance(network_error, TimeoutError):
        return "no answer at all: a firewall drops this host's packets, or there is a routing problem"
    if code in (1044, 1045):
        return "the server was reached but rejected the login: check the user, password and database name"
    if code in (1040, 1203, 1226):
        return "the server was reached but allows no more connections right now"
    if code == 1129:
        return "the server was reached but blocks this host after too many connection errors"
    if code == 2013:
        return "the server was reached but the connection broke before the login finished"
    return "unknown, see the error"


def _address_of(host: str) -> str:
    try:
        return socket.gethostbyname(host)
    except OSError:
        return "address unknown"


def _record_success(target: str, milliseconds: int) -> None:
    global _failures
    with _lock:
        failures, failing_since = _failures, _failing_since
        _failures = 0
    if failures:
        logger.info(
            "Database reachable again: connected to %s in %d ms, after %d failed attempts over %.1f minutes.",
            target, milliseconds, failures, (time.monotonic() - failing_since) / 60,
        )
    else:
        logger.info("Database connection opened to %s in %d ms.", target, milliseconds)


def _record_failure(host: str, port: int, milliseconds: int, error: Exception) -> None:
    global _failures, _failing_since, _last_diagnosis
    now = time.monotonic()
    with _lock:
        if _failures == 0:
            _failing_since = now
        _failures += 1
        failures, failing_since = _failures, _failing_since
        diagnose = _last_diagnosis is None or now - _last_diagnosis >= DIAGNOSIS_INTERVAL_SECONDS
        if diagnose:
            _last_diagnosis = now
    logger.error(
        "Database connection failed after %d ms: %s (%s) port %d. Probable cause: %s. "
        "Failed attempt %d in a row, failing for %.1f minutes. Error: %s: %s",
        milliseconds, host, _address_of(host), port, _probable_cause(error),
        failures, (now - failing_since) / 60, type(error).__name__, error,
    )
    if diagnose:
        logger.info("Starting the database connection check in the background (takes up to about 80 seconds).")
        threading.Thread(target=_diagnose, name="database-connection-check", daemon=True).start()


def _diagnose() -> None:
    """Run the full connection check, which logs its own report."""
    from .connection_check import check_database_connection  # imported late: it needs app.db

    try:
        check_database_connection()
    except Exception as error:
        logger.error("The database connection check itself failed: %s: %s", type(error).__name__, error)


def watch(engine) -> None:
    """Log every connection this engine opens or fails to open."""
    host, port = engine.url.host or "local", engine.url.port or 3306

    @event.listens_for(engine, "do_connect")
    def _connect(dialect, _record, arguments, parameters):
        start = time.monotonic()
        try:
            connection = dialect.connect(*arguments, **parameters)
        except Exception as error:
            _record_failure(host, port, round((time.monotonic() - start) * 1000), error)
            raise
        _record_success(f"{host}:{port}", round((time.monotonic() - start) * 1000))
        return connection
