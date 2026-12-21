"""Market overview: every tracked asset's price and its changes in one small document.

Made for the Wall Street page of Liberty Finance Max, which runs on phones: instead of
downloading the full history (tens of MB) it gets, per asset, the latest close, the close
each horizon is measured from, the 52-week range and a weekly line of the last year
(about 180 KB for ~260 assets, 70 KB gzipped). One asset's full daily closes come from
`/finance/overview/{symbol}`, only when the page opens that asset.

Horizons are calendar based, as on the Wall Street page, counted back from the newest bar
of any asset (`as_of`), not from today: when the nightly fetch is late, 1W still spans a
week. 1W is the close on or before 7 days before `as_of`, YTD the close on or before the
31 December before it, 1D the close of the bar before the latest. A horizon reaching back
past an asset's first bar has no base (null).

Horizons inside the in-memory cache window are read from the cache. Older ones (1Y, 3Y,
5Y, 10Y with the default one-year cache) come from the database, with one small query per
horizon. The document is prepared after every cache load, like the history year
documents, so requests do not wait on the database.
"""

from bisect import bisect_right
from datetime import date, timedelta

from fastapi import APIRouter, Depends, HTTPException, Path, Request
from fastapi.responses import JSONResponse
from sqlalchemy.orm import Session

from ... import cache, catalog, db, price_repository
from ...db import get_db
from ...logging_config import get_logger
from ...price_repository import price_bar_to_dict
from .responses import CURRENCY_NOTE, NEWEST_BAR_NOTE, cached_json_response, compressed_document

router = APIRouter()
logger = get_logger("overview")

# Calendar days each horizon reaches back. YTD and 1D are worked out apart.
HORIZON_DAYS = {
    "1w": 7,
    "1m": 30,
    "3m": 91,
    "6m": 182,
    "1y": 365,
    "3y": 1096,
    "5y": 1826,
    "10y": 3652,
}
HORIZONS = ("1d", "1w", "1m", "3m", "6m", "ytd", "1y", "3y", "5y", "10y")
# A horizon's base is the latest close on or before its start, no older than this:
# enough for weekends and long holidays, while an asset that started later gets none.
BASE_SEARCH_DAYS = 10
WEEKS_IN_LINE = 52
# Catalogue groups and the asset type each one holds.
_GROUP_TYPES = {
    "indexes": "index",
    "etfs": "etf",
    "stocks": "stock",
    "precious_metals": "metal",
    "crypto": "crypto",
    "fx_pairs": "fx",
}
_OVERVIEW_KEY = "overview"
# Rows of one horizon's database query: ~10 days of every tracked asset.
_BASE_QUERY_MAX_ROWS = 50000


class DatabaseUnavailable(Exception):
    """The database could not answer a horizon the cache does not reach."""


def _rounded(value: float | None) -> float | None:
    """A price to 6 significant digits: plenty for a chart or a percentage, and half the bytes."""
    return None if value is None else float(f"{value:.6g}")


def horizon_starts(today: date) -> dict[str, date]:
    """The day each horizon (but 1D) is measured from."""
    starts = {key: today - timedelta(days=days) for key, days in HORIZON_DAYS.items()}
    starts["ytd"] = date(today.year - 1, 12, 31)
    return starts


def close_on_or_before(history: list[dict], start: date) -> float | None:
    """Close of the latest bar on or before `start`, no older than BASE_SEARCH_DAYS before it."""
    dates = [bar["date"] for bar in history]
    index = bisect_right(dates, start.isoformat()) - 1
    if index < 0:
        return None
    if history[index]["date"] < (start - timedelta(days=BASE_SEARCH_DAYS)).isoformat():
        return None
    return history[index]["close"]


