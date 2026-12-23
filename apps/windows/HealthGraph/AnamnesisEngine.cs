#nullable enable

using System.Globalization;

namespace Klarbefund.Windows.HealthGraph;

public sealed record AnamnesisChecked(
    IReadOnlyList<Dictionary<string, object?>> Rows,
    IReadOnlyList<Dictionary<string, object?>> BasedOnRows,
    int RiskFactors)
{
    public int Count => Rows.Count;
}

/// <summary>
/// Data-driven anamnesis plan and answer validation/storage matching <c>health_graph/anamnesis.py</c>
/// and <c>swift/Sources/HealthGraph/Anamnesis.swift</c>.
/// </summary>
public static class AnamnesisEngine
{
    private static readonly Lazy<Dictionary<string, object?>> Parsed =
        new(() => JsonHelpers.ParseObject(AnamnesisData.Json));

    public static Dictionary<string, object?> Data => Parsed.Value;
    public static List<Dictionary<string, object?>> Groups => Data.GetObjects("groups");
    public static List<Dictionary<string, object?>> Items => Data.GetObjects("items");
    public static List<Dictionary<string, object?>> Rules => Data.GetObjects("rules");
    public static Dictionary<string, object?> Questionnaire => Data.GetObject("questionnaire") ?? [];
    public static Dictionary<string, object?> Limits => Data.GetObject("limits") ?? [];

    public static Dictionary<string, object?>? Item(string linkId) =>
        Items.FirstOrDefault(i => i.GetString("linkId") == linkId);

    public static Dictionary<string, object?>? Rule(string id) =>
        Rules.FirstOrDefault(r => r.GetString("id") == id);

    public static int DaysBetween(string a, string b)
    {
        var sa = a.Length >= 10 ? a[..10] : a;
        var sb = b.Length >= 10 ? b[..10] : b;
        if (!DateTime.TryParseExact(sa, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var da))
            return 0;
        if (!DateTime.TryParseExact(sb, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var db))
            return 0;
        return (int)Math.Round((db - da).TotalDays);
    }

    public static string IsoDay(DateTimeOffset date) =>
        date.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>
    /// "high", "low", "at_limit", "at_limit_low", "ok", or "open": a "&lt;5" or "&gt;90" that does not settle it
    /// (the rule is <see cref="DoctorLetterEngine.EvaluateAgainstRange"/>).
    /// </summary>
    public static string Flag(double value, double? low, double? high, string? comparator = null)
    {
        switch (DoctorLetterEngine.EvaluateAgainstRange(value, comparator, low, high).Judgment)
        {
            case RangeJudgment.AboveHigh: return "high";
            case RangeJudgment.BelowLow: return "low";
            case RangeJudgment.Unsettled: return "open";
        }
        // How near a limit's true value is, nobody knows.
        if (DoctorLetterEngine.IsLimit(comparator)) return "ok";
        var near = JsonHelpers.TryGetNumber(Limits.GetValueOrDefault("near")) ?? 0.05;
        if (high is { } hiLimit && hiLimit > 0 && value >= hiLimit * (1.0 - near)) return "at_limit";
        if (low is { } loLimit && loLimit > 0 && value <= loLimit * (1.0 + near)) return "at_limit_low";
        return "ok";
    }

    public static Dictionary<string, object?> Judge(IReadOnlyDictionary<string, object?> row, string today)
    {
        var value = JsonHelpers.TryGetNumber(row.GetValueOrDefault("value")) ?? 0.0;
        var comparator = row.GetString("comparator");
        var gLow = JsonHelpers.TryGetNumber(row.GetValueOrDefault("low"));
        var gHigh = JsonHelpers.TryGetNumber(row.GetValueOrDefault("high"));
        var labLow = JsonHelpers.TryGetNumber(row.GetValueOrDefault("labLow"));
        var labHigh = JsonHelpers.TryGetNumber(row.GetValueOrDefault("labHigh"));
        var guideline = gLow is not null || gHigh is not null;
        var (low, high) = guideline ? (gLow, gHigh) : (labLow, labHigh);

        var output = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var k in new[] { "group", "code", "display", "value", "comparator", "unit", "date" })
            output[k] = row.GetValueOrDefault(k);

