"""One rule for a result printed as a limit, "<5" or ">90": it is judged only where the limit settles the
question. "<5" under a lower limit of 5 is low, "<5" with an upper limit of 6 is within the range, "<5" against
an upper limit of 0.5 may be anything below 5: nobody can tell, and nothing may call it "within range".

The ports are `DoctorLetter.flag` in Swift and `DoctorLetterEngine.EvaluateAgainstRange` in C#; the cases of
tests/test_bounds.py run in all three.
"""
from __future__ import annotations

import math

LOW, HIGH, OK, OPEN = "low", "high", "ok", "open"
CANNOT = "given only as a limit, cannot be judged"

_LESS, _GREATER = ("<", "<=", "≤"), (">", ">=", "≥")


def is_limit(comparator: str | None) -> bool:
    return (comparator or "").strip() in _LESS + _GREATER


def judge(value: float, comparator: str | None, low: float | None, high: float | None,
          below_high: bool = False) -> str:
    """LOW, HIGH, OK or OPEN (a limit that does not settle it) against low..high.

    Both limits belong to the range; with `below_high` the upper one does not ("the target is below 3.0").
    """
    c = (comparator or "").strip()
    if c in _LESS:
        if low is not None and (value < low or (value == low and c == "<")):
            return LOW
        if high is not None and (value > high or (below_high and value == high and c != "<")):
            return OPEN
        # A lower limit of 0 rules nothing out: a measured amount is never below it.
        return OPEN if low is not None and low != 0 else OK
    if c in _GREATER:
        if high is not None and (value > high or (value == high and (c == ">" or below_high))):
            return HIGH
        return OPEN if high is not None or (low is not None and value < low) else OK
    if high is not None and (value > high or (below_high and value == high)):
        return HIGH
    return LOW if low is not None and value < low else OK


def settled(category, value: float, comparator: str | None):
    """`category(value)`, or None when the values a limit allows fall into different categories.

    For categories that follow each other along the scale (a published cut-off table) it is enough
    that both ends of what the limit allows give the same one.
    """
    c = (comparator or "").strip()
    if c in _LESS:
        ends = 0.0, math.nextafter(value, -math.inf) if c == "<" else value
    elif c in _GREATER:
        ends = math.nextafter(value, math.inf) if c == ">" else value, math.inf
    else:
        return category(value)
    first, last = map(category, ends)
    return first if first == last else None
