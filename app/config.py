import os

from dotenv import load_dotenv

load_dotenv()

DATABASE_URL = os.getenv("DATABASE_URL")
ADMIN_KEY = os.getenv("ADMIN_KEY")

# How many years of daily history to fetch and consider "full". The rolling
# window start is `today - 365 * HISTORY_YEARS`. Assets whose inception date is
# later than that are only expected to have history since inception.
HISTORY_YEARS = int(os.getenv("HISTORY_YEARS", "10"))
# Tolerance (weekends/holidays/multi-day backfills) when deciding whether an
# asset's stored history reaches back far enough to count as covered.
HISTORY_GRACE_DAYS = int(os.getenv("HISTORY_GRACE_DAYS", "14"))
# Years of history to hold in the in-memory price cache. Deliberately kept
# separate from (and much smaller than) HISTORY_YEARS: the database stores the
# full history, but the RAM cache must stay within the host's memory budget.
# The cache serves recent date-range reads without touching the database; a
# full initial load (10y) is expected to go to the database once. At ~400
# bytes/row, 1y x ~186 assets (~47k rows) is only ~20 MB.
CACHE_HISTORY_YEARS = int(os.getenv("CACHE_HISTORY_YEARS", "1"))

# Throttling for large multi-symbol Yahoo Finance fetches.
BACKFILL_DELAY_SECONDS = float(os.getenv("BACKFILL_DELAY_SECONDS", "2.0"))
BACKFILL_JITTER_SECONDS = float(os.getenv("BACKFILL_JITTER_SECONDS", "1.0"))
INGEST_DELAY_SECONDS = float(os.getenv("INGEST_DELAY_SECONDS", "1.0"))
INGEST_JITTER_SECONDS = float(os.getenv("INGEST_JITTER_SECONDS", "0.5"))
# When the nightly ingestion runs (UTC): after the US close (21:00 UTC in winter,
# 20:00 in summer) and before midnight in Zürich and Frankfurt (23:00 UTC in
# winter, 22:00 in summer). Run after that midnight, Yahoo's newest daily bar of
# the European exchanges fails the OHLC check and is only stored a night later.
INGEST_HOUR_UTC = int(os.getenv("INGEST_HOUR_UTC", "21"))
INGEST_MINUTE_UTC = int(os.getenv("INGEST_MINUTE_UTC", "30"))
# When the nightly history purge runs (UTC): two hours after the ingestion, so
# that the ingestion and its cache reload have finished. It deletes stored
# prices and dividends older than HISTORY_YEARS, which no backfill fetches again.
HISTORY_PURGE_HOUR_UTC = int(os.getenv("HISTORY_PURGE_HOUR_UTC", "23"))
HISTORY_PURGE_MINUTE_UTC = int(os.getenv("HISTORY_PURGE_MINUTE_UTC", "30"))
# Re-fetch a small recent overlap to include delayed bars and provider corrections.
INGEST_OVERLAP_DAYS = int(os.getenv("INGEST_OVERLAP_DAYS", "7"))
# Avoid treating long exchange holidays as missing bars; crypto trades every day.
INGEST_MARKET_GAP_DAYS = int(os.getenv("INGEST_MARKET_GAP_DAYS", "14"))
# Spread full-history checks across this many daily runs.
HISTORY_AUDIT_CYCLE_DAYS = int(os.getenv("HISTORY_AUDIT_CYCLE_DAYS", "30"))
HISTORY_REPAIR_MAX_RANGES_PER_NIGHT = int(
    os.getenv("HISTORY_REPAIR_MAX_RANGES_PER_NIGHT", "50")
)
# Robust outlier check settings for close-to-close returns.
PRICE_OUTLIER_MIN_SAMPLES = int(os.getenv("PRICE_OUTLIER_MIN_SAMPLES", "20"))
PRICE_OUTLIER_SIGMA = float(os.getenv("PRICE_OUTLIER_SIGMA", "8.0"))
PRICE_OUTLIER_MIN_RETURN = float(os.getenv("PRICE_OUTLIER_MIN_RETURN", "0.02"))
PRICE_HARD_MAX_RETURN = float(os.getenv("PRICE_HARD_MAX_RETURN", "0.8"))

# Extra-gentle throttle used by the slow bulk backfill endpoint
# (POST /finance/admin/backfill-missing). "Really slow" on purpose so a
# wholesale backfill never trips Yahoo's rate limiter.
SLOW_BACKFILL_DELAY_SECONDS = float(os.getenv("SLOW_BACKFILL_DELAY_SECONDS", "12.0"))
SLOW_BACKFILL_JITTER_SECONDS = float(os.getenv("SLOW_BACKFILL_JITTER_SECONDS", "4.0"))


def _renamed_setting(name: str, old_name: str, default: str) -> str:
    """Read a setting by its new name, falling back to the name it had before."""
    return os.getenv(name) or os.getenv(old_name) or default


# Retry policy for rate-limit responses during a single symbol fetch.
# The YF_* names are still read so existing deployments keep their values.
YAHOO_MAX_RETRIES = int(_renamed_setting("YAHOO_MAX_RETRIES", "YF_MAX_RETRIES", "5"))
YAHOO_RETRY_BASE_SECONDS = float(
    _renamed_setting("YAHOO_RETRY_BASE_SECONDS", "YF_RETRY_BASE_SECONDS", "4.0")
)
# Backoff base used by the slow mode (waits even longer between retries).
SLOW_YAHOO_RETRY_BASE_SECONDS = float(
    _renamed_setting("SLOW_YAHOO_RETRY_BASE_SECONDS", "SLOW_YF_RETRY_BASE_SECONDS", "10.0")
)