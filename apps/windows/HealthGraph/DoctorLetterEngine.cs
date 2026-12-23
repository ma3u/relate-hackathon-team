#nullable enable

using System.Globalization;
using System.Net;
using System.Text;

namespace Klarbefund.Windows.HealthGraph;

public enum DoctorLetterDetail
{
    Brief,
    Full,
}

public sealed record DoctorLetterVariant(string Kind, string? RiskId = null, string? RiskName = null)
{
    public static DoctorLetterVariant Gp() => new("gp", null, null);
    public static DoctorLetterVariant Specialist(string riskId, string? riskName = null) => new("specialist", riskId, riskName);
    public bool IsSpecialist => string.Equals(Kind, "specialist", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(RiskId);
}

public sealed record DoctorLetterRiskLink(
    string FromId,
    string FromName,
    string ToId,
    string ToName,
    string? Summary);

public sealed record DoctorLetterPoint(
    string ObservationId,
    string Code,
    string Display,
    double? Value,
    string? Comparator,
    string Unit,
    string Date,
    double? LabLow,
    double? LabHigh,
    string? LabText,
    string? SourceLine,
    string? SourceKind,
    string? ReportTitle,
    string? Performer,
    string RangeStatus,
    string RangeLabel,
    string? RangeSource,
    double? TargetLow,
    double? TargetHigh,
    double? OptimalLow,
    double? OptimalHigh,
    string? ConvertedNote);

public sealed record DoctorLetterTopic(
    string Severity,
    string Code,
    string Title,
    string LatestDisplay,
    string Date,
    string Unit,
    string Explanation,
    string? Question,
    double Score,
    double? TargetLow,
    double? TargetHigh,
    double? OptimalLow,
    double? OptimalHigh,
    IReadOnlyList<DoctorLetterPoint> History);

public sealed record DoctorLetterWearableSummary(
    string Code,
    string Name,
    string Unit,
    int RecentWeeks,
    double RecentMean,
    int PriorWeeks,
    double? PriorMean,
    double LatestValue,
    string LatestDate);

public sealed record DoctorLetterAnswerItem(
    string LinkId,
    string Question,
    string AnswerText,
    string? Protocol,
    string Authored,
    bool RiskFactor);

public sealed record DoctorLetter(
    string Language,
    DoctorLetterVariant Variant,
    DoctorLetterDetail Detail,
    string Today,
    long? BirthYear,
    string? Sex,
    IReadOnlyList<DoctorLetterRiskLink> RiskLinks,
    IReadOnlyList<DoctorLetterTopic> RedTopics,
    IReadOnlyList<DoctorLetterTopic> YellowTopics,
    IReadOnlyList<DoctorLetterPoint> LatestPrintedValues,
    IReadOnlyList<(string Code, string Title, string Unit, IReadOnlyList<DoctorLetterPoint> Points)> MarkerTrends,
    IReadOnlyList<DoctorLetterWearableSummary> Wearables,
    IReadOnlyList<DoctorLetterAnswerItem> Answers,
    IReadOnlyList<string> DoctorQuestions,
    IReadOnlyList<Dictionary<string, object?>> Assessments)
{
    public string ToMarkdown() => DoctorLetterRenderer.RenderMarkdown(this);
    public string ToHtml() => DoctorLetterRenderer.RenderHtml(this);
}

public enum RangeJudgment
{
    Within,
    OutsideOptimal,
    BelowLow,
    AboveHigh,
    Unsettled,
    NoRange,
}

internal sealed record ReferenceRangeRow(
    string Code,
    string Ucum,
    string Sex,
    double? Low,
    double? High,
    string? ValidFrom,
    string? ValidUntil,
    string? Source,
    string? SupersededBy,
    string? Basis,
    string? Analyte,
    string? Group,
    double? OptimalLow,
    double? OptimalHigh);

/// <summary>
/// Builds and renders GP and Specialist doctor's letters in Brief (1-page) and Full views,
/// localized in German (<c>de</c>) and English (<c>en</c>), matching
/// <c>health_graph/letter.py</c>, <c>docs/MAC.md</c>, and <c>swift/Sources/HealthGraph/DoctorLetter*.swift</c>.
/// </summary>
public static class DoctorLetterEngine
{
    internal const int BriefMaxAgeDays = 548; // ~18 months
    private const int MaxBriefRed = 4;
    private const int MaxBriefYellow = 3;

    private static readonly Dictionary<string, string> UnitAliases = new(StringComparer.Ordinal)
    {
        ["ug/ml"] = "mg/l",
        ["ng/ml"] = "ug/l",
        ["m[iu]/l"] = "miu/l",
        ["u[iu]/ml"] = "miu/l",
        ["uiu/ml"] = "miu/l",
        ["pg/ml"] = "ng/l",
        ["mm[hg]"] = "mmhg",
        ["iu/l"] = "u/l",
        ["[iu]/l"] = "u/l",
        ["k/ul"] = "10*9/l",
        ["g/l"] = "g/l",
        ["mg/dl"] = "mg/dl",
        ["mmol/l"] = "mmol/l",
    };

    private static readonly Dictionary<string, double> MolarFactors = new(StringComparer.Ordinal)
    {
        ["22748-8"] = 38.67,
        ["13457-7"] = 38.67,
        ["18262-6"] = 38.67,
        ["2089-1"] = 38.67,
        ["14646-4"] = 38.67,
        ["2085-9"] = 38.67,
        ["14647-2"] = 38.67,
        ["2093-3"] = 38.67,
        ["70204-3"] = 38.67,
        ["43396-1"] = 38.67,
        ["14927-8"] = 88.57,
        ["2571-8"] = 88.57,
        ["2345-7"] = 18.016,
        ["1558-6"] = 18.016,
    };

    private static readonly HashSet<string> VitaminDCodes = new(StringComparer.Ordinal) { "62292-8", "68438-1", "1989-3" };

    public static string NormalizeUnit(string? unit)
    {
        var s = (unit ?? string.Empty).Replace(" ", string.Empty, StringComparison.Ordinal)
            .ToLowerInvariant()
            .Replace("µ", "u", StringComparison.Ordinal)
            .Replace("μ", "u", StringComparison.Ordinal);
        return UnitAliases.GetValueOrDefault(s, s);
    }

    public static double? ConvertUnit(string? code, double value, string? fromUnit, string? toUnit)
    {
        var u = NormalizeUnit(fromUnit);
        var t = NormalizeUnit(toUnit);
        if (string.IsNullOrEmpty(u) || string.IsNullOrEmpty(t)) return null;
        if (u == t) return value;
        if (u == "g/l" && t == "mg/dl") return value * 100.0;
        if (u == "mg/dl" && t == "g/l") return value / 100.0;
        if (u == "ukat/l" && t == "u/l") return value * 60.0;
        if (u == "u/l" && t == "ukat/l") return value / 60.0;
        if (code is not null && VitaminDCodes.Contains(code))
        {
            if (u == "nmol/l" && t == "ug/l") return value / 2.496;
            if (u == "ug/l" && t == "nmol/l") return value * 2.496;
        }
        if (string.Equals(code, "2160-0", StringComparison.Ordinal))
        {
            if (u == "umol/l" && t == "mg/dl") return value / 88.42;
            if (u == "mg/dl" && t == "umol/l") return value * 88.42;
        }
        if (code is not null && MolarFactors.TryGetValue(code, out var factor))
        {
            if (u == "mg/dl" && t == "mmol/l") return value / factor;
            if (u == "mmol/l" && t == "mg/dl") return value * factor;
        }
        return null;
    }

    public static bool IsLimit(string? comparator) =>
        (comparator ?? string.Empty).Trim() is "<" or "<=" or "≤" or ">" or ">=" or "≥";

