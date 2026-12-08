"""Yahoo Finance client: daily history downloads, symbol checks and inception dates.

yfinance hides most errors by default and returns an empty table instead, so a
network failure looked exactly like "no data". Errors are switched on here;
only "no prices in this range" (holidays, weekends, a quiet gap) still counts
as an empty result.
"""

import time
from collections.abc import Mapping
from datetime import date, datetime, timezone

import pandas as pd
import yfinance as yf

from .config import YAHOO_MAX_RETRIES, YAHOO_RETRY_BASE_SECONDS
from .logging_config import get_logger

logger = get_logger("yahoo")

try:
    from yfinance.exceptions import YFPricesMissingError, YFRateLimitError
except ImportError:  # pragma: no cover - defensive for older yfinance builds
    class YFRateLimitError(Exception):
        pass

    class YFPricesMissingError(Exception):
        pass

yf.config.debug.hide_exceptions = False

# Yahoo quoteType -> our asset_type.
QUOTE_TYPE_TO_ASSET = {
    "EQUITY": "stock",
    "ETF": "etf",
    "CURRENCY": "fx",
    "INDEX": "index",
    "CRYPTOCURRENCY": "crypto",
    "FUTURE": "metal",
    "COMMODITY": "metal",
}

# Keys that indicate a *real* info payload (Yahoo returns all-null dicts for bad symbols).
_INFO_MEANINGFUL_KEYS = (
    "longName", "shortName", "quoteType", "regularMarketPrice",
    "marketCap", "currency", "exchange", "fiftyTwoWeekHigh",
)


def with_rate_limit_retry(action, symbol: str, retry_base: float = YAHOO_RETRY_BASE_SECONDS):
    """Run one Yahoo request, retrying with exponential backoff on rate limits."""
    attempt = 1
    while True:
        try:
            return action()
        except YFRateLimitError:
            if attempt > YAHOO_MAX_RETRIES:
                raise
            wait_seconds = retry_base * (2 ** (attempt - 1))
            logger.warning(
                "Rate limit hit for %s (attempt %d/%d). Waiting %.1fs...",
                symbol, attempt, YAHOO_MAX_RETRIES, wait_seconds,
            )
            time.sleep(wait_seconds)
            attempt += 1


def download(
    symbol: str,
    retry_base: float = YAHOO_RETRY_BASE_SECONDS,
    period: str = None,
    start: date = None,
    end: date = None,
) -> pd.DataFrame:
    """Daily split- and dividend-adjusted bars for a `period` (e.g. "10y") or for [start, end).

    Returns an empty frame when Yahoo has no prices for the request. Any other
    failure (network, unknown symbol, adjustment error) raises. The prices'
    currency, as Yahoo names it ("USD", "GBp" for pence, ...), is in
    `frame.attrs["currency"]` (None when Yahoo did not say).
    """
    if period is not None:
        history_range = {"period": period}
    elif start is not None and end is not None:
        history_range = {"start": start.isoformat(), "end": end.isoformat()}
    else:
        raise ValueError("Provide either a history period or a start/end date range.")

    def request():
        ticker = yf.Ticker(symbol)
        try:
            frame = ticker.history(interval="1d", auto_adjust=True, **history_range)
        except YFPricesMissingError:
            return pd.DataFrame()
        frame.attrs["currency"] = _history_currency(ticker)
        return frame

    return with_rate_limit_retry(request, symbol, retry_base)


def _history_currency(ticker) -> str | None:
    """The price currency from the metadata of the ticker's last history download, or None.

    The metadata comes with the price download, so reading it costs no extra request.
    """
    try:
        metadata = ticker.get_history_metadata()
    except Exception:
        return None
    if not isinstance(metadata, Mapping):
        return None
    return metadata.get("currency") or None


def _info_is_meaningful(info) -> bool:
    if not isinstance(info, dict) or not info:
        return False
    return any(info.get(key) is not None for key in _INFO_MEANINGFUL_KEYS)


def inception_from_info(info) -> date | None:
    """An asset's first-trade date from a Yahoo `info` payload, or None.

    Yahoo exposes the first trade as epoch seconds (`firstTradeDateEpochUtc`) or
    milliseconds (`firstTradeDateMilliseconds`), depending on the payload/version.
    This is only a hint: for fx/crypto/index the value can be the data
    provider's start rather than a true listing date.
    """
    if not isinstance(info, dict):
        return None
    epoch = info.get("firstTradeDateEpochUtc")
    if epoch is None:
        milliseconds = info.get("firstTradeDateMilliseconds")
        if milliseconds is None:
            return None
        epoch = float(milliseconds) / 1000.0
    try:
        return datetime.fromtimestamp(float(epoch), tz=timezone.utc).date()
    except (TypeError, ValueError, OSError, OverflowError):
        return None


