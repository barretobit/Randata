"""GET /finance/admin/database/check: where a database connection fails, without a real network."""

import socket
import threading

import pytest
from fastapi.testclient import TestClient

from app import connection_check, db
from app.main import app
from conftest import ADMIN_HEADERS

PATH = "/finance/admin/database/check"
CHECK_NAMES = (
    "database_standard", "database_small_packets", "database_patient",
    "database_server_web_port", "comparison_mysql_server", "randata_login",
)


@pytest.fixture
def local_server():
    """Start a local server that sends the given bytes to one client, then closes."""
    listeners = []

    def start(greeting):
        listener = socket.create_server(("127.0.0.1", 0))
        listeners.append(listener)

        def answer():
            client, _ = listener.accept()
            with client:
                client.sendall(greeting)

        threading.Thread(target=answer, daemon=True).start()
        return listener.getsockname()[1]

    yield start
    for listener in listeners:
        listener.close()


def test_a_greeting_is_a_success(local_server):
    result = connection_check._check_socket("127.0.0.1", local_server(b"greeting"), timeout=2)
    assert result["success"] is True
    assert result["failed_at"] is None


def test_a_connection_closed_before_the_greeting_is_told_apart(local_server):
    result = connection_check._check_socket("127.0.0.1", local_server(b""), timeout=2)
    assert result["success"] is False
    assert result["failed_at"] == "greeting"
    assert result["connect_ms"] is not None


def test_a_connection_that_never_opens_fails_at_connect(monkeypatch):
    def time_out(*arguments):
        raise TimeoutError("timed out")

    monkeypatch.setattr(connection_check.socket.socket, "connect", time_out)
    result = connection_check._check_socket("127.0.0.1", 3306)
    assert result["failed_at"] == "connect"
    assert result["error"] == "TimeoutError: timed out"


@pytest.mark.parametrize("succeeded, expected", [
    (CHECK_NAMES, "Randata reaches the database."),
    (("database_standard",), "login fails"),
    (("database_small_packets",), "smaller segment size"),
    (("database_patient",), "longer connect_timeout"),
    (("database_server_web_port",), "Neither MySQL server"),
    (("database_server_web_port", "comparison_mysql_server"), "only port 3306"),
    (("comparison_mysql_server",), "nothing on the database server"),
])
def test_conclusion(succeeded, expected):
    checks = {name: {"success": name in succeeded} for name in CHECK_NAMES}
    assert expected in connection_check._conclusion(checks)


def test_endpoint_needs_the_admin_key_and_a_database(monkeypatch):
    client = TestClient(app)
    monkeypatch.setattr(db, "engine", None)
    assert client.get(PATH).status_code == 403
    assert client.get(PATH, headers=ADMIN_HEADERS).status_code == 500


def test_the_report_is_logged_line_by_line(caplog):
    report = {
        "conclusion": "Only the web port answers.",
        "outbound_address": "192.0.2.7",
        "checks": {
            "database_standard": {
                "success": False, "error": "TimeoutError: timed out", "total_ms": 10012, "target": "database.test:3306",
            },
            "randata_login": {"success": True, "error": None, "total_ms": 40},
        },
    }
    with caplog.at_level("INFO", logger="randata"):
        connection_check._log_report(report)

    messages = [record.getMessage() for record in caplog.records]
    assert "Only the web port answers." in messages[0] and "192.0.2.7" in messages[0]
    assert "database_standard: failed (TimeoutError: timed out) after 10012 ms, target database.test:3306" in messages[1]
    assert "randata_login: succeeded after 40 ms" in messages[2]