def weekly_closes(history: list[dict], today: date) -> list[float]:
    """The last close of each calendar week over the last year, oldest first."""
    first_day = (today - timedelta(weeks=WEEKS_IN_LINE)).isoformat()
    closes: list[float] = []
    week = None
    for bar in history:
        if bar["date"] < first_day or bar["close"] is None:
            continue
        bar_week = date.fromisoformat(bar["date"]).isocalendar()[:2]
        if bar_week == week:
            closes[-1] = bar["close"]
        else:
            closes.append(bar["close"])
            week = bar_week
    return closes


def _range_52_weeks(history: list[dict], today: date) -> tuple[float | None, float | None]:
    first_day = (today - timedelta(days=365)).isoformat()
    highs = [bar["high"] if bar["high"] is not None else bar["close"] for bar in history if bar["date"] >= first_day]
    lows = [bar["low"] if bar["low"] is not None else bar["close"] for bar in history if bar["date"] >= first_day]
    highs = [value for value in highs if value is not None]
    lows = [value for value in lows if value is not None]
    return (max(highs) if highs else None, min(lows) if lows else None)


def _database_bases(start: date) -> dict[str, float]:
    """Every symbol's latest close on or before `start` (within BASE_SEARCH_DAYS), from the database."""
    rows = price_repository.get_bars_between(
        start - timedelta(days=BASE_SEARCH_DAYS), start, _BASE_QUERY_MAX_ROWS
    )
    bases: dict[str, float] = {}
    # Rows come sorted by symbol then date: the last one of each symbol wins.
    for row in rows:
        close = price_bar_to_dict(row)["close"]
        if close is not None:
            bases[row.symbol] = close
    return bases


def _newest_day(cached: dict[str, list[dict]]) -> date | None:
    """The date of the newest cached bar of any asset."""
    days = [history[-1]["date"] for history in cached.values() if history]
    return date.fromisoformat(max(days)) if days else None


def overview_document(today: date | None = None, require_database: bool = True) -> dict:
    """The overview of every tracked asset with cached prices, its horizons counted back from
    `today` (by default the newest cached bar).

    With `require_database`, a horizon the cache does not reach raises DatabaseUnavailable
    when the database fails, so an incomplete document is never stored. Without a database
    configured at all those horizons are simply null.
    """
    cached = cache.get_all()
    if today is None:
        today = _newest_day(cached) or date.today()
    starts = horizon_starts(today)
    cache_start = cache.window_start() + timedelta(days=BASE_SEARCH_DAYS)
    database_bases: dict[str, dict[str, float]] = {}
    for key, start in starts.items():
        if start >= cache_start or db.SessionLocal is None:
            continue
        try:
            database_bases[key] = _database_bases(start)
        except Exception as error:
            if require_database:
                raise DatabaseUnavailable(str(error)) from error
            logger.warning("Overview without its %s base: %s", key, error)

    assets = []
    latest_day = None
    for group, entries in catalog.get_catalog().items():
        asset_type = _GROUP_TYPES.get(group)
        for entry in entries:
            history = cached.get(entry["symbol"])
            if not history or history[-1]["close"] is None:
                continue
            last = history[-1]
            bases = {"1d": history[-2]["close"] if len(history) > 1 else None}
            for key, start in starts.items():
                if key in database_bases:
                    bases[key] = database_bases[key].get(entry["symbol"])
                elif start >= cache_start:
                    bases[key] = close_on_or_before(history, start)
                else:
                    bases[key] = None
            high, low = _range_52_weeks(history, today)
            asset = {**entry, "type": asset_type}
            asset.update({
                "date": last["date"],
                "close": last["close"],
                "base": {key: _rounded(bases.get(key)) for key in HORIZONS},
                "high_52w": _rounded(high),
                "low_52w": _rounded(low),
                "weekly": [_rounded(close) for close in weekly_closes(history, today)],
            })
            assets.append(asset)
            if latest_day is None or last["date"] > latest_day:
                latest_day = last["date"]
    return {
        "as_of": latest_day,
        "loaded_at": cache.loaded_at(),
        "starts": {key: start.isoformat() for key, start in starts.items()},
        "count": len(assets),
        "assets": assets,
    }