    /// <summary>
    /// A printed "&lt;5" or "&gt;90" is judged only where the limit settles it, the rule of <c>health_graph/bounds.py</c>:
    /// "&lt;5" under a lower limit of 5 is low; against 0.5, or against 3 to 30, it may be inside or outside
    /// (<see cref="RangeJudgment.Unsettled"/>), never within.
    /// </summary>
    public static (RangeJudgment Judgment, double Excursion) EvaluateAgainstRange(
        double value,
        string? comparator,
        double? low,
        double? high,
        double? optLow = null,
        double? optHigh = null)
    {
        if (low is null && high is null)
            return (RangeJudgment.NoRange, 0);

        var cmp = (comparator ?? string.Empty).Trim();
        if (cmp is "<" or "<=" or "≤")
        {
            if (low is { } lo && (cmp == "<" ? value <= lo : value < lo))
                return (RangeJudgment.BelowLow, ExcursionBelow(value, lo));
            // A lower limit of 0 rules nothing out: a measured amount is never below it.
            if ((high is null || value <= high) && low is null or 0.0)
                return (RangeJudgment.Within, 0);
            return (RangeJudgment.Unsettled, 0);
        }

        if (cmp is ">" or ">=" or "≥")
        {
            if (high is { } hi && (cmp == ">" ? value >= hi : value > hi))
                return (RangeJudgment.AboveHigh, ExcursionAbove(value, hi));
            if (high is null && (low is null || value >= low))
                return (RangeJudgment.Within, 0);
            return (RangeJudgment.Unsettled, 0);
        }

        if (low is { } min && value < min)
            return (RangeJudgment.BelowLow, ExcursionBelow(value, min));
        if (high is { } max && value > max)
            return (RangeJudgment.AboveHigh, ExcursionAbove(value, max));

        if ((optLow is { } oMin && value < oMin) || (optHigh is { } oMax && value > oMax))
        {
            var exc = optHigh is { } oh && value > oh
                ? ExcursionAbove(value, oh)
                : (optLow is { } ol && value < ol ? ExcursionBelow(value, ol) : 0.1);
            return (RangeJudgment.OutsideOptimal, exc);
        }

        return (RangeJudgment.Within, 0);
    }

    private static double ExcursionBelow(double value, double bound) =>
        bound > 0 ? Math.Abs(bound - value) / bound : Math.Abs(bound - value);

    private static double ExcursionAbove(double value, double bound) =>
        bound > 0 ? Math.Abs(value - bound) / bound : Math.Abs(value - bound);

    public static List<(string Id, string Name)> AvailableRisks(HealthStore store, string language = "en")
    {
        var de = string.Equals(language, "de", StringComparison.OrdinalIgnoreCase);
        var list = new List<(string Id, string Name)>();
        foreach (var r in store.QueryObjects(Cypher.LetterRisks))
        {
            var id = r.GetNonEmptyText("id");
            if (id is null) continue;
            var raw = r.GetNonEmptyText("name") ?? id;
            list.Add((id, LocalizeRiskName(id, raw, de)));
        }
        return list;
    }

    public static DoctorLetter Build(
        HealthStore store,
        DoctorLetterVariant? variant = null,
        DoctorLetterDetail detail = DoctorLetterDetail.Brief,
        string language = "en",
        string? today = null)
    {
        var effectiveVariant = variant ?? DoctorLetterVariant.Gp();
        var lang = string.Equals(language, "de", StringComparison.OrdinalIgnoreCase) ? "de" : "en";
        var de = lang == "de";
        var day = string.IsNullOrWhiteSpace(today)
            ? DateTimeOffset.UtcNow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
            : today.Trim();

        var patientRow = store.QueryObjects(Cypher.LetterPatient).FirstOrDefault();
        var birthYear = patientRow?.GetLong("birthYear");
        var sex = patientRow?.GetNonEmptyText("sex");

        var risks = store.QueryObjects(Cypher.LetterRisks);
        var riskById = new Dictionary<string, (string Name, HashSet<string> Codes)>(StringComparer.Ordinal);
        var allRiskMarkerCodes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var r in risks)
        {
            var id = r.GetNonEmptyText("id");
            if (id is null) continue;
            var name = r.GetNonEmptyText("name") ?? id;
            var codes = r.GetStringList("codes").ToHashSet(StringComparer.Ordinal);
            riskById[id] = (name, codes);
            foreach (var c in codes)
                allRiskMarkerCodes.Add(c);
        }

        var resolvedVariant = effectiveVariant;
        HashSet<string>? focusCodes = null;
        var riskLinks = new List<DoctorLetterRiskLink>();
        if (effectiveVariant.IsSpecialist && effectiveVariant.RiskId is { } targetRiskId)
        {
            var displayRiskName = riskById.TryGetValue(targetRiskId, out var rInfo)
                ? rInfo.Name
                : (effectiveVariant.RiskName ?? targetRiskId);
            resolvedVariant = DoctorLetterVariant.Specialist(targetRiskId, LocalizeRiskName(targetRiskId, displayRiskName, de));
            focusCodes = riskById.TryGetValue(targetRiskId, out var rk) ? rk.Codes : [];

            foreach (var l in store.QueryObjects(Cypher.LetterRiskLinks, new Dictionary<string, object?> { ["risk"] = targetRiskId }))
            {
                var fromId = l.GetString("fromId") ?? string.Empty;
                var toId = l.GetString("toId") ?? string.Empty;
                riskLinks.Add(new DoctorLetterRiskLink(
                    fromId,
                    LocalizeRiskName(fromId, l.GetNonEmptyText("fromName") ?? fromId, de),
                    toId,
                    LocalizeRiskName(toId, l.GetNonEmptyText("toName") ?? toId, de),
                    l.GetNonEmptyText("summary")));
            }
        }

        var rawLabs = store.QueryObjects(Cypher.LetterLabValues);
        var distinctCodes = rawLabs
            .Select(r => r.GetNonEmptyText("code"))
            .Where(c => c is not null)
            .Cast<string>()
            .Distinct(StringComparer.Ordinal)
            .ToList();

        var rangesByCode = new Dictionary<string, List<ReferenceRangeRow>>(StringComparer.Ordinal);
        if (distinctCodes.Count > 0)
        {
            foreach (var rr in store.QueryObjects(Cypher.LetterRanges, new Dictionary<string, object?> { ["codes"] = distinctCodes }))
            {
                var code = rr.GetNonEmptyText("code");
                if (code is null) continue;
                var row = new ReferenceRangeRow(
                    code,
                    rr.GetString("ucum") ?? string.Empty,
                    rr.GetNonEmptyText("sex") ?? "any",
                    JsonHelpers.TryGetNumber(rr.GetValueOrDefault("low")),
                    JsonHelpers.TryGetNumber(rr.GetValueOrDefault("high")),
                    rr.GetNonEmptyText("validFrom"),
                    rr.GetNonEmptyText("validUntil"),
                    rr.GetNonEmptyText("source"),
                    rr.GetNonEmptyText("supersededBy"),
                    rr.GetNonEmptyText("basis"),
                    rr.GetNonEmptyText("analyte"),
                    rr.GetNonEmptyText("grp"),
                    JsonHelpers.TryGetNumber(rr.GetValueOrDefault("optimalLow")),
                    JsonHelpers.TryGetNumber(rr.GetValueOrDefault("optimalHigh")));
                if (!rangesByCode.TryGetValue(code, out var list))
                {
                    list = [];
                    rangesByCode[code] = list;
                }
                list.Add(row);
            }
        }

        var allPoints = new List<DoctorLetterPoint>(rawLabs.Count);
        foreach (var obs in rawLabs)
        {
            var code = obs.GetNonEmptyText("code") ?? string.Empty;
            if (focusCodes is not null && !focusCodes.Contains(code))
                continue;

            var id = obs.GetString("id") ?? string.Empty;
            var display = obs.GetNonEmptyText("display") ?? (string.IsNullOrEmpty(code) ? "Observation" : code);
            var val = JsonHelpers.TryGetNumber(obs.GetValueOrDefault("value"));
            var cmp = obs.GetNonEmptyText("comparator");
            var unit = obs.GetString("unit") ?? string.Empty;
            var date = NormalizeDate(obs.GetNonEmptyText("date") ?? obs.GetNonEmptyText("reportDate") ?? string.Empty);
            var labLow = JsonHelpers.TryGetNumber(obs.GetValueOrDefault("labLow"));
            var labHigh = JsonHelpers.TryGetNumber(obs.GetValueOrDefault("labHigh"));
            var labText = obs.GetNonEmptyText("labText");
            var sourceLine = obs.GetNonEmptyText("sourceLine");
            var sourceKind = obs.GetNonEmptyText("sourceKind");
            var reportTitle = obs.GetNonEmptyText("title");
            var performer = obs.GetNonEmptyText("performer");

            var rrSameUnit = SelectRange(rangesByCode, code, unit, sex, date, requireSameUnit: true);
            var rrAnyUnit = rrSameUnit ?? SelectRange(rangesByCode, code, unit, sex, date, requireSameUnit: false);

            var point = EvaluatePoint(
                id, code, display, val, cmp, unit, date,
                labLow, labHigh, labText, sourceLine, sourceKind, reportTitle, performer,
                rrSameUnit, rrAnyUnit, de);
            allPoints.Add(point);
        }

