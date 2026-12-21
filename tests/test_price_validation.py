from datetime import date, timedelta

from app import ingestion, yahoo
from app.price_validation import find_suspicious_bars
from conftest import frame_dates, make_frame, price_row, random_walk


def stored_dates(session):
    return [bar["date"] for bar in session.writes]


def test_real_earnings_drop_is_kept(fake_session):
    closes = random_walk(150, 0.015)
    closes[90:] *= 0.74  # -26% gap that stays
    frame = make_frame(closes)

    written = ingestion._store_frame("TEST", frame)

    assert written == 150
    assert stored_dates(fake_session) == frame_dates(frame)


def test_real_rally_on_calm_etf_is_kept(fake_session):
    closes = random_walk(150, 0.008)
    closes[90:] *= 1.15
    assert ingestion._store_frame("TEST", make_frame(closes)) == 150


def test_isolated_spike_is_skipped(fake_session):
    closes = random_walk(150, 0.015)
    closes[90] *= 1.5  # one bad bar, next day back to normal
    frame = make_frame(closes)

    written = ingestion._store_frame("TEST", frame)

    assert written == 149
    assert frame_dates(frame)[90] not in stored_dates(fake_session)
    # Stored the night before (when it was still the newest bar): removed now that it is confirmed.
    assert fake_session.deletes == [{"symbol": "TEST", "dates": [frame_dates(frame)[90]]}]


def crash_and_rebound_frame():
    """A -12% day the market traded down into, then a +10% rebound that opens at the crash close."""
    closes = random_walk(150, 0.012)
    previous_close = closes[89]
    closes[90] = previous_close * 0.88
    closes[91] = closes[90] * 1.10
    closes[92:] = closes[91] * closes[92:] / closes[92]
    frame = make_frame(closes)
    crash_day, rebound_day = frame.index[90], frame.index[91]
    frame.loc[crash_day, ["Open", "High", "Low"]] = [previous_close * 0.96, previous_close * 0.97, closes[90] * 0.99]
    frame.loc[rebound_day, ["Open", "High", "Low"]] = [closes[90] * 1.01, closes[91] * 1.01, closes[90] * 0.995]
    return frame


def test_real_crash_and_rebound_is_kept(fake_session):
    frame = crash_and_rebound_frame()

    assert ingestion._store_frame("TEST", frame) == 150
    assert fake_session.deletes == []


def test_audit_does_not_flag_a_crash_and_rebound():
    frame = crash_and_rebound_frame()
    bars = [
        {"date": timestamp.date(), "open": row.Open, "high": row.High, "low": row.Low, "close": row.Close}
        for timestamp, row in frame.iterrows()
    ]
    assert find_suspicious_bars(bars) == []


def test_glitch_close_inside_a_stretched_range_is_skipped(fake_session):
    closes = random_walk(150, 0.015)
    frame = make_frame(closes)
    glitch_day = frame.index[90]
    # Yahoo stretched the high to a wrong close; the next day trades nowhere near it.
    frame.loc[glitch_day, ["Close", "High"]] = [closes[90] * 1.5, closes[90] * 1.5]

    assert ingestion._store_frame("TEST", frame) == 149
    assert frame_dates(frame)[90] not in stored_dates(fake_session)


def test_gap_fill_uses_the_range_of_the_stored_bar_after_it(fake_session):
    stored_closes = random_walk(61, 0.01)
    start = date(2024, 1, 1) - timedelta(days=60)
    prior_rows = [price_row(start + timedelta(days=offset), close) for offset, close in enumerate(stored_closes)]
    level = stored_closes[-1]
    gap_frame = make_frame([level * 0.85], start="2024-01-02")
    gap_frame[["Open", "High"]] = level * 0.98
    gap_frame["Low"] = level * 0.84
    # The stored day after the gap opened at the crash level and rebounded.
    next_stored = price_row(date(2024, 1, 3), level * 0.97)
    next_stored.low, next_stored.open = level * 0.85, level * 0.85
    fake_session.reads = [list(reversed(prior_rows)), [next_stored]]

    assert ingestion._store_frame("TEST", gap_frame) == 1
    assert fake_session.deletes == []


