from datetime import date, timedelta

import pytest
from fastapi.testclient import TestClient

from app import cache, catalog, db
from app.main import app
from app.routers.finance import overview_endpoints, responses
from conftest import FakeSession, price_row

TODAY = date(2026, 12, 18)


def bar(day, close, high=None, low=None):
    return {"date": day.isoformat(), "open": close, "high": high if high is not None else close,
            "low": low if low is not None else close, "close": close, "volume": 1}


def daily_history(days, first_close=100.0, step=1.0):
    """One bar a day up to TODAY, the close rising by `step` each day."""
    first_day = TODAY - timedelta(days=days - 1)
    return [bar(first_day + timedelta(days=offset), first_close + offset * step) for offset in range(days)]


@pytest.fixture
def market(monkeypatch):
    """A catalogue of one stock and one FX pair, with a year of cached bars each."""
    groups = {
        "fx_pairs": [{"symbol": "EURUSD=X", "name": "EUR/USD"}],
        "indexes": [],
        "precious_metals": [],
        "stocks": [{"symbol": "NVDA", "name": "NVIDIA", "region": "US", "currency": "USD"}],
        "etfs": [],
        "crypto": [],
    }
    by_symbol = {entry["symbol"]: entry for entries in groups.values() for entry in entries}
    monkeypatch.setattr(catalog, "get_catalog", lambda: {group: list(entries) for group, entries in groups.items()})
    monkeypatch.setattr(catalog, "get_symbol", lambda symbol: by_symbol.get(symbol))
    monkeypatch.setattr(cache, "_cache", {"NVDA": daily_history(366), "EURUSD=X": daily_history(366, 1.0, 0.001)})
    monkeypatch.setattr(cache, "_loaded_at", None)
    monkeypatch.setattr(cache, "window_start", lambda: TODAY - timedelta(days=365))
    monkeypatch.setattr(db, "SessionLocal", None)
    responses._compressed_responses.clear()
    yield
    responses._compressed_responses.clear()


@pytest.fixture
def client():
    return TestClient(app)


def test_horizon_starts_are_calendar_based():
    starts = overview_endpoints.horizon_starts(TODAY)
    assert starts["1w"] == date(2026, 12, 11)
    assert starts["ytd"] == date(2025, 12, 31)
    assert starts["10y"] == TODAY - timedelta(days=3652)


def test_close_on_or_before_takes_the_latest_bar_up_to_the_start():
    history = [bar(date(2026, 12, 4), 10.0), bar(date(2026, 12, 11), 11.0)]
    assert overview_endpoints.close_on_or_before(history, date(2026, 12, 10)) == 10.0
    assert overview_endpoints.close_on_or_before(history, date(2026, 12, 11)) == 11.0


def test_close_on_or_before_ignores_a_bar_too_old_or_missing():
    history = [bar(date(2026, 11, 1), 10.0)]
    assert overview_endpoints.close_on_or_before(history, date(2026, 12, 11)) is None
    assert overview_endpoints.close_on_or_before(history, date(2026, 10, 1)) is None


def test_weekly_closes_keep_the_last_close_of_each_week():
    history = [bar(date(2026, 12, 7), 1.0), bar(date(2026, 12, 11), 2.0), bar(date(2026, 12, 14), 3.0)]
    assert overview_endpoints.weekly_closes(history, TODAY) == [2.0, 3.0]


def test_overview_document_gives_each_asset_its_bases(market):
    document = overview_endpoints.overview_document(TODAY)
    assert document["count"] == 2
    assert document["as_of"] == "2026-12-18"
    nvidia = next(asset for asset in document["assets"] if asset["symbol"] == "NVDA")
    assert nvidia["type"] == "stock"
    assert nvidia["region"] == "US"
    assert nvidia["close"] == 465.0
    assert nvidia["base"]["1d"] == 464.0
    assert nvidia["base"]["1w"] == 458.0
    assert nvidia["base"]["ytd"] == 113.0  # 2025-12-31, 13 days into the cached bars
    assert nvidia["base"]["1y"] is None  # too close to the cache's first day: the database's
    assert nvidia["base"]["5y"] is None  # no database configured
    assert nvidia["high_52w"] == 465.0
    assert nvidia["low_52w"] == 100.0
    assert 52 <= len(nvidia["weekly"]) <= 54
    assert nvidia["weekly"][-1] == 465.0
    fx = next(asset for asset in document["assets"] if asset["symbol"] == "EURUSD=X")
    assert fx["type"] == "fx"


