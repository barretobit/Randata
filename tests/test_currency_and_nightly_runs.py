"""Price currency per asset, nightly updates of untracked symbols, run logging and CORS for PATCH."""

from datetime import date

import pytest
from fastapi.testclient import TestClient

from app import asset_repository, ingestion, main, price_repository, yahoo
from app.main import app
from app.routers.finance import admin_endpoints
from conftest import ADMIN_HEADERS, FakeSession, make_frame


# ----- currency from Yahoo -----

class HistoryTicker:
    """A ticker whose history download succeeds; its metadata says the currency (or fails)."""

    def __init__(self, frame, metadata):
        self.frame = frame
        self.metadata = metadata

    def history(self, **arguments):
        return self.frame

    def get_history_metadata(self):
        if isinstance(self.metadata, Exception):
            raise self.metadata
        return self.metadata


def test_download_attaches_the_currency_from_the_history_metadata(monkeypatch):
    monkeypatch.setattr(yahoo.yf, "Ticker", lambda symbol: HistoryTicker(make_frame([1.0, 2.0]), {"currency": "GBp"}))
    assert yahoo.download("GSK.L", period="10y").attrs["currency"] == "GBp"


@pytest.mark.parametrize("metadata", [{}, ConnectionError("metadata refused"), None])
def test_download_currency_is_none_when_yahoo_does_not_say(monkeypatch, metadata):
    monkeypatch.setattr(yahoo.yf, "Ticker", lambda symbol: HistoryTicker(make_frame([1.0, 2.0]), metadata))
    frame = yahoo.download("TEST", period="10y")
    assert frame.attrs["currency"] is None
    assert len(frame) == 2


@pytest.fixture
def stored_currencies(monkeypatch):
    calls = []

    def fake_set_currency_if_missing(symbol, currency):
        calls.append((symbol, currency))
        return True

    monkeypatch.setattr(ingestion, "set_currency_if_missing", fake_set_currency_if_missing)
    return calls


def test_store_frame_stores_the_currency_sent_with_the_download(fake_session, stored_currencies):
    frame = make_frame([100.0, 101.0, 102.0])
    frame.attrs["currency"] = "JPY"
    ingestion._store_frame("7203.T", frame)
    assert stored_currencies == [("7203.T", "JPY")]


def test_store_frame_without_a_currency_stores_none(fake_session, stored_currencies):
    ingestion._store_frame("TEST", make_frame([100.0, 101.0, 102.0]))
    assert stored_currencies == []


def test_a_currency_failure_never_stops_the_bars(fake_session, monkeypatch):
    def broken(symbol, currency):
        raise RuntimeError("database hiccup")

    monkeypatch.setattr(ingestion, "set_currency_if_missing", broken)
    frame = make_frame([100.0, 101.0, 102.0])
    frame.attrs["currency"] = "USD"
    assert ingestion._store_frame("TEST", frame) == 3
    assert len(fake_session.writes) == 3


class RecordingSession(FakeSession):
    def __init__(self):
        super().__init__()
        self.statements = []

    def execute(self, statement, params=None, **options):
        self.statements.append((str(statement), params))
        return super().execute(statement, params, **options)


def test_set_currency_if_missing_never_overwrites_a_stored_currency():
    session = RecordingSession()
    asset_repository.set_currency_if_missing("GSK.L", "GBp", session=session)

    statement, params = session.statements[0]
    assert "JSON_SET(COALESCE(properties, JSON_OBJECT()), '$.currency', :currency)" in statement
    assert statement.endswith("JSON_EXTRACT(COALESCE(properties, JSON_OBJECT()), '$.currency') IS NULL")
    assert params == {"symbol": "GSK.L", "currency": "GBp"}
    assert session.commits == 1


# ----- currency when an asset is added -----

@pytest.fixture
def added_assets(monkeypatch):
    added = []

    def fake_add_asset(symbol, name, asset_type, properties=None, inception_date=None):
        added.append({"symbol": symbol, "name": name, "asset_type": asset_type, "properties": properties})
        return added[-1]

    monkeypatch.setattr(admin_endpoints, "asset_exists", lambda symbol: False)
    monkeypatch.setattr(admin_endpoints, "add_asset", fake_add_asset)
    monkeypatch.setattr(admin_endpoints.catalog, "load", lambda: True)
    monkeypatch.setattr(admin_endpoints, "check_symbol", lambda symbol: {
        "exists": True, "name": "GSK plc", "suggested_type": "stock", "currency": "GBp",
        "inception_date": date(1988, 3, 1), "note": None,
    })
    return added


def test_adding_an_asset_stores_the_currency_yahoo_reports(added_assets):
    response = TestClient(app).post("/finance/admin/assets", json={"symbol": "GSK.L"}, headers=ADMIN_HEADERS)
    assert response.status_code == 200
    assert added_assets[0]["properties"] == {"currency": "GBp"}


def test_a_currency_given_when_adding_wins_over_yahoo(added_assets):
    body = {"symbol": "GSK.L", "properties": {"currency": "GBP", "region": "UK"}}
    response = TestClient(app).post("/finance/admin/assets", json=body, headers=ADMIN_HEADERS)
    assert response.status_code == 200
    assert added_assets[0]["properties"] == {"currency": "GBP", "region": "UK"}


