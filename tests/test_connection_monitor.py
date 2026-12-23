"""Database connection logging: opened, failed and recovered connections, without a real network."""

import logging
import socket
from types import SimpleNamespace

import pymysql
import pytest
from sqlalchemy import create_engine
from sqlalchemy.exc import OperationalError
from sqlalchemy.pool import NullPool

from app import connection_monitor


def network_failure(original):
    """The error PyMySQL raises when the network connection cannot be opened."""
    error = pymysql.err.OperationalError(2003, f"Can't connect to MySQL server on 'database.test' ({original})")
    error.original_exception = original
    return error


@pytest.fixture
def diagnoses(monkeypatch):
    """Start from a clean state, and count the background checks instead of running them."""
    started = []

    class ImmediateThread:
        def __init__(self, target, **options):
            self.target = target

        def start(self):
            self.target()

    monkeypatch.setattr(connection_monitor, "_failures", 0)
    monkeypatch.setattr(connection_monitor, "_last_diagnosis", None)
    monkeypatch.setattr(connection_monitor, "_diagnose", lambda: started.append(1))
    monkeypatch.setattr(connection_monitor, "threading", SimpleNamespace(Thread=ImmediateThread))
    monkeypatch.setattr(connection_monitor, "_address_of", lambda host: "192.0.2.1")
    return started


@pytest.fixture
def database(monkeypatch, diagnoses):
    """A watched engine whose connection attempts raise the errors in `errors`, in order."""
    engine = create_engine("mysql+pymysql://someone:top-secret@database.test:3307/randata", poolclass=NullPool)
    connection_monitor.watch(engine)
    errors = []

    def connect(*arguments, **parameters):
        raise errors.pop(0)

    monkeypatch.setattr(engine.dialect, "connect", connect)
    return SimpleNamespace(engine=engine, errors=errors)


def fail_once(database, error):
    database.errors.append(error)
    with pytest.raises(OperationalError):
        database.engine.connect()


def test_a_failure_logs_target_cause_and_count_but_no_password(database, caplog):
    with caplog.at_level(logging.INFO, logger="randata"):
        fail_once(database, network_failure(TimeoutError("timed out")))
        fail_once(database, network_failure(TimeoutError("timed out")))

    failures = [record.getMessage() for record in caplog.records if record.levelno == logging.ERROR]
    assert "database.test (192.0.2.1) port 3307" in failures[0]
    assert "firewall" in failures[0]
    assert "Failed attempt 1 in a row" in failures[0]
    assert "Failed attempt 2 in a row" in failures[1]
    assert "top-secret" not in caplog.text


def test_a_recovery_reports_the_outage_and_resets_the_count(database, caplog):
    fail_once(database, network_failure(TimeoutError("timed out")))
    caplog.clear()
    with caplog.at_level(logging.INFO, logger="randata"):
        # SQLite connects for real, so the monitor's success path runs without a MySQL server.
        working = create_engine("sqlite://", poolclass=NullPool)
        connection_monitor.watch(working)
        working.connect().close()
        working.connect().close()

    messages = [record.getMessage() for record in caplog.records]
    assert "reachable again" in messages[0] and "after 1 failed attempts" in messages[0]
    assert messages[1].startswith("Database connection opened to")


def test_the_full_check_runs_once_per_interval(database, diagnoses, monkeypatch):
    fail_once(database, network_failure(TimeoutError("timed out")))
    fail_once(database, network_failure(TimeoutError("timed out")))
    assert len(diagnoses) == 1

    monkeypatch.setattr(connection_monitor, "DIAGNOSIS_INTERVAL_SECONDS", 0)
    fail_once(database, network_failure(TimeoutError("timed out")))
    assert len(diagnoses) == 2


@pytest.mark.parametrize("error, expected", [
    (network_failure(TimeoutError("timed out")), "firewall"),
    (network_failure(ConnectionRefusedError("refused")), "refused the connection"),
    (network_failure(socket.gaierror("not found")), "DNS"),
    (pymysql.err.OperationalError(1045, "Access denied"), "rejected the login"),
    (pymysql.err.OperationalError(1040, "Too many connections"), "no more connections"),
    (pymysql.err.OperationalError(2013, "Lost connection"), "before the login finished"),
    (RuntimeError(), "unknown"),
])
def test_probable_cause(error, expected):
    assert expected in connection_monitor._probable_cause(error)
