from contextlib import asynccontextmanager

from apscheduler.schedulers.background import BackgroundScheduler
from fastapi import FastAPI, Request
from fastapi.middleware.cors import CORSMiddleware
from fastapi.middleware.gzip import GZipMiddleware
from fastapi.responses import JSONResponse
from sqlalchemy.exc import OperationalError

from . import cache, catalog
from .config import HISTORY_PURGE_HOUR_UTC, HISTORY_PURGE_MINUTE_UTC, INGEST_HOUR_UTC, INGEST_MINUTE_UTC
from .db import SessionLocal
from .ingestion import IngestionAlreadyRunning, ingest_daily_all, purge_old_history
from .logging_config import get_logger, log_event
from .routers.finance import router as finance_router
from .routers.homes import router as homes_router
from .routers.storage import router as storage_router

logger = get_logger("main")


def _log_skipped_run(message: str) -> None:
    """Record a skipped scheduled run in api_logs too, so a quiet night is never unexplained."""
    logger.warning(message)
    log_event("WARNING", message, logger_name="scheduler", success=False)


def _scheduled_ingest():
    try:
        ingest_daily_all()
    except IngestionAlreadyRunning:
        _log_skipped_run("Scheduled daily ingestion skipped: another ingestion or backfill job is still running.")
        return
    catalog.load()
    cache.load()
    logger.info("Cache refreshed after scheduled ingestion.")


def _scheduled_history_purge():
    try:
        purge_old_history()
    except IngestionAlreadyRunning:
        _log_skipped_run("Scheduled history purge skipped: an ingestion or backfill job is still running.")


@asynccontextmanager
async def lifespan(_app: FastAPI):
    catalog.load()
    cache.load()
    scheduler = None
    if SessionLocal is not None:
        scheduler = BackgroundScheduler(timezone="UTC")
        scheduler.add_job(_scheduled_ingest, "cron", hour=INGEST_HOUR_UTC, minute=INGEST_MINUTE_UTC)
        scheduler.add_job(
            _scheduled_history_purge, "cron", hour=HISTORY_PURGE_HOUR_UTC, minute=HISTORY_PURGE_MINUTE_UTC
        )
        scheduler.start()
        logger.info(
            "Daily ingestion scheduler started (daily at %02d:%02d UTC, history purge at %02d:%02d UTC).",
            INGEST_HOUR_UTC, INGEST_MINUTE_UTC, HISTORY_PURGE_HOUR_UTC, HISTORY_PURGE_MINUTE_UTC,
        )
    else:
        logger.warning("DATABASE_URL not set — scheduler disabled.")
    yield
    if scheduler is not None:
        scheduler.shutdown(wait=False)


app = FastAPI(
    title="Randata Finance API",
    description="Daily financial data (FX pairs, indexes, precious metals, stocks, ETFs, and crypto) sourced from Yahoo Finance and stored in MySQL.",
    version="1.3",
    lifespan=lifespan,
)

app.add_middleware(
    CORSMiddleware,
    allow_origins=["*"],
    allow_methods=["GET", "POST", "PUT", "PATCH", "DELETE"],
    allow_headers=["*"],
)

app.add_middleware(GZipMiddleware, minimum_size=4096, compresslevel=5)


@app.exception_handler(OperationalError)
async def database_unavailable(request: Request, error: OperationalError):
    """A database that cannot be reached answers 503 instead of a bare 500.

    Handlers for specific exception classes run inside the CORS middleware,
    so browsers can read this answer.
    """
    logger.error("Database unavailable for %s: %s", request.url.path, error)
    return JSONResponse(status_code=503, content={"detail": "The database is unavailable right now."})


@app.exception_handler(Exception)
async def unexpected_error(request: Request, error: Exception):
    """Any other unhandled error: a JSON 500 that still carries the CORS header.

    Starlette runs this handler outside the CORS middleware, so the header is
    added here (allow_origins is "*"); browsers then show the real status
    instead of a CORS error. Starlette re-raises the error afterwards, so the
    server log keeps its traceback.
    """
    return JSONResponse(
        status_code=500,
        content={"detail": "Internal Server Error"},
        headers={"Access-Control-Allow-Origin": "*"},
    )


@app.get("/")
async def root():
    return {"message": "Randata Finance API"}


@app.get("/health")
async def health():
    return {"status": "ok", "version": app.version}


app.include_router(finance_router, prefix="/finance", tags=["Finance"])
app.include_router(storage_router, prefix="/storage", tags=["Storage"])
app.include_router(homes_router, prefix="/homes", tags=["Homes"])