def test_real_moves_delete_nothing(fake_session):
    closes = random_walk(150, 0.015)
    closes[90:] *= 0.74
    ingestion._store_frame("TEST", make_frame(closes))
    assert fake_session.deletes == []


def test_gap_fill_is_checked_against_the_stored_bar_after_it(fake_session):
    stored_closes = random_walk(61, 0.01)
    start = date(2023, 10, 2)
    prior_rows = [price_row(start + timedelta(days=offset), close) for offset, close in enumerate(stored_closes)]
    level = stored_closes[-1]
    gap_frame = make_frame([level * 1.6], start="2024-01-02")
    next_stored = price_row(date(2024, 1, 3), level * 1.001)
    fake_session.reads = [list(reversed(prior_rows)), [next_stored]]

    # Without the bar after the gap, a 60% jump on the last bar would be stored.
    assert ingestion._store_frame("TEST", gap_frame) == 0
    assert fake_session.deletes == [{"symbol": "TEST", "dates": [date(2024, 1, 2)]}]


def test_hundredfold_glitch_is_skipped_even_without_history(fake_session):
    closes = random_walk(10, 0.01)
    closes[5] *= 100
    frame = make_frame(closes)

    assert ingestion._store_frame("TEST", frame) == 9
    assert frame_dates(frame)[5] not in stored_dates(fake_session)


def test_last_bar_waits_only_above_hard_limit(fake_session):
    big_move = random_walk(100, 0.01)
    big_move[-1] *= 1.3  # abnormal but plausible: stored now
    assert ingestion._store_frame("TEST", make_frame(big_move)) == 100

    fake_session.writes.clear()
    impossible_move = random_walk(100, 0.01)
    impossible_move[-1] *= 3  # above the 80% hard limit: wait for the next bar
    assert ingestion._store_frame("TEST", make_frame(impossible_move)) == 99


def test_spike_check_uses_stored_bars_before_the_frame(fake_session):
    stored_closes = random_walk(61, 0.01)
    start = date(2023, 10, 2)
    stored_rows = [price_row(start + timedelta(days=offset), close) for offset, close in enumerate(stored_closes)]
    fake_session.reads = [list(reversed(stored_rows))]  # the query reads newest first
    level = stored_closes[-1]
    frame = make_frame([level * 1.6, level, level * 1.001], start="2024-01-02")

    assert ingestion._store_frame("TEST", frame) == 2
    assert frame_dates(frame)[0] not in stored_dates(fake_session)


def test_upserts_are_sent_as_one_batch(fake_session):
    ingestion._store_frame("TEST", make_frame(random_walk(30, 0.01)))
    assert fake_session.commits == 1
    assert len(fake_session.writes) == 30


def test_invalid_ohlc_bar_is_skipped(fake_session, monkeypatch):
    warnings = []
    monkeypatch.setattr(ingestion, "_log_warning", lambda symbol, message: warnings.append(message))
    frame = make_frame(random_walk(10, 0.01))
    frame.iloc[4, frame.columns.get_loc("High")] = 1.0  # high below low
    frame.iloc[6, frame.columns.get_loc("Open")] = float("nan")  # no open sent
    assert ingestion._store_frame("TEST", frame) == 8
    # The log shows what was rejected, so a recurring cause can be told apart.
    assert f"Skipped invalid OHLC bar for TEST on {frame_dates(frame)[4]} (open " in warnings[0]
    assert "high 1.0, low" in warnings[0]
    assert warnings[1].startswith(f"Skipped invalid OHLC bar for TEST on {frame_dates(frame)[6]} (open missing, high ")


def test_readjusted_history_is_detected(fake_session):
    frame = make_frame([100, 101, 102, 103, 104])
    days = frame_dates(frame)
    fake_session.reads = [[price_row(day, close / 0.98) for day, close in zip(days, [100, 101, 102, 103])]]
    assert ingestion._history_was_readjusted("TEST", frame)


def test_matching_history_is_not_readjusted(fake_session):
    frame = make_frame([100, 101, 102, 103, 104])
    days = frame_dates(frame)
    # Only the newest stored day differs: it was a still-open trading day.
    stored = [price_row(day, close) for day, close in zip(days, [100, 101, 102, 90])]
    fake_session.reads = [stored]
    assert not ingestion._history_was_readjusted("TEST", frame)