        // Latest values strictly as printed (newest date per LOINC/display)
        var latestByKey = new Dictionary<string, DoctorLetterPoint>(StringComparer.Ordinal);
        foreach (var pt in allPoints)
        {
            var key = string.IsNullOrEmpty(pt.Code) ? "disp:" + pt.Display : "code:" + pt.Code;
            if (!latestByKey.TryGetValue(key, out var existing) || string.CompareOrdinal(pt.Date, existing.Date) >= 0)
                latestByKey[key] = pt;
        }
        var latestPrinted = latestByKey.Values
            .OrderBy(p => p.Display, StringComparer.OrdinalIgnoreCase)
            .ToList();

        // Build per-marker histories for trends & brief red/yellow triage
        var grouped = allPoints
            .Where(p => !string.IsNullOrEmpty(p.Code))
            .GroupBy(p => p.Code, StringComparer.Ordinal)
            .OrderBy(g => g.Last().Display, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var markerTrends = new List<(string Code, string Title, string Unit, IReadOnlyList<DoctorLetterPoint> Points)>();
        var redCandidates = new List<DoctorLetterTopic>();
        var yellowCandidates = new List<DoctorLetterTopic>();

        foreach (var g in grouped)
        {
            var pts = g.OrderBy(p => p.Date, StringComparer.Ordinal).ToList();
            var newest = pts[^1];
            markerTrends.Add((g.Key, newest.Display, newest.Unit, pts));

            var ageDays = AnamnesisEngine.DaysBetween(newest.Date, day);
            if (ageDays > BriefMaxAgeDays || newest.Value is null)
                continue;

            var rr = SelectRange(rangesByCode, newest.Code, newest.Unit, sex, newest.Date, requireSameUnit: false);
            var isRiskMarker = allRiskMarkerCodes.Contains(newest.Code);

            if (rr is not null)
            {
                var convertedLatest = ConvertUnit(newest.Code, newest.Value.Value, newest.Unit, rr.Ucum);
                if (convertedLatest is { } vTarget)
                {
                    var (j, exc) = EvaluateAgainstRange(vTarget, newest.Comparator, rr.Low, rr.High, rr.OptimalLow, rr.OptimalHigh);
                    var targetHistory = ConvertHistory(pts, rr.Ucum, sex, rangesByCode, de);
                    var displayUnit = rr.Ucum;

                    if (j is RangeJudgment.AboveHigh or RangeJudgment.BelowLow && isRiskMarker)
                    {
                        var explanation = BuildRangeExplanation(newest, rr, j, de);
                        redCandidates.Add(new DoctorLetterTopic(
                            "red", newest.Code, newest.Display, FormatValue(newest), newest.Date, displayUnit,
                            explanation, QuestionForTopic(newest, j, de), exc + 1.0,
                            rr.Low, rr.High, rr.OptimalLow, rr.OptimalHigh, targetHistory));
                        continue;
                    }

                    if (j is RangeJudgment.AboveHigh or RangeJudgment.BelowLow or RangeJudgment.OutsideOptimal)
                    {
                        var explanation = BuildRangeExplanation(newest, rr, j, de);
                        yellowCandidates.Add(new DoctorLetterTopic(
                            "yellow", newest.Code, newest.Display, FormatValue(newest), newest.Date, displayUnit,
                            explanation, null, exc,
                            rr.Low, rr.High, rr.OptimalLow, rr.OptimalHigh, targetHistory));
                        continue;
                    }
                }
            }

            // Fallback to lab's printed reference range for yellow triage if outside printed interval
            if (newest.LabLow is not null || newest.LabHigh is not null)
            {
                var (labJ, labExc) = EvaluateAgainstRange(newest.Value.Value, newest.Comparator, newest.LabLow, newest.LabHigh);
                if (labJ is RangeJudgment.AboveHigh or RangeJudgment.BelowLow)
                {
                    var span = FormatSpan(newest.LabLow, newest.LabHigh);
                    var explanation = de
                        ? $"Außerhalb des Laborbereichs ({span} {newest.Unit})".Trim()
                        : $"Outside lab range ({span} {newest.Unit})".Trim();
                    yellowCandidates.Add(new DoctorLetterTopic(
                        "yellow", newest.Code, newest.Display, FormatValue(newest), newest.Date, newest.Unit,
                        explanation, null, labExc,
                        newest.LabLow, newest.LabHigh, null, null, pts));
                }
            }
        }

        var redTopics = redCandidates
            .OrderByDescending(t => t.Score)
            .ThenBy(t => t.Title, StringComparer.OrdinalIgnoreCase)
            .Take(MaxBriefRed)
            .ToList();

        var yellowTopics = yellowCandidates
            .OrderByDescending(t => t.Score)
            .ThenBy(t => t.Title, StringComparer.OrdinalIgnoreCase)
            .Take(MaxBriefYellow)
            .ToList();

        var wearables = BuildWearablesSummary(store.QueryObjects(Cypher.LetterDeviceValues), resolvedVariant, de);

        var rawAnswers = store.QueryObjects(Cypher.LetterAnswers);
        var answers = rawAnswers.Select(a => FormatAnswerRow(a, de)).ToList();

        var questions = new List<string>();
        foreach (var red in redTopics)
        {
            if (!string.IsNullOrEmpty(red.Question) && !questions.Contains(red.Question, StringComparer.Ordinal))
                questions.Add(red.Question);
        }

        var refYear = int.TryParse(day.AsSpan(0, Math.Min(4, day.Length)), NumberStyles.Integer, CultureInfo.InvariantCulture, out var y)
            ? y
            : DateTimeOffset.UtcNow.Year;
        foreach (var q in store.QuestionsForMe(refYear))
        {
            if (!string.Equals(q.GetValueOrDefault("status"), "yes", StringComparison.Ordinal))
                continue;
            var id = q.GetValueOrDefault("question") ?? string.Empty;
            var topic = (de ? GermanTexts.ClinicalQuestion(id, "topic") : null)
                ?? q.GetValueOrDefault("topic")
                ?? q.GetValueOrDefault("title")
                ?? id;
            if (!string.IsNullOrWhiteSpace(topic))
            {
                var line = de
                    ? $"Leitlinienfrage: {topic}"
                    : $"Guideline question: {topic}";
                if (!questions.Contains(line, StringComparer.Ordinal))
                    questions.Add(line);
            }
        }

        var assessments = Klarbefund.Windows.HealthGraph.Assessments.List(store);

        return new DoctorLetter(
            lang,
            resolvedVariant,
            detail,
            day,
            birthYear,
            sex,
            riskLinks,
            redTopics,
            yellowTopics,
            latestPrinted,
            markerTrends,
            wearables,
            answers,
            questions,
            assessments);
    }