def test_overview_document_reads_older_horizons_from_the_database(market, monkeypatch):
    starts = overview_endpoints.horizon_starts(TODAY)
    long_horizons = ["1y", "3y", "5y", "10y"]
    reads = [[price_row(starts[key] - timedelta(days=2), 50.0 + index, "NVDA"),
              price_row(starts[key], 60.0 + index, "NVDA")] for index, key in enumerate(long_horizons)]
    session = FakeSession(reads=reads)
    monkeypatch.setattr(db, "SessionLocal", lambda: session)
    document = overview_endpoints.overview_document(TODAY)
    nvidia = next(asset for asset in document["assets"] if asset["symbol"] == "NVDA")
    assert [nvidia["base"][key] for key in long_horizons] == [60.0, 61.0, 62.0, 63.0]
    assert nvidia["base"]["6m"] == 465.0 - 182  # inside the cache window: no query


def test_overview_document_refuses_to_build_without_its_database(market, monkeypatch):
    def failing_session():
        raise RuntimeError("database down")

    monkeypatch.setattr(db, "SessionLocal", failing_session)
    with pytest.raises(overview_endpoints.DatabaseUnavailable):
        overview_endpoints.overview_document(TODAY)
    document = overview_endpoints.overview_document(TODAY, require_database=False)
    assert document["assets"][0]["base"]["10y"] is None


def test_overview_endpoint_serves_the_document(market, client):
    response = client.get("/finance/overview")
    assert response.status_code == 200
    body = response.json()
    assert {asset["symbol"] for asset in body["assets"]} == {"NVDA", "EURUSD=X"}
    assert set(body["assets"][0]["base"]) == set(overview_endpoints.HORIZONS)


def test_overview_symbol_reads_the_database(market, monkeypatch, client):
    session = FakeSession(reads=[[price_row(date(2016, 1, 4), 30.0, "NVDA"), price_row(date(2026, 12, 18), 465.0, "NVDA")]])
    monkeypatch.setattr(db, "SessionLocal", lambda: session)
    response = client.get("/finance/overview/NVDA")
    assert response.status_code == 200
    body = response.json()
    assert body["source"] == "database"
    assert body["name"] == "NVIDIA"
    assert body["type"] == "stock"
    assert body["date"] == ["2016-01-04", "2026-12-18"]
    assert body["close"] == [30.0, 465.0]


def test_overview_symbol_falls_back_to_the_cache(market, client):
    body = client.get("/finance/overview/NVDA").json()
    assert body["source"] == "cache"
    assert body["count"] == 366
    assert body["close"][-1] == 465.0


def test_overview_symbol_answers_404_for_an_unknown_symbol(market, client):
    assert client.get("/finance/overview/UNKNOWN").status_code == 404


def test_overview_horizons_count_back_from_the_newest_bar(market, monkeypatch):
    # The nightly fetch is late: the newest bar is 3 days old, 1W still spans a week of bars.
    monkeypatch.setattr(cache, "_cache", {"NVDA": daily_history(366)[:-3], "EURUSD=X": daily_history(366, 1.0, 0.001)[:-3]})
    document = overview_endpoints.overview_document()
    assert document["as_of"] == "2026-12-15"
    assert document["starts"]["1w"] == "2026-12-08"
    nvidia = next(asset for asset in document["assets"] if asset["symbol"] == "NVDA")
    assert nvidia["close"] - nvidia["base"]["1w"] == 7.0