def test_ingest_daily_refetches_full_window_after_split(fake_session, monkeypatch):
    frame = make_frame([50, 50.5, 51, 51.5, 52])
    days = frame_dates(frame)
    fake_session.reads = [
        [(days[3],)],  # MAX(date)
        [price_row(day, close * 2) for day, close in zip(days, [50, 50.5, 51, 51.5])],
    ]
    monkeypatch.setattr(yahoo, "download", lambda *arguments, **keywords: frame)
    backfilled = []
    monkeypatch.setattr(ingestion, "backfill", lambda symbol, **keywords: backfilled.append(symbol) or 2500)

    assert ingestion.ingest_daily("TEST") == 2500
    assert backfilled == ["TEST"]
    assert fake_session.writes == []


def test_audit_flags_spikes_and_invalid_bars_but_not_crashes():
    closes = random_walk(120, 0.012)
    closes[60:] *= 0.88  # crash that stays: not suspicious
    closes[100] *= 1.4  # isolated spike: suspicious
    start = date(2024, 1, 1)
    bars = [
        {"date": start + timedelta(days=offset), "open": close, "high": close * 1.005,
         "low": close * 0.995, "close": close, "volume": 1}
        for offset, close in enumerate(closes)
    ]
    bars[30]["high"] = None

    assert find_suspicious_bars(bars) == [bars[30]["date"], bars[100]["date"]]


def test_only_one_bulk_job_runs_at_a_time():
    with ingestion._exclusive_bulk_job("first job"):
        try:
            with ingestion._exclusive_bulk_job("second job"):
                raise AssertionError("second job must not start")
        except ingestion.IngestionAlreadyRunning:
            pass
    with ingestion._exclusive_bulk_job("third job"):
        pass


def test_history_purge_keeps_the_same_calendar_day_history_years_ago(monkeypatch):
    monkeypatch.setattr(ingestion, "HISTORY_YEARS", 10)
    assert ingestion.history_purge_cutoff(date(2026, 12, 8)) == date(2016, 12, 8)
    assert ingestion.history_purge_cutoff(date(2028, 2, 29)) == date(2018, 2, 28)


def test_history_purge_never_cuts_into_the_coverage_window(monkeypatch):
    monkeypatch.setattr(ingestion, "HISTORY_YEARS", 10)
    for today in (date(2026, 12, 8), date(2028, 2, 29), date(2027, 1, 1), date(2030, 6, 15)):
        assert ingestion.history_purge_cutoff(today) <= ingestion._window_start(today)


def test_history_purge_deletes_old_prices_and_dividends(monkeypatch):
    from app import db
    from conftest import FakeSession

    class StatementRecordingSession(FakeSession):
        def __init__(self):
            super().__init__()
            self.statements = []

        def execute(self, statement, params=None, **options):
            self.statements.append(str(statement))
            return super().execute(statement, params, **options)

    session = StatementRecordingSession()
    monkeypatch.setattr(db, "SessionLocal", lambda: session)
    monkeypatch.setattr(ingestion, "log_event", lambda *arguments, **keywords: None)
    monkeypatch.setattr(ingestion, "HISTORY_YEARS", 10)

    result = ingestion.purge_old_history(today=date(2026, 12, 8))

    assert session.statements == [
        "DELETE FROM daily_prices WHERE date < :cutoff",
        "DELETE FROM dividends WHERE date < :cutoff",
    ]
    assert session.deletes == [{"cutoff": date(2016, 12, 8)}, {"cutoff": date(2016, 12, 8)}]
    assert session.commits == 2
    assert result["cutoff"] == date(2016, 12, 8)


def test_scheduled_history_purge_is_skipped_while_another_bulk_job_runs(monkeypatch):
    from app import main, price_repository

    def must_not_delete(*arguments, **keywords):
        raise AssertionError("the purge must not run during another bulk job")

    monkeypatch.setattr(price_repository, "delete_bars_before", must_not_delete)
    with ingestion._exclusive_bulk_job("daily ingestion"):
        main._scheduled_history_purge()