    private static ReferenceRangeRow? SelectRange(
        Dictionary<string, List<ReferenceRangeRow>> rangesByCode,
        string code,
        string unit,
        string? sex,
        string valueDate,
        bool requireSameUnit)
    {
        if (!rangesByCode.TryGetValue(code, out var candidates) || candidates.Count == 0)
            return null;

        var normUnit = NormalizeUnit(unit);
        IEnumerable<string> sexOrder = string.IsNullOrEmpty(sex) ? ["any"] : [sex, "any"];

        foreach (var wantSex in sexOrder)
        {
            var matches = candidates.Where(r => string.Equals(r.Sex, wantSex, StringComparison.OrdinalIgnoreCase)).ToList();
            var unitMatches = requireSameUnit
                ? matches.Where(r => NormalizeUnit(r.Ucum) == normUnit).ToList()
                : matches.Where(r => ConvertUnit(code, 1.0, unit, r.Ucum) is not null).ToList();

            if (unitMatches.Count == 0)
                continue;

            var validOnDate = unitMatches
                .Where(r => (r.ValidFrom is null || string.CompareOrdinal(r.ValidFrom, valueDate) <= 0)
                    && (r.ValidUntil is null || string.CompareOrdinal(valueDate, r.ValidUntil) <= 0))
                .ToList();

            var chosen = (validOnDate.Count > 0 ? validOnDate : unitMatches)
                .OrderByDescending(r => r.SupersededBy is null)
                .ThenByDescending(r => r.ValidFrom ?? string.Empty, StringComparer.Ordinal)
                .FirstOrDefault();

            if (chosen is not null)
                return chosen;
        }

        return null;
    }

    private static DoctorLetterPoint EvaluatePoint(
        string id,
        string code,
        string display,
        double? val,
        string? cmp,
        string unit,
        string date,
        double? labLow,
        double? labHigh,
        string? labText,
        string? sourceLine,
        string? sourceKind,
        string? reportTitle,
        string? performer,
        ReferenceRangeRow? rrSameUnit,
        ReferenceRangeRow? rrAnyUnit,
        bool de)
    {
        if (val is not { } numericVal)
        {
            return new DoctorLetterPoint(
                id, code, display, val, cmp, unit, date,
                labLow, labHigh, labText, sourceLine, sourceKind, reportTitle, performer,
                "none", de ? "Kein Zahlenwert" : "No numeric value", null, null, null, null, null, null);
        }

        if (rrSameUnit is not null)
        {
            var (j, _) = EvaluateAgainstRange(numericVal, cmp, rrSameUnit.Low, rrSameUnit.High, rrSameUnit.OptimalLow, rrSameUnit.OptimalHigh);
            var (status, label) = DescribeJudgment(j, rrSameUnit.Low, rrSameUnit.High, rrSameUnit.Ucum, isGuideline: true, de);
            return new DoctorLetterPoint(
                id, code, display, val, cmp, unit, date,
                labLow, labHigh, labText, sourceLine, sourceKind, reportTitle, performer,
                status, label, rrSameUnit.Source,
                rrSameUnit.Low, rrSameUnit.High, rrSameUnit.OptimalLow, rrSameUnit.OptimalHigh, null);
        }

        if (rrAnyUnit is not null)
        {
            // Different unit than guideline: do not emit cross-unit comparison status as same-unit; convert only when building chart
            var converted = ConvertUnit(code, numericVal, unit, rrAnyUnit.Ucum);
            var note = converted is not null
                ? $"{FormatDouble(numericVal)} {unit} → {FormatDouble(converted.Value)} {rrAnyUnit.Ucum}"
                : null;
            return new DoctorLetterPoint(
                id, code, display, val, cmp, unit, date,
                labLow, labHigh, labText, sourceLine, sourceKind, reportTitle, performer,
                "unit-diff",
                de ? $"Andere Einheit ({unit} vs {rrAnyUnit.Ucum})" : $"Different unit ({unit} vs {rrAnyUnit.Ucum})",
                rrAnyUnit.Source, null, null, null, null, note);
        }

        if (labLow is not null || labHigh is not null)
        {
            var (j, _) = EvaluateAgainstRange(numericVal, cmp, labLow, labHigh);
            var (status, label) = DescribeJudgment(j, labLow, labHigh, unit, isGuideline: false, de);
            return new DoctorLetterPoint(
                id, code, display, val, cmp, unit, date,
                labLow, labHigh, labText, sourceLine, sourceKind, reportTitle, performer,
                status, label, de ? "Laborbereich" : "Printed lab range",
                labLow, labHigh, null, null, null);
        }

        return new DoctorLetterPoint(
            id, code, display, val, cmp, unit, date,
            labLow, labHigh, labText, sourceLine, sourceKind, reportTitle, performer,
            "none", de ? "Kein Bereich" : "No range", null, null, null, null, null, null);
    }

    private static List<DoctorLetterPoint> ConvertHistory(
        List<DoctorLetterPoint> raw,
        string targetUnit,
        string? sex,
        Dictionary<string, List<ReferenceRangeRow>> rangesByCode,
        bool de)
    {
        var outList = new List<DoctorLetterPoint>(raw.Count);
        foreach (var pt in raw)
        {
            if (pt.Value is null) continue;
            var converted = ConvertUnit(pt.Code, pt.Value.Value, pt.Unit, targetUnit);
            if (converted is null) continue;
            var same = NormalizeUnit(pt.Unit) == NormalizeUnit(targetUnit);
            var note = same ? null : $"{FormatDouble(pt.Value.Value)} {pt.Unit}";
            outList.Add(pt with
            {
                Value = converted.Value,
                Unit = targetUnit,
                ConvertedNote = note,
            });
        }
        return outList;
    }

    private static (string Status, string Label) DescribeJudgment(
        RangeJudgment j,
        double? low,
        double? high,
        string unit,
        bool isGuideline,
        bool de)
    {
        var kindLabel = isGuideline
            ? (de ? "Leitlinienbereich" : "Guideline range")
            : (de ? "Laborbereich" : "Lab range");
        var span = $"{FormatSpan(low, high)} {unit}".Trim();
        return j switch
        {
            RangeJudgment.Within => ("green", de ? $"Im {kindLabel} ({span})" : $"Within {kindLabel.ToLowerInvariant()} ({span})"),
            RangeJudgment.OutsideOptimal => ("yellow", de ? $"Im {kindLabel}, nicht optimal ({span})" : $"Within {kindLabel.ToLowerInvariant()}, not optimal"),
            RangeJudgment.BelowLow => ("red", de ? $"Unter {kindLabel} ({span})" : $"Below {kindLabel.ToLowerInvariant()} ({span})"),
            RangeJudgment.AboveHigh => ("red", de ? $"Über {kindLabel} ({span})" : $"Above {kindLabel.ToLowerInvariant()} ({span})"),
            RangeJudgment.Unsettled => ("unsettled", de ? $"Nur Grenzwert, nicht beurteilbar ({span})" : $"Limit only, cannot be judged ({span})"),
            _ => ("none", de ? "Kein Bereich" : "No range"),
        };
    }

    private static string BuildRangeExplanation(DoctorLetterPoint newest, ReferenceRangeRow rr, RangeJudgment j, bool de)
    {
        var basis = rr.Basis == "optimal" || (rr.OptimalLow is not null || rr.OptimalHigh is not null)
            ? (de ? "Leitlinie / Zielwert" : "Guideline / optimal")
            : (de ? "Leitlinienbereich" : "Guideline range");
        var gSpan = $"{FormatSpan(rr.Low, rr.High)} {rr.Ucum}".Trim();
        var oSpan = (rr.OptimalLow is not null || rr.OptimalHigh is not null)
            ? $"{FormatSpan(rr.OptimalLow, rr.OptimalHigh)} {rr.Ucum}".Trim()
            : null;
        var verb = j switch
        {
            RangeJudgment.AboveHigh => de ? "über" : "above",
            RangeJudgment.BelowLow => de ? "unter" : "below",
            RangeJudgment.OutsideOptimal => de ? "im Zielbereich abweichend von optimal" : "within guideline, outside optimal",
            _ => de ? "auffällig gegenüber" : "outside",
        };

        var parts = new List<string> { $"{verb} {basis}: {gSpan}" };
        if (oSpan is not null)
            parts.Add(de ? $"optimal {oSpan}" : $"optimal {oSpan}");
        if (!string.IsNullOrEmpty(rr.Source))
            parts.Add(rr.Source);
        if (NormalizeUnit(newest.Unit) != NormalizeUnit(rr.Ucum))
            parts.Add($"{(de ? "gemessen" : "measured")} {FormatValue(newest)}");
        return string.Join(" · ", parts);
    }

