"""Checks that decide whether a daily price bar is trustworthy.

Two rules, used both when fetching new bars and when auditing stored ones:

1. Structure: open, high, low and close are positive, finite and consistent.
2. Spikes: a close that jumps away and comes straight back (an isolated
   provider glitch) is rejected. Real moves such as earnings gaps, crashes or
   rallies stay at their new level on the following days and are kept. A
   crash followed by a rebound also jumps away and comes back, but the market
   traded most of the way down and back up: the crash day's low-high range
   reaches back towards the previous close, and the rebound day's range starts
   near the crash close. A glitch bar sits apart from its neighbours, so it is
   rejected only when it is disconnected from them.
"""

import math
import statistics
from datetime import date
from typing import NamedTuple

import pandas as pd

from .config import (
    PRICE_HARD_MAX_RETURN,
    PRICE_OUTLIER_MIN_RETURN,
    PRICE_OUTLIER_MIN_SAMPLES,
    PRICE_OUTLIER_SIGMA,
)

# How many recent close-to-close moves are used to judge whether a new move is abnormal.
RECENT_MOVES_WINDOW = 60
# Moves across a weekend plus a holiday still count as one daily move.
MAX_DAILY_MOVE_GAP_DAYS = 4
# Relative slack allowed when checking that open and close lie between low and high.
_OHLC_TOLERANCE = 0.005
# Median absolute deviation x 1.4826 estimates the standard deviation of normal data.
_DEVIATION_TO_STANDARD_DEVIATION = 1.4826
# A jump is connected to its neighbour bar when the price gap between them is at
# most this share of the jump: the market traded part of the way, so it is real.
# On 10 years of Yahoo history for 262 assets, real crash and rebound days
# (March 2020, 5 August 2024) reach 0.68 at most, provider glitches 0.85 at least.
CONNECTED_GAP_SHARE = 0.75


class PricePoint(NamedTuple):
    """One day's close and, when known, its low-high range."""

    date: date
    close: float
    low: float | None = None
    high: float | None = None


def _price_range(point: PricePoint) -> tuple[float, float]:
    """The point's low-high range; just the close when the range is unknown."""
    if point.low is None or point.high is None:
        return point.close, point.close
    return min(point.low, point.close), max(point.high, point.close)


def _gap_to_range(price: float, point: PricePoint) -> float:
    """How far a price lies outside a day's low-high range, relative to the price (0 inside it)."""
    low, high = _price_range(point)
    return max(low - price, price - high, 0.0) / price


def _is_connected(gap: float, move: float) -> bool:
    """Whether the price gap between two bars is small next to the move between their closes."""
    return gap <= CONNECTED_GAP_SHARE * abs(move)


def finite_number(value) -> float | None:
    """The value as a finite float, or None for missing, NaN, infinite or non-numeric values."""
    if value is None or pd.isna(value):
        return None
    try:
        number = float(value)
    except (TypeError, ValueError, OverflowError):
        return None
    return number if math.isfinite(number) else None


def valid_ohlc(values) -> bool:
    """Whether (open, high, low, close) are positive, finite and consistent with each other."""
    try:
        open_price, high, low, close = (float(value) for value in values)
    except (TypeError, ValueError, OverflowError):
        return False
    return (
        all(math.isfinite(value) and value > 0 for value in (open_price, high, low, close))
        and low <= high
        and low * (1 - _OHLC_TOLERANCE) <= open_price <= high * (1 + _OHLC_TOLERANCE)
        and low * (1 - _OHLC_TOLERANCE) <= close <= high * (1 + _OHLC_TOLERANCE)
    )


def is_abnormal_move(move: float, recent_moves: list[float], elapsed_days: int = 1) -> bool:
    """Whether a close-to-close move is far outside the asset's recent behaviour.

    Above PRICE_HARD_MAX_RETURN a move is always abnormal. Otherwise, once there
    are enough recent moves, it is compared with a robust z-score: the median
    absolute deviation of recent moves, scaled to a standard deviation. The
    limit widens with the square root of the days elapsed and never drops
    below PRICE_OUTLIER_MIN_RETURN.
    """
    if abs(move) > PRICE_HARD_MAX_RETURN:
        return True
    if len(recent_moves) < PRICE_OUTLIER_MIN_SAMPLES:
        return False
    typical_move = statistics.median(recent_moves)
    deviation = statistics.median(abs(value - typical_move) for value in recent_moves)
    gap_scale = math.sqrt(max(1, elapsed_days - 2))
    limit = max(
        PRICE_OUTLIER_SIGMA * _DEVIATION_TO_STANDARD_DEVIATION * deviation * gap_scale,
        PRICE_OUTLIER_MIN_RETURN * gap_scale,
    )
    return abs(move - typical_move) > limit