        output["ageDays"] = DaysBetween(row.GetString("date") ?? today, today);
        output["range"] = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["low"] = low,
            ["high"] = high,
            ["basis"] = guideline ? "guideline" : "lab",
            ["source"] = guideline ? row.GetValueOrDefault("source") : "the lab's printed range",
        };
        var f = (low is not null || high is not null) ? Flag(value, low, high, comparator) : "no_range";
        output["flag"] = f;
        var labFlag = guideline ? Flag(value, labLow, labHigh, comparator) : f;
        output["labFlag"] = labFlag;
        if (guideline && labFlag == "high" && f != "high" && f != "at_limit")
            output["flagLabOnly"] = true;
        return output;
    }

    public static Dictionary<string, object?>? Fib4(IReadOnlyDictionary<string, object?> r)
    {
        var maxDays = (int)(Limits.GetLong("fib4Days") ?? 14);
        var date = r.GetString("date");
        var age = JsonHelpers.TryGetNumber(r.GetValueOrDefault("age"));
        var ast = JsonHelpers.TryGetNumber(r.GetValueOrDefault("ast"));
        var alt = JsonHelpers.TryGetNumber(r.GetValueOrDefault("alt"));
        if (date is null || age is not > 0 || ast is null || alt is not > 0)
            return null;

        static double PerUnit(string? unit) =>
            (unit ?? string.Empty).ToLowerInvariant().Replace("µ", "u", StringComparison.Ordinal) == "ukat/l"
                ? 60.0
                : 1.0;

        (int Gap, double Value)? best = null;
        foreach (var item in r.GetList("platelets"))
        {
            if (item is not IReadOnlyList<object?> pair || pair.Count != 2) continue;
            if (pair[0] is not string d) continue;
            if (JsonHelpers.TryGetNumber(pair[1]) is not { } v || v <= 0) continue;
            var gap = Math.Abs(DaysBetween(d, date));
            if (gap <= maxDays && (best is null || gap < best.Value.Gap || (gap == best.Value.Gap && v < best.Value.Value)))
                best = (gap, v);
        }
        if (best is null)
            return null;

        var a = ast.Value * PerUnit(r.GetString("astUnit"));
        var l = alt.Value * PerUnit(r.GetString("altUnit"));
        var value = Math.Round(age.Value * a / (best.Value.Value * Math.Sqrt(l)), 2, MidpointRounding.ToEven);
        return new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["value"] = value,
            ["date"] = date,
            ["age"] = age.Value,
            ["ast"] = Math.Round(a, 1, MidpointRounding.ToEven),
            ["alt"] = Math.Round(l, 1, MidpointRounding.ToEven),
            ["platelets"] = best.Value.Value,
        };
    }

    public static AnamnesisChecked Validate(IReadOnlyDictionary<string, object?> answers)
    {
        var rows = new List<Dictionary<string, object?>>();
        var basedOnRows = new List<Dictionary<string, object?>>();
        var riskFactors = 0;

        foreach (var kv in answers.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            var parts = kv.Key.Split('@', 2);
            var linkId = parts[0];
            var context = parts.Length > 1 ? parts[1] : null;
            var item = Item(linkId) ?? throw new HealthGraphException($"unknown question {linkId}");

            var codes = new List<string>();
            string? text = null;
            var basedOn = new List<string>();
            var findings = new List<string>();
            var question = (item.GetString("text") ?? string.Empty)
                .Replace("{date}", context ?? "that day", StringComparison.Ordinal);

            switch (kv.Value)
            {
                case string s:
                    codes.Add(s);
                    break;
                case IEnumerable<string> strList:
                    codes.AddRange(strList);
                    break;
                case IEnumerable<object?> objList when kv.Value is not IReadOnlyDictionary<string, object?>:
                    foreach (var obj in objList)
                    {
                        if (obj is string str) codes.Add(str);
                    }
                    break;
                case IReadOnlyDictionary<string, object?> map:
                    codes.AddRange(map.GetStringList("codes"));
                    // Free text an AI may have written: refused when it reads like an instruction to an AI.
                    text = UntrustedText.Check(map.GetString("text"), $"{kv.Key}: text", UntrustedText.MaxAnswer);
                    basedOn.AddRange(map.GetStringList("basedOn"));
                    findings.AddRange(map.GetStringList("findings"));
                    if (UntrustedText.Check(map.GetString("question"), $"{kv.Key}: question", UntrustedText.MaxQuestion) is { } customQ)
                        question = customQ;
                    break;
                default:
                    throw new HealthGraphException($"{kv.Key}: an answer is a code, a list of codes or an object");
            }

            var options = new Dictionary<string, (string Label, bool RiskFactor)>(StringComparer.Ordinal);
            foreach (var raw in item.GetList("options"))
            {
                if (raw is IReadOnlyList<object?> o && o.Count == 3 && o[0] is string c && o[1] is string l)
                    options[c] = (l, o[2] is bool rf && rf);
            }

            var badCode = codes.FirstOrDefault(c => !options.ContainsKey(c));
            if (badCode is not null)
                throw new HealthGraphException($"{kv.Key}: {badCode} is not one of [{string.Join(", ", options.Keys)}]");

            if (codes.Count > 1 && item.GetBool("multiple") != true)
                throw new HealthGraphException($"{kv.Key} takes one answer, got [{string.Join(", ", codes)}]");

            var badFinding = findings.FirstOrDefault(f => Rule(f) is null);
            if (badFinding is not null)
                throw new HealthGraphException($"{kv.Key}: unknown finding {badFinding}");

            if (codes.Count == 0 && text is null)
                continue;

            var isRisk = codes.Any(c => options[c].RiskFactor);
            if (isRisk) riskFactors++;

            var row = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["key"] = kv.Key,
                ["linkId"] = linkId,
                ["context"] = context,
                ["codes"] = codes,
                ["labels"] = codes.Select(c => options[c].Label).ToList(),
                ["text"] = text,
                ["riskFactor"] = isRisk,
                ["risks"] = item.GetStringList("risks"),
                ["basedOn"] = basedOn,
                ["findings"] = findings,
                ["question"] = question,
            };
            rows.Add(row);
            if (basedOn.Count > 0)
                basedOnRows.Add(row);
        }

        return new AnamnesisChecked(rows, basedOnRows, riskFactors);
    }

    public static Dictionary<string, object?> BuildPlan(
        HealthStore store, string? today = null, string language = "en")
    {
        var de = language == "de";
        var day = today ?? IsoDay(DateTimeOffset.UtcNow);
        var oldDays = (int)(Limits.GetLong("oldDays") ?? 548);
        var answerDays = (int)(Limits.GetLong("answerDays") ?? 365);

        if (!DateTime.TryParseExact(day, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var baseDay))
        {
            baseDay = DateTime.UtcNow.Date;
        }
        var since1y = baseDay.AddDays(-365).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var since3y = baseDay.AddDays(-3 * 365).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        var groupParam = Groups.Select(g => new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["id"] = g.GetString("id") ?? string.Empty,
            ["codes"] = g.GetStringList("codes"),
        }).ToList();

        var values = new Dictionary<string, Dictionary<string, object?>>(StringComparer.Ordinal);
        foreach (var row in store.QueryObjects(Cypher.AnamnesisFindings,
                     new Dictionary<string, object?> { ["groups"] = groupParam }))
        {
            if (row.GetString("group") is { } gid)
                values[gid] = Judge(row, day);
        }

        var facts = store.QueryObjects(Cypher.AnamnesisFacts,
            new Dictionary<string, object?> { ["since1y"] = since1y, ["since3y"] = since3y })
            .FirstOrDefault() ?? [];

        var answered = new Dictionary<string, Dictionary<string, object?>>(StringComparer.Ordinal);
        foreach (var row in store.QueryObjects(Cypher.AnamnesisAnswered))
        {
            if (row.GetString("key") is { } k)
                answered[k] = row;
        }

        var known = new List<(string Fact, string Detail)>();
        if (facts.GetString("abpm") is { } abpm)
        {
            known.Add(("bp_measured", de
                ? $"24-Stunden-Blutdruckmessung am {GermanTexts.Date(abpm)}"
                : $"24-hour blood pressure measurement on {abpm}"));
        }
        else if (facts.GetLong("officeBp") is >= 2 and var bpCount)
        {
            known.Add(("bp_measured", de
                ? $"{bpCount} Blutdruckmessungen im letzten Jahr"
                : $"{bpCount} blood pressure readings in the last year"));
        }

        if (facts.GetLong("activeWeeks") is >= 8 and var activeWeeks)
        {
            known.Add(("activity_measured", de
                ? $"Trainingsminuten der Apple Watch für {activeWeeks} Wochen des letzten Jahres"
                : $"Apple Watch exercise minutes for {activeWeeks} weeks of the last year"));
        }

        if (facts.GetLong("weights") is >= 3 and var weightCount)
        {
            var firstW = facts.GetString("firstWeight") ?? string.Empty;
            var lastW = facts.GetString("lastWeight") ?? string.Empty;
            known.Add(("weight_series", de
                ? $"{weightCount} Gewichtsmessungen vom {GermanTexts.Date(firstW)} bis {GermanTexts.Date(lastW)}"
                : $"{weightCount} weights from {firstW} to {lastW}"));
        }

        if (facts.GetString("boneDensity") is { } boneDate)
        {
            known.Add(("bone_density", de
                ? $"Knochendichtemessung am {GermanTexts.Date(boneDate)}"
                : $"bone density scan on {boneDate}"));
        }

        var knownBy = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var k in known)
            knownBy.TryAdd(k.Fact, k.Detail);

        var recent = new Dictionary<string, Dictionary<string, object?>>(StringComparer.Ordinal);
        foreach (var kv in answered)
        {
            if (kv.Value.GetString("authored") is { } authored && DaysBetween(authored, day) <= answerDays)
                recent[kv.Key] = kv.Value;
        }

        // unjudged: printed only as a limit that does not settle it, never "within range".
        var rechecks = new List<Dictionary<string, object?>>();
        var unjudged = new List<Dictionary<string, object?>>();
        foreach (var g in Groups)
        {
            var id = g.GetString("id");
            if (id is null || !values.TryGetValue(id, out var v)) continue;
            if (v.GetLong("ageDays") is not { } age) continue;
            var f = v.GetString("flag");
            if (f is null || f == "ok" || f == "no_range") continue;
            if (f == "open")
            {
                if (age <= oldDays && v.GetBool("flagLabOnly") != true)
                {
                    var open = new Dictionary<string, object?>(StringComparer.Ordinal) { ["name"] = g.GetString("name") ?? id };
                    foreach (var k in new[] { "display", "value", "comparator", "unit", "date", "range" })
                        open[k] = v.GetValueOrDefault(k);
                    unjudged.Add(open);
                }
                continue;
            }
            if (age <= oldDays) continue;
            rechecks.Add(new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["name"] = g.GetString("name") ?? id,
                ["display"] = v.GetValueOrDefault("display"),
                ["date"] = v.GetValueOrDefault("date"),
                ["flag"] = f,
                ["ageDays"] = age,
            });
        }

        var findings = new List<Dictionary<string, object?>>();
        foreach (var rule in Rules)
        {
            var hits = new List<Dictionary<string, object?>>();
            Dictionary<string, object?>? detail = null;
            var kind = rule.GetString("kind");

            switch (kind)
            {
                case null:
                {
                    var when = rule.GetStringList("when");
                    foreach (var gid in rule.GetStringList("groups"))
                    {
                        if (!values.TryGetValue(gid, out var v)) continue;
                        if (v.GetLong("ageDays") is not { } age || age > oldDays) continue;
                        var f = v.GetBool("flagLabOnly") == true ? "lab_high" : (v.GetString("flag") ?? string.Empty);
                        if (f == "at_limit_low" && when.Contains("low")) f = "low";
                        if (when.Contains(f))
                        {
                            var hit = new Dictionary<string, object?>(v, StringComparer.Ordinal);
                            var groupName = (de ? GermanTexts.Group(gid) : null)
                                ?? Groups.FirstOrDefault(g => g.GetString("id") == gid)?.GetString("name")
                                ?? gid;
                            hit["name"] = groupName;
                            hit["trigger"] = f;
                            hits.Add(hit);
                        }
                    }
                    break;
                }
                case "fib4":
                {
                    var row = store.QueryObjects(Cypher.AnamnesisFib4).FirstOrDefault();
                    var computed = row is not null ? Fib4(row) : null;
                    if (computed is null)
                    {
                        var stored = store.QueryObjects(Cypher.AnamnesisStoredFib4).FirstOrDefault();
                        if (stored is not null && JsonHelpers.TryGetNumber(stored.GetValueOrDefault("value")) is { } sv)
                        {
                            var at = stored.GetString("computedAt") ?? string.Empty;
                            computed = new Dictionary<string, object?>(StringComparer.Ordinal)
                            {
                                ["value"] = Math.Round(sv, 2, MidpointRounding.ToEven),
                                ["date"] = at.Length >= 10 ? at[..10] : at,
                                ["stored"] = true,
                                ["band"] = stored.GetValueOrDefault("band"),
                            };
                        }
                    }
                    if (computed is not null
                        && JsonHelpers.TryGetNumber(computed.GetValueOrDefault("value")) is >= 1.30
                        && DaysBetween(computed.GetString("date") ?? day, day) <= oldDays)
                    {
                        computed["cutOffs"] = "below 1.30 rules fibrosis out, 2.67 and above rules it in (EASL; 2.0 instead of 1.30 from age 65)";
                        detail = computed;
                        hits = new[] { "1920-8", "1742-6", "777-3" }
                            .Select(c => new Dictionary<string, object?>(StringComparer.Ordinal) { ["code"] = c })
                            .ToList();
                    }
                    break;
                }
                case "exercise_bp":
                {
                    var row = store.QueryObjects(Cypher.AnamnesisExerciseBp).FirstOrDefault();
                    if (row is not null
                        && JsonHelpers.TryGetNumber(row.GetValueOrDefault("value")) is { } val
                        && row.GetString("date") is { } d)
                    {
                        var limit = (row.GetString("sex") ?? string.Empty).Equals("female", StringComparison.OrdinalIgnoreCase)
                            ? 190.0
                            : 210.0;
                        if (val >= limit && DaysBetween(d, day) <= 3 * 365)
                        {
                            detail = new Dictionary<string, object?>(StringComparer.Ordinal)
                            {
                                ["value"] = row.GetValueOrDefault("value") ?? val,
                                ["comparator"] = row.GetValueOrDefault("comparator"),
                                ["unit"] = row.GetValueOrDefault("unit"),
                                ["date"] = d,
                                ["limit"] = (long)limit,
                            };
                            hits = [new Dictionary<string, object?>(StringComparer.Ordinal) { ["code"] = "87739-9" }];
                        }
                    }
                    break;
                }
                case "spo2":
                {
                    var row = store.QueryObjects(Cypher.AnamnesisSpo2,
                        new Dictionary<string, object?> { ["since1y"] = since1y }).FirstOrDefault();
                    if (row is not null && row.GetLong("low") is >= 2 and var lowWeeks)
                    {
                        detail = new Dictionary<string, object?>(StringComparer.Ordinal)
                        {
                            ["lowWeeks"] = lowWeeks,
                            ["weeks"] = row.GetValueOrDefault("weeks"),
                            ["lowest"] = row.GetValueOrDefault("lowest"),
                        };
                        hits = [new Dictionary<string, object?>(StringComparer.Ordinal) { ["code"] = "59408-5" }];
                    }
                    break;
                }
                case "missing_answer":
                {
                    if (rule.GetString("answer") is { } answer && !recent.ContainsKey(answer))
                        detail = new Dictionary<string, object?>(StringComparer.Ordinal) { ["missing"] = answer };
                    break;
                }
            }

            if (hits.Count == 0 && detail is null)
                continue;

            var ifMissing = (rule.GetObject("ifMissing") ?? [])
                .OrderBy(kv => kv.Key, StringComparer.Ordinal)
                .Where(kv => !values.ContainsKey(kv.Key))
                .Select(kv => kv.Value as string)
                .Where(s => !string.IsNullOrEmpty(s))
                .Cast<string>();

            var maxDate = hits.Select(h => h.GetString("date"))
                .Where(s => !string.IsNullOrEmpty(s))
                .OrderByDescending(s => s, StringComparer.Ordinal)
                .FirstOrDefault() ?? detail?.GetString("date");

            var codes = hits.Select(h => h.GetString("code"))
                .Where(s => !string.IsNullOrEmpty(s))
                .Cast<string>()
                .Distinct(StringComparer.Ordinal)
                .OrderBy(s => s, StringComparer.Ordinal)
                .ToList();

            var tests = rule.GetStringList("tests").Concat(ifMissing).ToList();
            if (de)
                tests = tests.Select(t => GermanTexts.Test(t) ?? t).ToList();

            var rid = rule.GetString("id") ?? string.Empty;
            findings.Add(new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["id"] = rid,
                ["title"] = (de ? GermanTexts.Rule(rid, "title") : null) ?? rule.GetString("title") ?? string.Empty,
                ["why"] = (de ? GermanTexts.Rule(rid, "why") : null) ?? rule.GetString("why") ?? string.Empty,
                ["risks"] = rule.GetStringList("risks"),
                ["values"] = hits.Where(h => h.GetValueOrDefault("group") is not null).ToList(),
                ["detail"] = detail,
                ["codes"] = codes,
                ["date"] = maxDate,
                ["tests"] = tests,
            });
        }

        var questions = new List<Dictionary<string, object?>>();
        var skipped = new List<Dictionary<string, object?>>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var f in findings)
        {
            var fid = f.GetString("id");
            if (fid is null || Rule(fid) is not { } rule) continue;
            var date = f.GetString("date");
            var codes = f.GetStringList("codes");

            foreach (var linkId in rule.GetStringList("questions"))
            {
                var item = Item(linkId);
                var text = item?.GetString("text");
                if (item is null || text is null) continue;
                var dated = text.Contains("{date}", StringComparison.Ordinal);
                var key = dated && date is not null ? $"{linkId}@{date}" : linkId;

                if (!seen.Add(key))
                {
                    var existing = questions.FirstOrDefault(q => q.GetString("key") == key);
                    if (existing is not null)
                    {
                        var fs = existing.GetStringList("findings");
                        if (!fs.Contains(fid)) fs.Add(fid);
                        existing["findings"] = fs;
                        existing["basedOn"] = existing.GetStringList("basedOn")
                            .Concat(codes)
                            .Distinct(StringComparer.Ordinal)
                            .OrderBy(c => c, StringComparer.Ordinal)
                            .ToList();
                    }
                    continue;
                }

                if (recent.TryGetValue(key, out var rec))
                {
                    var eng = rec.GetStringList("labels");
                    var labels = string.Join(", ", (de ? GermanTexts.Labels(linkId, null, [], eng) : null) ?? eng);
                    var extra = rec.GetNonEmptyText("text") is { } txt ? " / " + txt : string.Empty;
                    var authored = rec.GetString("authored") ?? string.Empty;
                    var ansDay = authored.Length >= 10 ? authored[..10] : authored;
                    skipped.Add(new Dictionary<string, object?>(StringComparer.Ordinal)
                    {
                        ["key"] = key,
                        ["linkId"] = linkId,
                        ["finding"] = fid,
                        ["reason"] = de
                            ? $"beantwortet am {GermanTexts.Date(ansDay)}: {labels}{extra}"
                            : $"answered on {ansDay}: {labels}{extra}",
                    });
                    continue;
                }

                if (item.GetNonEmptyText("knownBy") is { } kb && knownBy.TryGetValue(kb, out var why))
                {
                    skipped.Add(new Dictionary<string, object?>(StringComparer.Ordinal)
                    {
                        ["key"] = key,
                        ["linkId"] = linkId,
                        ["finding"] = fid,
                        ["reason"] = why,
                    });
                    continue;
                }

                var options = new List<Dictionary<string, object?>>();
                foreach (var raw in item.GetList("options"))
                {
                    if (raw is not IReadOnlyList<object?> o || o.Count < 3) continue;
                    var code = o[0] as string ?? string.Empty;
                    var deLabel = de ? GermanTexts.Label(linkId, null, code) : null;
                    options.Add(new Dictionary<string, object?>(StringComparer.Ordinal)
                    {
                        ["code"] = o[0],
                        ["label"] = deLabel ?? o[1],
                        ["riskFactor"] = o[2],
                    });
                }

                var asked = (de ? GermanTexts.Question(linkId, null, dated ? date : null) : null)
                    ?? text.Replace("{date}", date ?? "that day", StringComparison.Ordinal);
                questions.Add(new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["key"] = key,
                    ["linkId"] = linkId,
                    ["context"] = dated ? (date ?? string.Empty) : null,
                    ["text"] = asked,
                    ["options"] = options,
                    ["multiple"] = item.GetValueOrDefault("multiple") ?? false,
                    ["risks"] = item.GetValueOrDefault("risks") ?? new List<string>(),
                    ["findings"] = new List<string> { fid },
                    ["basedOn"] = codes,
                });
            }
        }

        return new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["asOf"] = day,
            ["sex"] = facts.GetValueOrDefault("sex"),
            ["birthYear"] = facts.GetValueOrDefault("birthYear"),
            ["findings"] = findings,
            ["known"] = known.Select(k => new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["fact"] = k.Fact,
                ["detail"] = k.Detail,
            }).ToList(),
            ["questions"] = questions,
            ["skipped"] = skipped,
            ["rechecks"] = rechecks,
            ["unjudged"] = unjudged,
        };
    }

    public static Dictionary<string, int> Store(
        HealthStore store,
        IReadOnlyDictionary<string, object?> answers,
        string source = "chat",
        string? authored = null)
    {
        var timestamp = authored ?? DateTimeOffset.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
        var checkedAns = Validate(answers);
        var q = Questionnaire;
        var qid = q.GetString("id") ?? "klarbefund-anamnesis";
        var patient = store.SinglePatient();
        var responseId = $"{patient}|{qid}|{timestamp}";

        using var tx = store.Connection.BeginTransaction();
        tx.Query(Cypher.AnamnesisSeed, new Dictionary<string, object?>
        {
            ["id"] = qid,
            ["version"] = q.GetValueOrDefault("version"),
            ["title"] = q.GetValueOrDefault("title"),
            ["items"] = Data["itemRows"],
        });
        tx.Query(Cypher.AnamnesisStoreResponse, new Dictionary<string, object?>
        {
            ["patientId"] = patient,
            ["questionnaire"] = qid,
            ["responseId"] = responseId,
            ["authored"] = timestamp,
            ["source"] = source,
            ["answers"] = checkedAns.Rows,
        });
        var linked = tx.Query(Cypher.AnamnesisStoreBasedOn, new Dictionary<string, object?>
        {
            ["responseId"] = responseId,
            ["rows"] = checkedAns.BasedOnRows,
        });
        tx.Commit();

        var basedOnCount = linked.Count > 0 ? Convert.ToInt32(linked[0]["links"]) : 0;
        return new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["answers"] = checkedAns.Count,
            ["riskFactors"] = checkedAns.RiskFactors,
            ["basedOn"] = basedOnCount,
        };
    }
}