    private static string QuestionForTopic(DoctorLetterPoint pt, RangeJudgment j, bool de)
    {
        var dir = j == RangeJudgment.BelowLow
            ? (de ? "niedrigen" : "low")
            : (de ? "erhöhten" : "elevated");
        return de
            ? $"Wie ordnen Sie den {dir} {pt.Display}-Wert ({FormatValue(pt)}, {GermanTexts.Date(pt.Date)}) ein, und ist eine Kontrolle oder Anpassung sinnvoll?"
            : $"How do you interpret the {dir} {pt.Display} value ({FormatValue(pt)}, {pt.Date}), and is a repeat test or change warranted?";
    }

    private static List<DoctorLetterWearableSummary> BuildWearablesSummary(
        List<Dictionary<string, object?>> rows,
        DoctorLetterVariant variant,
        bool de)
    {
        if (rows.Count == 0) return [];
        var fitnessOrCardio = new HashSet<string>(StringComparer.Ordinal) { "40443-4", "80404-7", "59408-5", "55411-3", "41950-7", "94122-9", "93832-4", "29463-7" };
        var byCode = rows
            .GroupBy(r => r.GetString("code") ?? string.Empty, StringComparer.Ordinal)
            .Where(g => !string.IsNullOrEmpty(g.Key))
            .Where(g => !variant.IsSpecialist || variant.RiskId is "cardiovascular" or "fitness" or "diabetes" || fitnessOrCardio.Contains(g.Key));

        var list = new List<DoctorLetterWearableSummary>();
        foreach (var g in byCode)
        {
            var points = g
                .Select(r => (
                    Date: NormalizeDate(r.GetString("date") ?? string.Empty),
                    Val: JsonHelpers.TryGetNumber(r.GetValueOrDefault("value")),
                    Unit: r.GetString("unit") ?? string.Empty,
                    Display: r.GetNonEmptyText("display") ?? g.Key))
                .Where(p => p.Val is not null && p.Date.Length >= 10)
                .OrderBy(p => p.Date, StringComparer.Ordinal)
                .ToList();
            if (points.Count == 0) continue;

            var maxDate = points[^1].Date;
            var recent = new List<double>();
            var prior = new List<double>();
            foreach (var p in points)
            {
                var diff = AnamnesisEngine.DaysBetween(p.Date, maxDate);
                if (diff <= 84) recent.Add(p.Val!.Value);
                else if (diff <= 448) prior.Add(p.Val!.Value);
            }

            if (recent.Count == 0)
                recent.Add(points[^1].Val!.Value);

            list.Add(new DoctorLetterWearableSummary(
                g.Key,
                LocalizeWearableName(g.Key, points[^1].Display, de),
                points[^1].Unit,
                recent.Count,
                recent.Average(),
                prior.Count,
                prior.Count > 0 ? prior.Average() : null,
                points[^1].Val!.Value,
                points[^1].Date));
        }

        return list.OrderBy(w => w.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static DoctorLetterAnswerItem FormatAnswerRow(IReadOnlyDictionary<string, object?> row, bool de)
    {
        var linkId = row.GetString("linkId") ?? string.Empty;
        var protocol = row.GetNonEmptyText("protocol");
        var context = row.GetNonEmptyText("context");
        var codes = row.GetStringList("codes");
        var engLabels = row.GetStringList("labels");

        var q = (de ? GermanTexts.Question(linkId, protocol, context) : null)
            ?? row.GetNonEmptyText("question")
            ?? linkId;

        var labels = (de ? GermanTexts.Labels(linkId, protocol, codes, engLabels) : null) ?? engLabels;
        var extra = row.GetNonEmptyText("text");
        var joined = string.Join(", ", labels);
        var answerText = !string.IsNullOrEmpty(extra) && !string.IsNullOrEmpty(joined)
            ? $"{joined} — \"{extra}\""
            : (!string.IsNullOrEmpty(extra) ? $"\"{extra}\"" : joined);

        var authored = NormalizeDate(row.GetString("authored") ?? string.Empty);
        var riskFactor = row.GetBool("riskFactor") == true;
        var protoDisplay = protocol is null
            ? null
            : ((de ? GermanTexts.ProtocolName(protocol) : null) ?? protocol);

        return new DoctorLetterAnswerItem(linkId, q, answerText, protoDisplay, authored, riskFactor);
    }

    internal static string NormalizeDate(string raw) => raw.Length >= 10 ? raw[..10] : raw;

    internal static string FormatDouble(double d) =>
        Math.Abs(d - Math.Round(d)) < 1e-6 && Math.Abs(d) < 1e9
            ? Math.Round(d).ToString("0", CultureInfo.InvariantCulture)
            : d.ToString("0.##", CultureInfo.InvariantCulture);

    internal static string FormatValue(DoctorLetterPoint pt) =>
        pt.Value is { } v
            ? $"{pt.Comparator ?? string.Empty}{FormatDouble(v)} {pt.Unit}".Trim()
            : "-";

    internal static string FormatSpan(double? low, double? high)
    {
        if (low is not null && high is not null) return $"{FormatDouble(low.Value)}–{FormatDouble(high.Value)}";
        if (high is not null) return $"< {FormatDouble(high.Value)}";
        if (low is not null) return $"≥ {FormatDouble(low.Value)}";
        return "–";
    }

    private static string LocalizeRiskName(string id, string english, bool de)
    {
        if (!de) return english;
        return id switch
        {
            "cardiovascular" => "Herz-Kreislauf-Erkrankung",
            "diabetes" => "Typ-2-Diabetes",
            "kidney" => "Chronische Nierenkrankheit",
            "liver" => "Leberfibrose",
            "fitness" => "Kardiorespiratorische Fitness",
            "bone" => "Osteoporose / Knochengesundheit",
            _ => english,
        };
    }

    private static string LocalizeWearableName(string code, string english, bool de)
    {
        if (!de) return english;
        return code switch
        {
            "40443-4" => "Ruhepuls (Apple Watch)",
            "80404-7" => "Herzratenvariabilität HRV (SDNN)",
            "41950-7" => "Schritte pro Tag",
            "55411-3" => "Trainingsminuten pro Tag",
            "59408-5" => "Blutsauerstoff (SpO₂)",
            "94122-9" => "VO₂max (Kardiofitness)",
            "93832-4" => "Schlaf gesamt",
            "29463-7" => "Körpergewicht",
            _ => english,
        };
    }
}

internal static class DoctorLetterRenderer
{
    /// <summary>The newest values printed only as a limit that their range does not settle; null without any.</summary>
    private static string? UnjudgedLine(DoctorLetter letter, bool de)
    {
        var open = letter.MarkerTrends
            .Select(t => t.Points[^1])
            .Where(p => p.RangeStatus == "unsettled"
                && AnamnesisEngine.DaysBetween(p.Date, letter.Today) <= DoctorLetterEngine.BriefMaxAgeDays)
            .Select(p => $"{p.Display} {DoctorLetterEngine.FormatValue(p)} ({FormatDate(p.Date, de)})")
            .ToList();
        if (open.Count == 0)
            return null;
        return (de
            ? "Nur als Grenzwert (< oder >) angegeben, mit dem Bereich nicht beurteilbar: "
            : "Printed only as a limit (< or >) that its range does not settle, cannot be judged: ")
            + string.Join(", ", open) + ".";
    }

    public static string RenderMarkdown(DoctorLetter letter)
    {
        var de = letter.Language == "de";
        var sb = new StringBuilder();
        var title = letter.Variant.IsSpecialist
            ? (de ? $"Arztbrief – Fachrichtung: {letter.Variant.RiskName}" : $"Doctor's letter — Specialist: {letter.Variant.RiskName}")
            : (de ? "Arztbrief – Allgemeinmedizin (Übersicht)" : "Doctor's letter — General practice (overview)");

        sb.AppendLine($"# {title}");
        var dateLabel = de ? GermanTexts.Date(letter.Today) : letter.Today;
        var modeLabel = letter.Detail == DoctorLetterDetail.Brief
            ? (de ? "Kurzfassung" : "Brief")
            : (de ? "Vollständig" : "Full");
        var sexStr = letter.Sex is null ? string.Empty : $" · {letter.Sex}";
        var birthStr = letter.BirthYear is null ? string.Empty : (de ? $" · Jahrgang {letter.BirthYear}" : $" · Born {letter.BirthYear}");
        sb.AppendLine($"*{modeLabel} · {dateLabel}{birthStr}{sexStr}*");
        sb.AppendLine();

        if (letter.Variant.IsSpecialist && letter.RiskLinks.Count > 0)
        {
            sb.AppendLine(de ? "## Verbundene Risiken" : "## Connected risks");
            foreach (var link in letter.RiskLinks)
                sb.AppendLine($"- **{link.FromName} → {link.ToName}**: {link.Summary}");
            sb.AppendLine();
        }

        if (letter.RedTopics.Count > 0 || letter.YellowTopics.Count > 0)
        {
            sb.AppendLine(de ? "## Auffällige Punkte (letzte 18 Monate)" : "## Priority topics (last 18 months)");
            foreach (var red in letter.RedTopics)
                sb.AppendLine($"- **[ROT / RED] {red.Title}**: {red.LatestDisplay} ({FormatDate(red.Date, de)}) — {red.Explanation}");
            foreach (var yellow in letter.YellowTopics)
                sb.AppendLine($"- **[GELB / YELLOW] {yellow.Title}**: {yellow.LatestDisplay} ({FormatDate(yellow.Date, de)}) — {yellow.Explanation}");
            sb.AppendLine();
        }
        else if (letter.Detail == DoctorLetterDetail.Brief)
        {
            sb.AppendLine(de
                ? "Keine neueren Werte außerhalb der Leitlinien- oder Laborbereiche."
                : "No recent values outside guideline or lab reference ranges.");
            sb.AppendLine();
        }

        if (UnjudgedLine(letter, de) is { } unjudged)
        {
            sb.AppendLine(unjudged);
            sb.AppendLine();
        }

        if (letter.Detail == DoctorLetterDetail.Brief)
        {
            var riskAnswers = letter.Answers.Where(a => a.RiskFactor).ToList();
            if (riskAnswers.Count > 0)
            {
                sb.AppendLine(de ? "## Risikofaktoren aus der Anamnese" : "## Risk factors from anamnesis");
                foreach (var a in riskAnswers)
                {
                    var src = a.Protocol is null ? string.Empty : $" ({a.Protocol})";
                    sb.AppendLine($"- **{a.Question}** → {a.AnswerText}{src} [{FormatDate(a.Authored, de)}]");
                }
                sb.AppendLine();
            }

            if (letter.DoctorQuestions.Count > 0)
            {
                sb.AppendLine(de ? "## Fragen für das Gespräch" : "## Questions for the visit");
                foreach (var q in letter.DoctorQuestions)
                    sb.AppendLine($"- {q}");
                sb.AppendLine();
            }
        }
        else
        {
            if (letter.Assessments.Count > 0)
            {
                var latest = letter.Assessments[0];
                sb.AppendLine(de ? "## Gespeicherte Einschätzung" : "## Stored reading assessment");
                sb.AppendLine($"**{latest.GetValueOrDefault("title")}** ({FormatDate(latest.GetValueOrDefault("authored")?.ToString() ?? string.Empty, de)})");
                if (latest.GetNonEmptyText("summary") is { } sum)
                    sb.AppendLine(sum);
                sb.AppendLine();
            }

            if (letter.LatestPrintedValues.Count > 0)
            {
                sb.AppendLine(de ? "## Neueste Laborwerte (wie gedruckt)" : "## Latest lab tests (as printed)");
                sb.AppendLine(de
                    ? "| Marker | Wert | Gedruckter Bereich | Datum | Labor / Befund | Gedruckte Zeile |"
                    : "| Marker | Value | Lab range | Date | Lab / report | Printed line |");
                sb.AppendLine("|---|---|---|---|---|---|");
                foreach (var p in letter.LatestPrintedValues)
                {
                    var labRange = !string.IsNullOrEmpty(p.LabText)
                        ? p.LabText
                        : DoctorLetterEngine.FormatSpan(p.LabLow, p.LabHigh);
                    var report = string.Join(" · ", new[] { p.Performer, p.ReportTitle }.Where(s => !string.IsNullOrEmpty(s)));
                    sb.AppendLine($"| {p.Display} ({p.Code}) | {DoctorLetterEngine.FormatValue(p)} | {labRange} | {FormatDate(p.Date, de)} | {report} | {p.SourceLine ?? "-"} |");
                }
                sb.AppendLine();
            }

            if (letter.MarkerTrends.Count > 0)
            {
                sb.AppendLine(de ? "## Verläufe nach Marker (gleiche Einheit auf Bewertungsdatum)" : "## Marker trends (same-unit guideline check on value date)");
                foreach (var trend in letter.MarkerTrends)
                {
                    sb.AppendLine($"### {trend.Title} ({trend.Code})");
                    foreach (var p in trend.Points)
                    {
                        var src = string.IsNullOrEmpty(p.RangeSource) ? string.Empty : $" · {p.RangeSource}";
                        sb.AppendLine($"- {FormatDate(p.Date, de)}: **{DoctorLetterEngine.FormatValue(p)}** — {p.RangeLabel}{src}");
                    }
                    sb.AppendLine();
                }
            }

            if (letter.Wearables.Count > 0)
            {
                sb.AppendLine(de ? "## Wearable-Werte (Apple Watch, letzte 12 Wochen vs. Vorjahr)" : "## Wearable vitals & activity (recent 12 weeks vs. prior year)");
                foreach (var w in letter.Wearables)
                {
                    var priorStr = w.PriorMean is { } pm
                        ? (de ? $" (Vorjahr {w.PriorWeeks} Wo.: {DoctorLetterEngine.FormatDouble(pm)} {w.Unit})"
                              : $" (prior year {w.PriorWeeks}w: {DoctorLetterEngine.FormatDouble(pm)} {w.Unit})")
                        : string.Empty;
                    sb.AppendLine($"- **{w.Name}**: {DoctorLetterEngine.FormatDouble(w.RecentMean)} {w.Unit} ({w.RecentWeeks}w){priorStr}");
                }
                sb.AppendLine();
            }

            if (letter.Answers.Count > 0)
            {
                sb.AppendLine(de ? "## Anamnese (neueste Antworten)" : "## Anamnesis (latest answers)");
                foreach (var a in letter.Answers)
                {
                    var src = a.Protocol is null ? string.Empty : $" [{a.Protocol}]";
                    sb.AppendLine($"- **{a.Question}**: {a.AnswerText}{src} ({FormatDate(a.Authored, de)})");
                }
                sb.AppendLine();
            }

            if (letter.DoctorQuestions.Count > 0)
            {
                sb.AppendLine(de ? "## Fragen für das Gespräch" : "## Questions for the doctor");
                foreach (var q in letter.DoctorQuestions)
                    sb.AppendLine($"- {q}");
                sb.AppendLine();
            }
        }

        sb.AppendLine("---");
        sb.AppendLine(de
            ? "*Hinweis: Kein Medizinprodukt und keine Diagnose. Jeder Messwert lässt sich auf dem Originalbefund nachprüfen.*"
            : "*Note: Not a medical device and not a diagnosis. Every value can be verified against the original paper report.*");
        return sb.ToString();
    }

    public static string RenderHtml(DoctorLetter letter)
    {
        var de = letter.Language == "de";
        var sb = new StringBuilder();
        var title = letter.Variant.IsSpecialist
            ? (de ? $"Arztbrief · {letter.Variant.RiskName}" : $"Doctor's letter · {letter.Variant.RiskName}")
            : (de ? "Arztbrief · Allgemeinmedizin" : "Doctor's letter · General practice");

        sb.AppendLine("<!DOCTYPE html>");
        sb.AppendLine($"<html lang=\"{letter.Language}\">");
        sb.AppendLine("<head>");
        sb.AppendLine("<meta charset=\"utf-8\">");
        sb.AppendLine("<meta http-equiv=\"Content-Security-Policy\" content=\"default-src 'none'; style-src 'unsafe-inline'; img-src data:; base-uri 'none'; form-action 'none'\">");
        sb.AppendLine($"<title>{H(title)}</title>");
        sb.AppendLine("<style>");
        sb.AppendLine("""
        @page { size: A4; margin: 15mm 16mm; }
        * { box-sizing: border-box; }
        html, body {
          margin: 0; padding: 0;
          font-family: "Segoe UI", system-ui, -apple-system, sans-serif;
          font-size: 10.5pt; line-height: 1.45;
          color: #16181d; background: #ffffff;
          -webkit-print-color-adjust: exact; print-color-adjust: exact;
        }
        .sheet { max-width: 180mm; margin: 0 auto; padding: 14px 18px 20px; }
        header { border-bottom: 1.5px solid #d5dbe6; padding-bottom: 10px; margin-bottom: 14px; }
        h1 { font-size: 16pt; margin: 0 0 4px 0; color: #0f172a; letter-spacing: -0.01em; }
        .meta { font-size: 9pt; color: #475569; }
        h2 { font-size: 11.5pt; margin: 14px 0 6px 0; color: #0f172a; border-bottom: 1px solid #e2e8f0; padding-bottom: 3px; }
        h3 { font-size: 10pt; margin: 10px 0 4px 0; color: #1e293b; }
        .topic-grid { display: grid; grid-template-columns: repeat(2, minmax(0, 1fr)); gap: 10px; }
        .card { border: 1px solid #e2e8f0; border-radius: 8px; padding: 9px 11px; break-inside: avoid; page-break-inside: avoid; background: #fafbfc; }
        .card.red { border-left: 4px solid #dc2626; background: #fef2f2; }
        .card.yellow { border-left: 4px solid #d97706; background: #fffbeb; }
        .badge { display: inline-block; font-size: 7.5pt; font-weight: 700; text-transform: uppercase; letter-spacing: 0.04em; padding: 1px 6px; border-radius: 999px; margin-right: 6px; }
        .badge.red { background: #dc2626; color: #ffffff; }
        .badge.yellow { background: #d97706; color: #ffffff; }
        .badge.green { background: #15803d; color: #ffffff; }
        .val { font-size: 11.5pt; font-weight: 700; color: #0f172a; }
        .sub { font-size: 8.5pt; color: #475569; margin-top: 2px; }
        table { width: 100%; border-collapse: collapse; margin-top: 6px; font-size: 8.8pt; }
        th, td { border-bottom: 1px solid #e2e8f0; padding: 5px 6px; text-align: left; vertical-align: top; }
        th { background: #f1f5f9; font-weight: 600; color: #334155; }
        ul { margin: 5px 0 8px 18px; padding: 0; }
        li { margin-bottom: 3px; }
        .chart { margin-top: 6px; width: 100%; height: auto; display: block; }
        footer { margin-top: 16px; padding-top: 8px; border-top: 1px solid #cbd5e1; font-size: 8pt; color: #64748b; }
        """);
        sb.AppendLine("</style></head><body><main class=\"sheet\">");

        var dateLabel = FormatDate(letter.Today, de);
        var modeLabel = letter.Detail == DoctorLetterDetail.Brief
            ? (de ? "Kurzfassung (1 Seite)" : "Brief summary")
            : (de ? "Vollständige Übersicht" : "Full report");
        var metaParts = new List<string> { modeLabel, dateLabel };
        if (letter.BirthYear is { } by) metaParts.Add(de ? $"Jahrgang {by}" : $"Born {by}");
        if (!string.IsNullOrEmpty(letter.Sex)) metaParts.Add(letter.Sex);

        sb.AppendLine($"<header><h1>{H(title)}</h1><div class=\"meta\">{H(string.Join(" · ", metaParts))}</div></header>");

        if (letter.Variant.IsSpecialist && letter.RiskLinks.Count > 0)
        {
            sb.AppendLine($"<h2>{H(de ? "Verbundene Gesundheitsrisiken" : "Connected health risks")}</h2><ul>");
            foreach (var link in letter.RiskLinks)
                sb.AppendLine($"<li><strong>{H(link.FromName)} → {H(link.ToName)}</strong>: {H(link.Summary)}</li>");
            sb.AppendLine("</ul>");
        }

        if (letter.RedTopics.Count > 0 || letter.YellowTopics.Count > 0)
        {
            sb.AppendLine($"<h2>{H(de ? "Wichtigste Befunde" : "Key findings")}</h2><div class=\"topic-grid\">");
            foreach (var red in letter.RedTopics)
                AppendTopicCard(sb, red, de);
            foreach (var yellow in letter.YellowTopics)
                AppendTopicCard(sb, yellow, de);
            sb.AppendLine("</div>");
        }

        if (UnjudgedLine(letter, de) is { } unjudged)
            sb.AppendLine($"<p class=\"meta\">{H(unjudged)}</p>");

        if (letter.Detail == DoctorLetterDetail.Brief)
        {
            var riskAnswers = letter.Answers.Where(a => a.RiskFactor).ToList();
            if (riskAnswers.Count > 0)
            {
                sb.AppendLine($"<h2>{H(de ? "Risikofaktoren aus der Anamnese" : "Anamnesis risk factors")}</h2><ul>");
                foreach (var a in riskAnswers)
                {
                    var src = a.Protocol is null ? string.Empty : $" <span class=\"meta\">({H(a.Protocol)})</span>";
                    sb.AppendLine($"<li><strong>{H(a.Question)}</strong> — {H(a.AnswerText)}{src} <span class=\"meta\">[{H(FormatDate(a.Authored, de))}]</span></li>");
                }
                sb.AppendLine("</ul>");
            }
        }
        else
        {
            if (letter.Assessments.Count > 0)
            {
                var latest = letter.Assessments[0];
                sb.AppendLine($"<h2>{H(de ? "Gespeicherte Einschätzung" : "Stored assessment")}</h2>");
                sb.AppendLine($"<p><strong>{H(latest.GetValueOrDefault("title")?.ToString())}</strong> <span class=\"meta\">({H(FormatDate(latest.GetValueOrDefault("authored")?.ToString() ?? string.Empty, de))})</span></p>");
                if (latest.GetNonEmptyText("summary") is { } sum)
                    sb.AppendLine($"<p>{H(sum)}</p>");
            }

            if (letter.LatestPrintedValues.Count > 0)
            {
                sb.AppendLine($"<h2>{H(de ? "Neueste Laborwerte (wie gedruckt)" : "Latest lab tests (as printed)")}</h2>");
                sb.AppendLine("<table><thead><tr>");
                sb.AppendLine($"<th>{H(de ? "Marker" : "Marker")}</th><th>{H(de ? "Wert" : "Value")}</th><th>{H(de ? "Laborbereich" : "Lab range")}</th><th>{H(de ? "Datum" : "Date")}</th><th>{H(de ? "Befund / Quelle" : "Report / line")}</th>");
                sb.AppendLine("</tr></thead><tbody>");
                foreach (var p in letter.LatestPrintedValues)
                {
                    var labRange = !string.IsNullOrEmpty(p.LabText)
                        ? p.LabText
                        : DoctorLetterEngine.FormatSpan(p.LabLow, p.LabHigh);
                    var srcText = string.Join(" · ", new[] { p.Performer, p.ReportTitle, p.SourceLine }.Where(s => !string.IsNullOrEmpty(s)));
                    sb.AppendLine($"<tr><td><strong>{H(p.Display)}</strong><br><span class=\"meta\">LOINC {H(p.Code)}</span></td><td class=\"val\">{H(DoctorLetterEngine.FormatValue(p))}</td><td>{H(labRange)}</td><td>{H(FormatDate(p.Date, de))}</td><td>{H(srcText)}</td></tr>");
                }
                sb.AppendLine("</tbody></table>");
            }

            if (letter.MarkerTrends.Count > 0)
            {
                sb.AppendLine($"<h2>{H(de ? "Verläufe nach Marker" : "Trends by marker")}</h2>");
                foreach (var trend in letter.MarkerTrends)
                {
                    sb.AppendLine($"<h3>{H(trend.Title)} <span class=\"meta\">({H(trend.Code)})</span></h3>");
                    sb.AppendLine("<table><tbody>");
                    foreach (var p in trend.Points)
                    {
                        var src = string.IsNullOrEmpty(p.RangeSource) ? string.Empty : $" · {p.RangeSource}";
                        var badgeCls = p.RangeStatus switch { "red" => "red", "yellow" => "yellow", "green" => "green", _ => string.Empty };
                        var statusCell = string.IsNullOrEmpty(badgeCls)
                            ? H(p.RangeLabel + src)
                            : $"<span class=\"badge {badgeCls}\">{H(p.RangeStatus)}</span>{H(p.RangeLabel + src)}";
                        sb.AppendLine($"<tr><td style=\"width:20%\">{H(FormatDate(p.Date, de))}</td><td style=\"width:22%\"><strong>{H(DoctorLetterEngine.FormatValue(p))}</strong></td><td>{statusCell}</td></tr>");
                    }
                    sb.AppendLine("</tbody></table>");
                }
            }

            if (letter.Wearables.Count > 0)
            {
                sb.AppendLine($"<h2>{H(de ? "Apple Watch (letzte 12 Wochen vs. Vorjahr)" : "Wearables (recent 12 weeks vs. prior year)")}</h2>");
                sb.AppendLine("<table><thead><tr>");
                sb.AppendLine($"<th>{H(de ? "Messgröße" : "Metric")}</th><th>{H(de ? "12-Wochen-Mittel" : "12-week mean")}</th><th>{H(de ? "Vorjahr" : "Prior year")}</th><th>{H(de ? "Letzte Woche" : "Latest week")}</th>");
                sb.AppendLine("</tr></thead><tbody>");
                foreach (var w in letter.Wearables)
                {
                    var prior = w.PriorMean is { } pm ? $"{DoctorLetterEngine.FormatDouble(pm)} {w.Unit} ({w.PriorWeeks}w)" : "–";
                    sb.AppendLine($"<tr><td>{H(w.Name)}</td><td><strong>{H(DoctorLetterEngine.FormatDouble(w.RecentMean))} {H(w.Unit)}</strong> ({w.RecentWeeks}w)</td><td>{H(prior)}</td><td>{H(DoctorLetterEngine.FormatDouble(w.LatestValue))} {H(w.Unit)} ({H(FormatDate(w.LatestDate, de))})</td></tr>");
                }
                sb.AppendLine("</tbody></table>");
            }

            if (letter.Answers.Count > 0)
            {
                sb.AppendLine($"<h2>{H(de ? "Anamnese" : "Anamnesis")}</h2><ul>");
                foreach (var a in letter.Answers)
                    sb.AppendLine($"<li><strong>{H(a.Question)}</strong>: {H(a.AnswerText)} <span class=\"meta\">[{H(FormatDate(a.Authored, de))}]</span></li>");
                sb.AppendLine("</ul>");
            }
        }

        if (letter.DoctorQuestions.Count > 0)
        {
            sb.AppendLine($"<h2>{H(de ? "Fragen für das Gespräch" : "Questions for the doctor")}</h2><ul>");
            foreach (var q in letter.DoctorQuestions)
                sb.AppendLine($"<li>{H(q)}</li>");
            sb.AppendLine("</ul>");
        }

        sb.AppendLine("<footer>");
        sb.AppendLine(H(de
            ? "Klarbefund · Lokal auf diesem PC erstellt · Kein Medizinprodukt, keine Diagnose. Jeder Wert kann auf dem Originalbefund nachgelesen werden."
            : "Klarbefund · Built locally on this PC · Not a medical device, not a diagnosis. Every value can be checked on the original paper report."));
        sb.AppendLine("</footer></main></body></html>");
        return sb.ToString();
    }

    private static void AppendTopicCard(StringBuilder sb, DoctorLetterTopic topic, bool de)
    {
        var cls = topic.Severity == "red" ? "red" : "yellow";
        var badgeLabel = topic.Severity == "red"
            ? (de ? "Zielwert" : "Guideline")
            : (de ? "Hinweis" : "Watch");
        sb.AppendLine($"<div class=\"card {cls}\">");
        sb.AppendLine($"<div><span class=\"badge {cls}\">{H(badgeLabel)}</span><strong>{H(topic.Title)}</strong></div>");
        sb.AppendLine($"<div class=\"val\">{H(topic.LatestDisplay)} <span class=\"meta\">({H(FormatDate(topic.Date, de))})</span></div>");
        sb.AppendLine($"<div class=\"sub\">{H(topic.Explanation)}</div>");
        if (topic.Severity == "red" && topic.History.Count >= 2)
            sb.AppendLine(RenderSparklineSvg(topic));
        sb.AppendLine("</div>");
    }

    private static string RenderSparklineSvg(DoctorLetterTopic topic)
    {
        var pts = topic.History.Where(p => p.Value is not null).ToList();
        if (pts.Count < 2) return string.Empty;

        const double w = 260;
        const double h = 58;
        const double padX = 8;
        const double padY = 8;

        var vals = pts.Select(p => p.Value!.Value).ToList();
        if (topic.TargetLow is { } tl) vals.Add(tl);
        if (topic.TargetHigh is { } th) vals.Add(th);
        if (topic.OptimalLow is { } ol) vals.Add(ol);
        if (topic.OptimalHigh is { } oh) vals.Add(oh);

        var min = vals.Min();
        var max = vals.Max();
        if (Math.Abs(max - min) < 1e-6)
        {
            min -= 1;
            max += 1;
        }

        double Y(double v) => padY + (h - 2 * padY) * (1.0 - (v - min) / (max - min));
        double X(int i) => padX + (w - 2 * padX) * i / (double)(pts.Count - 1);

        var svg = new StringBuilder();
        svg.Append($"<svg class=\"chart\" viewBox=\"0 0 {w} {h}\" xmlns=\"http://www.w3.org/2000/svg\">");
        if (topic.OptimalLow is not null || topic.OptimalHigh is not null)
        {
            var top = Y(topic.OptimalHigh ?? max);
            var bot = Y(topic.OptimalLow ?? min);
            svg.Append(FormattableString.Invariant(
                $"<rect x=\"{padX:0.#}\" y=\"{top:0.#}\" width=\"{w - 2 * padX:0.#}\" height=\"{Math.Max(2, bot - top):0.#}\" fill=\"#dcfce7\" opacity=\"0.8\" />"));
        }
        if (topic.TargetHigh is { } tgtHi)
        {
            var ty = Y(tgtHi);
            svg.Append(FormattableString.Invariant(
                $"<line x1=\"{padX:0.#}\" y1=\"{ty:0.#}\" x2=\"{w - padX:0.#}\" y2=\"{ty:0.#}\" stroke=\"#dc2626\" stroke-width=\"1\" stroke-dasharray=\"3,2\" />"));
        }
        var path = string.Join(" ", pts.Select((p, i) => FormattableString.Invariant($"{X(i):0.#},{Y(p.Value!.Value):0.#}")));
        svg.Append($"<polyline fill=\"none\" stroke=\"#1e293b\" stroke-width=\"1.6\" points=\"{path}\" />");
        for (var i = 0; i < pts.Count; i++)
        {
            var fill = i == pts.Count - 1 ? "#dc2626" : "#334155";
            var r = i == pts.Count - 1 ? 3.2 : 2.2;
            svg.Append(FormattableString.Invariant(
                $"<circle cx=\"{X(i):0.#}\" cy=\"{Y(pts[i].Value!.Value):0.#}\" r=\"{r:0.#}\" fill=\"{fill}\" />"));
        }
        svg.Append("</svg>");
        return svg.ToString();
    }

    private static string FormatDate(string iso, bool de) =>
        de ? GermanTexts.Date(iso) : DoctorLetterEngine.NormalizeDate(iso);

    private static string H(string? text) => WebUtility.HtmlEncode(text ?? string.Empty);
}
