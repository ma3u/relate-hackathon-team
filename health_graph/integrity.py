"""Numbers in a paper that must fit each other: checks a computer can do (issue #34).

Code checks the arithmetic, a model finds the passage and quotes it, a person judges. A failed
check says "look closer": a rounding, a typo, a skewed distribution or a mistake. It never says
misconduct. What each check rests on:

- p from a confidence interval: Altman DG, Bland JM. How to obtain the P value from a confidence
  interval. BMJ 2011;343:d2304. For a ratio (RR, OR, HR) on the log scale, for a difference as it is.
- GRIM: Brown NJL, Heathers JAJ. The GRIM test. Soc Psychol Personal Sci 2017;8:363. A mean of
  n whole numbers (or n answers to k whole-number items) can only take values total / (n * k).
- A standard deviation larger than the mean of a quantity that cannot be negative: the
  distribution is skewed and "mean +/- SD" misleads; one larger than mean * sqrt(n) is impossible.
- A percentage must fit its count and denominator.

Niedenthal and Uehleke (Z Phytother 2026) found impossible dispersions and p-values that do not
fit the data in a registered, peer-reviewed trial that three language models first called sound.
"""
from __future__ import annotations

import math
from decimal import ROUND_HALF_UP, Decimal

Z95 = 1.959964


def p_from_ci(estimate: float, low: float, high: float, ratio: bool = True) -> float:
    """Two-sided p-value implied by an estimate and its 95% confidence interval (Altman & Bland)."""
    if ratio:
        if min(estimate, low, high) <= 0:
            raise ValueError("a ratio and its interval must be positive")
        estimate, low, high = math.log(estimate), math.log(low), math.log(high)
    se = (high - low) / (2 * Z95)
    if se <= 0:
        raise ValueError("the upper limit must be above the lower one")
    return math.erfc(abs(estimate / se) / math.sqrt(2))


def format_p(p: float) -> str:
    """As a paper would print it: p < 0.001, p = 0.005, p = 0.75."""
    if p < 0.001:
        return "p < 0.001"
    return f"p = {p:.3f}" if p < 0.01 else f"p = {p:.2f}"


def ci_centred(estimate: float, low: float, high: float, ratio: bool = True, tolerance: float = 0.2) -> bool:
    """Is the estimate in the middle of its interval (on the log scale for a ratio)?

    Rounding moves it a little; more than `tolerance` of the half-width points to a typo or to an
    interval that was not computed the usual way.
    """
    if ratio:
        estimate, low, high = math.log(estimate), math.log(low), math.log(high)
    half = (high - low) / 2
    return abs(estimate - (low + high) / 2) <= tolerance * half


def p_fits(reported: float, estimate: float, low: float, high: float, ratio: bool = True) -> list[str]:
    """Why a reported p-value does not fit the interval; empty when it does.

    The interval is usually printed to two decimals, so the recomputed p is approximate: only a
    different side of 0.05, or a difference of more than a factor of three, counts.
    """
    computed = p_from_ci(estimate, low, high, ratio)
    reasons = []
    if (computed < 0.05) != (reported < 0.05) and not math.isclose(computed, 0.05, abs_tol=0.005):
        reasons.append(f"reported p = {reported:g}, but the interval implies {format_p(computed)}: "
                       "the two lie on different sides of 0.05")
    elif reported >= 0.001 and computed >= 0.001 and abs(math.log10(computed / reported)) > math.log10(3):
        reasons.append(f"reported p = {reported:g}, but the interval implies {format_p(computed)}")
    if not ci_centred(estimate, low, high, ratio):
        reasons.append("the estimate is not in the middle of its interval")
    return reasons


def _round(x: float, decimals: int) -> Decimal:
    return Decimal(str(x)).quantize(Decimal(1).scaleb(-decimals), rounding=ROUND_HALF_UP)


def grim(mean: float, n: int, decimals: int, items: int = 1) -> bool:
    """Can n answers on `items` whole-number items have this mean, printed to `decimals`?"""
    if n <= 0 or items <= 0:
        raise ValueError("n and items must be positive")
    target = _round(mean, decimals)
    cells = n * items
    centre = round(mean * cells)
    return any(_round(total / cells, decimals) == target for total in (centre - 1, centre, centre + 1))


def dispersion(mean: float, sd: float, n: int | None = None) -> list[str]:
    """What a mean and SD of a quantity that cannot be negative say about the distribution."""
    if mean < 0 or sd < 0:
        raise ValueError("this check is for quantities that cannot be negative")
    if n and n > 1 and sd > mean * math.sqrt(n):
        return [f"impossible: an SD of {sd:g} with a mean of {mean:g} in {n} values that cannot be negative"]
    if sd > mean:
        return [f"skewed: the SD ({sd:g}) is larger than the mean ({mean:g}) of a quantity that cannot be "
                "negative, so mean +/- SD misleads; ask for the median and quartiles"]
    return []


def percent_fits(count: int, n: int, percent: float, decimals: int = 1) -> bool:
    """Does a printed percentage fit count / n, with the usual rounding?"""
    if n <= 0:
        raise ValueError("n must be positive")
    printed = _round(percent, decimals)
    exact = count * 100 / n
    # half up and half to even differ at .5: accept either
    return printed in (_round(exact, decimals), Decimal(str(exact)).quantize(printed))