# ----- nightly ingestion: untracked symbols and run logging -----

@pytest.fixture
def nightly(monkeypatch):
    """A nightly run with AAPL tracked and ^VIX stored but untracked; records updates and log rows."""
    state = {"updated": [], "logs": [], "audit": {"repaired": 1, "unresolved": 0, "deferred": 0}, "failing": set()}
    coverage_entry = {"count": 2500, "first_date": date(2000, 1, 3), "last_date": date(2026, 12, 8)}

    def fake_ingest_daily(symbol):
        if symbol in state["failing"]:
            raise ConnectionError("Yahoo refused")
        state["updated"].append(symbol)
        return 3

    def fake_audit():
        if isinstance(state["audit"], Exception):
            raise state["audit"]
        return state["audit"]

    monkeypatch.setattr(ingestion, "get_all_assets", lambda: [
        {"symbol": "AAPL", "name": "Apple", "asset_type": "stock", "properties": {}, "inception_date": None},
    ])
    monkeypatch.setattr(price_repository, "get_history_coverage", lambda: {"AAPL": coverage_entry, "^VIX": coverage_entry})
    monkeypatch.setattr(price_repository, "get_history_gaps", lambda: [])
    monkeypatch.setattr(ingestion, "_is_rotation_night", lambda key, today: False)
    monkeypatch.setattr(ingestion, "ingest_daily", fake_ingest_daily)
    monkeypatch.setattr(ingestion, "_throttle", lambda delay, jitter: None)
    monkeypatch.setattr(ingestion, "audit_and_repair_history", fake_audit)
    monkeypatch.setattr(ingestion, "delete_old_logs", lambda: 0)
    monkeypatch.setattr(
        ingestion, "log_event",
        lambda level, message, **fields: state["logs"].append({"level": level, "message": message, **fields}),
    )
    return state


def test_nightly_run_also_updates_stored_symbols_that_are_not_tracked(nightly):
    assert ingestion.ingest_daily_all() == {"AAPL": 3, "^VIX": 3}
    assert nightly["updated"] == ["AAPL", "^VIX"]


def test_nightly_run_logs_a_start_and_a_summary_row(nightly):
    ingestion.ingest_daily_all()

    start, summary = nightly["logs"]
    assert start["level"] == "INFO" and start["message"] == "Daily ingestion started."
    assert summary["level"] == "INFO"
    assert summary["message"].startswith("Daily ingestion finished in ")
    assert "2 symbols, 6 rows written, 0 failed; history audit repaired 1, 0 unresolved, 0 deferred." in summary["message"]
    assert summary["rows_written"] == 6
    assert summary["success"] is True
    assert summary["duration_ms"] >= 0


def test_nightly_summary_names_the_failed_symbols_as_a_warning(nightly):
    nightly["failing"].add("^VIX")
    results = ingestion.ingest_daily_all()

    assert results["^VIX"].startswith("ERROR:")
    summary = nightly["logs"][-1]
    assert summary["level"] == "WARNING"
    assert "1 failed (^VIX)" in summary["message"]
    assert summary["rows_written"] == 3
    assert summary["success"] is False


def test_a_failed_nightly_run_logs_an_error_row_and_raises(nightly):
    nightly["audit"] = RuntimeError("database gone")
    with pytest.raises(RuntimeError):
        ingestion.ingest_daily_all()

    start, failure = nightly["logs"]
    assert start["message"] == "Daily ingestion started."
    assert failure["level"] == "ERROR"
    assert "Daily ingestion failed after" in failure["message"]
    assert failure["exception"] == "RuntimeError: database gone"
    assert failure["success"] is False


def test_bulk_job_response_lists_untracked_symbols_after_the_tracked_assets(monkeypatch):
    monkeypatch.setattr(admin_endpoints, "get_all_assets", lambda session: [
        {"symbol": "AAPL", "name": "Apple", "asset_type": "stock", "properties": {}, "inception_date": None},
    ])
    monkeypatch.setattr(admin_endpoints.price_repository, "get_latest_bars", lambda symbols, session: {})

    results = admin_endpoints._bulk_job_response({"AAPL": 3, "^VIX": 2}, session=None)["results"]

    assert [(entry["symbol"], entry["name"], entry["rows_written"]) for entry in results] == [
        ("AAPL", "Apple", 3), ("^VIX", None, 2),
    ]


@pytest.mark.parametrize("scheduled_job", [main._scheduled_ingest, main._scheduled_history_purge])
def test_a_skipped_scheduled_run_is_logged(monkeypatch, scheduled_job):
    rows = []
    monkeypatch.setattr(main, "log_event", lambda level, message, **fields: rows.append((level, message, fields)))
    with ingestion._exclusive_bulk_job("another job"):
        scheduled_job()

    [(level, message, fields)] = rows
    assert level == "WARNING"
    assert "skipped" in message
    assert fields["logger_name"] == "scheduler"


# ----- CORS -----

def test_cors_preflight_allows_patch():
    response = TestClient(app).options(
        "/finance/admin/assets/AAPL",
        headers={"Origin": "https://example.com", "Access-Control-Request-Method": "PATCH"},
    )
    assert response.status_code == 200
    assert "PATCH" in response.headers["access-control-allow-methods"]