def warm_overview() -> None:
    """Prepare the overview after each cache load, so phones never wait on the database for it."""
    try:
        compressed_document(_OVERVIEW_KEY, overview_document)
    except Exception as error:
        logger.warning("Could not prepare the market overview: %s", error)


cache.after_load_callbacks.append(warm_overview)


@router.get(
    "/overview",
    summary="Market overview: every asset's price and changes (small)",
    description=(
        "Every tracked asset with its catalogue details, `type`, the latest `date` and `close`, "
        "and in `base` the close each horizon is measured from (`1d`, `1w`, `1m`, `3m`, `6m`, "
        "`ytd`, `1y`, `3y`, `5y`, `10y`): the change over a horizon is `close / base - 1`. "
        "Horizons are calendar based: `1w` is the latest close on or before 7 days ago, `ytd` "
        "the one on or before last 31 December, `1d` the bar before the latest. A horizon "
        "longer than the asset's history is `null`. `starts` gives the day of each horizon.\n\n"
        "Also `high_52w` and `low_52w`, and `weekly`: the last close of each week over the last "
        "year, oldest first, for a small line chart. Prices are rounded to 6 significant digits.\n\n"
        "Horizons count back from `as_of`, the newest bar of any asset, so a late nightly fetch "
        "never shortens them.\n\n"
        "Made for phones: about 180 KB for ~260 assets, 70 KB gzipped, prepared in memory after "
        "every cache load. Full daily closes of one asset: `/finance/overview/{symbol}`.\n\n"
        f"{CURRENCY_NOTE}\n\n{NEWEST_BAR_NOTE}"
    ),
)
def get_overview(request: Request):
    try:
        return cached_json_response(request, _OVERVIEW_KEY, overview_document)
    except DatabaseUnavailable as error:
        # Served without the long horizons, and not stored: the next request tries again.
        logger.warning("Market overview served without the database: %s", error)
        return JSONResponse(overview_document(require_database=False))


def _optional_db():
    """A database session when one is configured, else None (the cache answers alone)."""
    if db.SessionLocal is None:
        yield None
        return
    yield from get_db()


@router.get(
    "/overview/{symbol}",
    summary="Every daily close of one asset (column format)",
    description=(
        "All stored daily closes of one symbol, oldest first, as two parallel arrays: `date` and "
        "`close`, with the asset's catalogue details and `type`. For the chart and statistics "
        "of one asset on a phone (10 years is about 50 KB, gzipped to a third).\n\n"
        "Read from the database; when it is unavailable, from the in-memory cache (the last "
        "`CACHE_HISTORY_YEARS` years), which `source` reports. 404 when neither has the symbol.\n\n"
        f"{CURRENCY_NOTE}\n\n{NEWEST_BAR_NOTE}"
    ),
)
def get_overview_symbol(
    symbol: str = Path(..., description="Exact Yahoo Finance symbol.", examples=["^GSPC", "NESN.SW"]),
    session: Session | None = Depends(_optional_db),
):
    bars = None
    source = "database"
    if session is not None:
        try:
            bars = [price_bar_to_dict(row) for row in price_repository.get_history(symbol, session)]
        except Exception as error:
            logger.warning("Overview of %s served from the cache: %s", symbol, error)
    if not bars:
        bars = cache.get_symbol(symbol)
        source = "cache"
    if not bars:
        raise HTTPException(status_code=404, detail=f"No data for symbol '{symbol}'.")
    entry = catalog.get_symbol(symbol) or {"symbol": symbol}
    bars = [bar for bar in bars if bar["close"] is not None]
    result = {**entry, "type": _asset_type(symbol), "source": source, "count": len(bars)}
    result["date"] = [bar["date"] for bar in bars]
    result["close"] = [bar["close"] for bar in bars]
    return result


def _asset_type(symbol: str) -> str | None:
    for group, entries in catalog.get_catalog().items():
        if any(entry["symbol"] == symbol for entry in entries):
            return _GROUP_TYPES.get(group)
    return None