def _is_isolated_spike(
    previous: PricePoint, point: PricePoint, following: PricePoint, recent_moves: list[float]
) -> bool:
    """Whether a bar jumps abnormally away, comes back, and is disconnected from a neighbour.

    The close comes back when the next close returns at least halfway to the
    previous close, with both moves abnormal. That alone also matches a crash
    and its rebound, so the bar is a glitch only if its range stays far from
    the previous close, or the next bar's range stays far from its close.
    """
    move_in = point.close / previous.close - 1
    move_out = following.close / point.close - 1
    comes_back = abs(following.close / previous.close - 1) < abs(move_in) / 2
    if not (
        comes_back
        and is_abnormal_move(move_in, recent_moves, (point.date - previous.date).days)
        and is_abnormal_move(move_out, recent_moves, (following.date - point.date).days)
    ):
        return False
    traded_into = _is_connected(_gap_to_range(previous.close, point), move_in)
    traded_out_of = _is_connected(_gap_to_range(point.close, following), move_out)
    return not (traded_into and traded_out_of)


def find_price_spikes(points: list) -> set[int]:
    """Indexes of isolated spikes in a chronological list of price points.

    Each point is a PricePoint, or a (date, close) pair when no range is known.
    A spike jumps abnormally away from the previous kept close, the next close
    comes back at least halfway with another abnormal move, and the bar is
    disconnected from its neighbours (see `_is_isolated_spike`). A real move
    stays at its new level, or trades its way there and back, so it is kept.
    Without ranges, every reversal counts as disconnected. The last bar has no
    next bar to confirm a reversal, so it is only rejected above the hard move
    limit; the nightly overlap window re-checks it once the next bar exists.
    """
    points = [PricePoint(*point) for point in points]
    spikes = set()
    if not points:
        return spikes
    recent_moves = []
    previous = points[0]
    for index in range(1, len(points)):
        point = points[index]
        move_in = point.close / previous.close - 1
        elapsed_days = (point.date - previous.date).days
        if index + 1 < len(points):
            is_spike = _is_isolated_spike(previous, point, points[index + 1], recent_moves)
        else:
            is_spike = abs(move_in) > PRICE_HARD_MAX_RETURN
        if is_spike:
            spikes.add(index)
            continue
        if elapsed_days <= MAX_DAILY_MOVE_GAP_DAYS:
            recent_moves.append(move_in)
            recent_moves = recent_moves[-RECENT_MOVES_WINDOW:]
        previous = point
    return spikes


def frame_to_bars(symbol: str, frame: pd.DataFrame) -> tuple[list[dict], list[dict]]:
    """Split a Yahoo frame into upsert-ready bar dicts and its structurally invalid rows.

    Each invalid row is {date, open, high, low, close}, a price being None when
    Yahoo sent none, so the log can show what was rejected.
    """
    bars = []
    invalid_rows = []
    for timestamp, row in frame.sort_index().iterrows():
        open_price, high, low, close = (
            finite_number(row[column]) for column in ("Open", "High", "Low", "Close")
        )
        if not valid_ohlc((open_price, high, low, close)):
            invalid_rows.append({
                "date": timestamp.date(), "open": open_price, "high": high, "low": low, "close": close,
            })
            continue
        volume = finite_number(row["Volume"])
        bars.append({
            "symbol": symbol,
            "date":   timestamp.date(),
            "open":   open_price,
            "high":   high,
            "low":    low,
            "close":  close,
            "volume": int(volume) if volume is not None else None,
        })
    return bars, invalid_rows


def find_suspicious_bars(bars: list[dict]) -> list:
    """Dates of stored bars that are structurally invalid or isolated price spikes."""
    suspicious = []
    points = []
    for bar in bars:
        if valid_ohlc((bar["open"], bar["high"], bar["low"], bar["close"])):
            points.append(bar_to_point(bar))
        else:
            suspicious.append(bar["date"])
    suspicious.extend(points[index].date for index in find_price_spikes(points))
    return sorted(suspicious)


def bar_to_point(bar: dict) -> PricePoint:
    """The price point of a bar dict (date, open, high, low, close, ...)."""
    return PricePoint(bar["date"], bar["close"], bar["low"], bar["high"])