def fetch_chart_details(symbol: str, retry_base: float = YAHOO_RETRY_BASE_SECONDS) -> dict | None:
    """Name, Yahoo quote type, price currency and first-trade date from Yahoo's chart endpoint, or None.

    The chart endpoint is the one that serves price history. Yahoo often refuses
    the `info` (quoteSummary) endpoint from cloud hosts such as Render while the
    chart endpoint keeps working, so this is the fallback whenever `info` fails.
    """
    try:
        metadata = with_rate_limit_retry(
            lambda: yf.Ticker(symbol).get_history_metadata(), symbol, retry_base
        )
    except Exception as error:
        logger.warning("Could not fetch chart metadata for %s: %s", symbol, error)
        return None
    if not isinstance(metadata, Mapping):
        return None
    # Read only the base keys: touching the lazy "tradingPeriods" key triggers an extra intraday request.
    name = metadata.get("longName") or metadata.get("shortName")
    quote_type = metadata.get("instrumentType")
    currency = metadata.get("currency")
    first_trade = metadata.get("firstTradeDate")
    if name is None and quote_type is None and currency is None and first_trade is None:
        return None

    inception_date = None
    if isinstance(first_trade, datetime):  # pandas Timestamps are datetimes too
        inception_date = first_trade.date()
    elif first_trade is not None:
        try:
            inception_date = datetime.fromtimestamp(float(first_trade), tz=timezone.utc).date()
        except (TypeError, ValueError, OSError, OverflowError):
            inception_date = None
    return {"name": name, "quote_type": quote_type, "currency": currency, "inception_date": inception_date}


def fetch_inception_date(symbol: str, retry_base: float = YAHOO_RETRY_BASE_SECONDS) -> date | None:
    """A symbol's first-trade date from Yahoo, or None if unavailable."""
    try:
        info = with_rate_limit_retry(lambda: yf.Ticker(symbol).info, symbol, retry_base)
    except YFRateLimitError:
        raise
    except Exception as error:
        logger.warning("Could not fetch Yahoo info for %s, trying chart metadata: %s", symbol, error)
        info = None
    inception_date = inception_from_info(info)
    if inception_date is None:
        chart_details = fetch_chart_details(symbol, retry_base)
        if chart_details:
            inception_date = chart_details["inception_date"]
    return inception_date


def check_symbol(symbol: str) -> dict:
    """Verify a symbol exists on Yahoo Finance using both yf.Ticker and yf.download.

    An asset is considered valid if **either** source returns data — this avoids
    false negatives when one path is rate limited or superficially empty.
    """
    info = None
    info_error = None
    try:
        info = yf.Ticker(symbol).info
        if not _info_is_meaningful(info):
            info = None
    except Exception as error:
        info = None
        info_error = f"{type(error).__name__}: {error}"

    frame = None
    download_error = None
    try:
        frame = yf.download(symbol, period="5d", interval="1d", progress=False, auto_adjust=True)
        if frame is None or frame.empty:
            frame = None
    except Exception as error:
        frame = None
        download_error = f"{type(error).__name__}: {error}"

    sources = []
    if info:
        sources.append("yf.Ticker.info")
    if frame is not None:
        sources.append("yf.download")
    exists = bool(sources)

    name = None
    quote_type = None
    currency = None
    inception_date = None
    if info:
        name = info.get("longName") or info.get("shortName")
        quote_type = info.get("quoteType")
        currency = info.get("currency")
        inception_date = inception_from_info(info)
    elif exists:
        logger.warning(
            "Yahoo info unavailable for %s (%s); using chart metadata instead.",
            symbol, info_error or "empty payload",
        )

    if exists and (name is None or quote_type is None or currency is None or inception_date is None):
        chart_details = fetch_chart_details(symbol)
        if chart_details:
            name = name or chart_details["name"]
            quote_type = quote_type or chart_details["quote_type"]
            currency = currency or chart_details["currency"]
            inception_date = inception_date or chart_details["inception_date"]

    latest_close = None
    if frame is not None:
        try:
            if isinstance(frame.columns, pd.MultiIndex):
                close = frame.xs("Close", axis=1, level=0)
            else:
                close = frame["Close"]
            close = close.squeeze().dropna()
            if not close.empty:
                latest_close = float(close.iloc[-1])
        except Exception:
            latest_close = None

    note = None
    if not exists and (info_error or download_error):
        note = "Both sources failed. Ticker: %s; download: %s" % (
            info_error or "no error",
            download_error or "no error",
        )
    return {
        "symbol":         symbol,
        "exists":         exists,
        "confirmed_by":   sources,
        "name":           name,
        "suggested_type": QUOTE_TYPE_TO_ASSET.get(quote_type) if quote_type else None,
        "currency":       currency,
        "inception_date": inception_date,
        "latest_close":   latest_close,
        "note":           note,
    }
