#nullable enable

using System.Globalization;

namespace Klarbefund.Windows.HealthGraph;

public sealed record ProtocolChecked(string ProtocolId, IReadOnlyList<Dictionary<string, object?>> Rows)
{
    public int Count => Rows.Count;
}

/// <summary>
/// Validated clinical questionnaire protocols (Life's Essential 8, FINDRISC, AUDIT-C, MEDAS-14, PHQ-2,
/// tobacco, family history, lipid therapy, eating pattern) matching <c>health_graph/protocols.py</c>
/// and <c>swift/Sources/HealthGraph/Protocols.swift</c>.
/// </summary>
public static class ProtocolEngine
{
    private static readonly Lazy<Dictionary<string, object?>> Parsed =
        new(() => JsonHelpers.ParseObject(ProtocolData.Json));

    private static readonly HashSet<string> RareFrequencies = new(StringComparer.Ordinal) { "never", "<1/month" };

    private static readonly Dictionary<string, (string? Snomed, string Meaning)> PlantGroups =
        new(StringComparer.Ordinal)
        {
            ["vegan"] = ("1255165006", "no meat, fish, eggs or dairy (AHS-2: each less than once a month)"),
            ["lacto-ovo-vegetarian"] = ("765023004", "eggs and dairy, no meat or fish"),
            ["lacto-vegetarian"] = ("765022009", "dairy, no meat, fish or eggs"),
            ["ovo-vegetarian"] = ("1255167003", "eggs, no meat, fish or dairy"),
            ["pesco-vegetarian"] = ("1255166007", "fish at least monthly, meat less than monthly"),
            ["semi-vegetarian"] = (null, "meat at least monthly, meat and fish each less than weekly"),
            ["non-vegetarian"] = (null, "meat or fish weekly or more"),
        };

    public static Dictionary<string, object?> Data => Parsed.Value;
    public static List<Dictionary<string, object?>> Definitions => Data.GetObjects("protocols");
    public static IReadOnlyList<string> Ids =>
        Definitions.Select(d => d.GetString("id")).Where(s => s is not null).Cast<string>().ToArray();

    public static Dictionary<string, object?>? Definition(string id) =>
        Definitions.FirstOrDefault(p => p.GetString("id") == id);

    public static List<Dictionary<string, object?>> Items(IReadOnlyDictionary<string, object?> protocol) =>
        protocol.GetObjects("items");

    public static List<Dictionary<string, object?>> Options(IReadOnlyDictionary<string, object?> item) =>
        item.GetObjects("options");

    public static Dictionary<string, object?>? Option(IReadOnlyDictionary<string, object?> item, string code) =>
        Options(item).FirstOrDefault(o => o.GetString("code") == code);

    public static double? Points(IReadOnlyDictionary<string, object?> option) =>
        JsonHelpers.TryGetNumber(option.GetValueOrDefault("points"));

    public static List<Dictionary<string, object?>> Catalog()
    {
        var itemKeys = new HashSet<string>(StringComparer.Ordinal)
        {
            "linkId", "text", "type", "multiple", "loinc", "snomed", "metric", "prefill",
            "enableWhen", "options", "labels", "points", "optionSnomed"
        };
        var extraKeys = new[] { "bands", "cutOff", "flagFrom", "flagBelow", "bandSnomed", "evidence" };

        var rows = new List<Dictionary<string, object?>>();
        foreach (var row in Data.GetObjects("rows"))
        {
            var outRow = new Dictionary<string, object?>(row, StringComparer.Ordinal);
            var p = Definition(row.GetString("id") ?? string.Empty) ?? [];
            foreach (var k in extraKeys)
            {
                if (p.TryGetValue(k, out var val) && val is not null)
                    outRow[k] = val;
            }
            outRow["items"] = row.GetObjects("items")
                .Select(it => it.Where(kv => itemKeys.Contains(kv.Key))
                    .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal))
                .ToList();
            rows.Add(outRow);
        }
        return rows;
    }

    public static bool Enabled(
        IReadOnlyDictionary<string, object?> item,
        IReadOnlyDictionary<string, IReadOnlyList<string>> answers)
    {
        var cond = item.GetObject("enableWhen");
        if (cond is null) return true;
        foreach (var kv in cond)
        {
            var wants = kv.Value switch
            {
                string s => [s],
                IEnumerable<string> sl => sl.ToList(),
                IEnumerable<object?> ol when kv.Value is not string => ol.OfType<string>().ToList(),
                _ => new List<string> { string.Empty },
            };
            var given = answers.GetValueOrDefault(kv.Key) ?? [];
            if (!given.Any(g => wants.Contains(g, StringComparer.Ordinal)))
                return false;
        }
        return true;
    }

    public static Dictionary<string, object?>? Score(
        IReadOnlyDictionary<string, object?> protocol,
        IReadOnlyDictionary<string, IReadOnlyList<string>> answers,
        string? sex = null)
    {
        var method = protocol.GetString("method");
        if (method == "family") return FamilySummary(answers);
        if (method == "plant") return PlantSummary(answers);

        var shown = Items(protocol).Where(it => Enabled(it, answers)).ToList();
        Dictionary<string, object?> result;
        switch (method)
        {
            case "sum":
            {
                double got = 0.0, lo = 0.0, hi = 0.0;
                var missing = new List<string>();
                foreach (var it in shown)
                {
                    if (it.GetObject("skipIf") is { } skip &&
                        skip.All(kv => answers.GetValueOrDefault(kv.Key)?.FirstOrDefault() == kv.Value as string))
                    {
                        continue;
                    }
                    var link = it.GetString("linkId") ?? string.Empty;
                    var pts = Options(it).Select(Points).Where(v => v is not null).Select(v => v!.Value).ToList();
                    var code = answers.GetValueOrDefault(link)?.FirstOrDefault();
                    if (code is not null)
                    {
                        got += Option(it, code) is { } opt ? (Points(opt) ?? 0.0) : 0.0;
                    }
                    else
                    {
                        missing.Add(link);
                        lo += pts.Count > 0 ? pts.Min() : 0.0;
                        hi += pts.Count > 0 ? pts.Max() : 0.0;
                    }
                }
                result = new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["value"] = got,
                    ["min"] = got + lo,
                    ["max"] = got + hi,
                    ["missing"] = missing,
                    ["complete"] = missing.Count == 0,
                };
                break;
            }
            case "le8":
            {
                var order = new List<string>();
                var baseScores = new Dictionary<string, double>(StringComparer.Ordinal);
                var adjustScores = new Dictionary<string, double>(StringComparer.Ordinal);
                foreach (var it in shown)
                {
                    var metric = it.GetString("metric") ?? string.Empty;
                    if (!order.Contains(metric)) order.Add(metric);
                    var code = answers.GetValueOrDefault(it.GetString("linkId") ?? string.Empty)?.FirstOrDefault();
                    if (code is null) continue;
                    var pts = Option(it, code) is { } opt ? (Points(opt) ?? 0.0) : 0.0;
                    if (it.GetBool("adjust") == true)
                        adjustScores[metric] = adjustScores.GetValueOrDefault(metric) + pts;
                    else
                        baseScores[metric] = pts;
                }
                var per = new Dictionary<string, double>(StringComparer.Ordinal);
                foreach (var kv in baseScores)
                    per[kv.Key] = kv.Value == 0 ? 0.0 : Math.Max(0.0, kv.Value + adjustScores.GetValueOrDefault(kv.Key));
                var missing = order.Where(m => !per.ContainsKey(m)).ToList();
                result = new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["metrics"] = per.ToDictionary(kv => kv.Key, kv => (object?)kv.Value, StringComparer.Ordinal),
                    ["missing"] = missing,
                    ["complete"] = missing.Count == 0,
                };
                if (per.Count > 0)
                {
                    var sum = per.Values.Sum();
                    result["value"] = Math.Round(sum / per.Count, MidpointRounding.ToEven);
                }
                break;
            }
            default:
                return null;
        }

        if (JsonHelpers.TryGetNumber(result.GetValueOrDefault("value")) is { } val
            && result.GetBool("complete") == true)
        {
            var (idx, label, meaning) = Band(protocol, val, sex);
            result["band"] = label;
            result["meaning"] = meaning;
            result["flag"] = Flagged(protocol, val, idx);
            var bandSnomed = protocol.GetStringList("bandSnomed");
            if (idx < bandSnomed.Count)
                result["snomed"] = bandSnomed[idx];
        }
        return result;
    }

    public static (int Index, string Label, string Meaning) Band(
        IReadOnlyDictionary<string, object?> protocol, double value, string? sex)
    {
        var bands = protocol.GetList("bands");
        var idx = 0;
        if (protocol.GetObject("cutOff") is { } cut)
        {
            var sexKey = (sex ?? "any").ToLowerInvariant();
            var limit = JsonHelpers.TryGetNumber(cut.GetValueOrDefault(sexKey))
                ?? JsonHelpers.TryGetNumber(cut.GetValueOrDefault("any"))
                ?? double.PositiveInfinity;
            idx = value >= limit ? 1 : 0;
        }
        else
        {
            for (var k = 0; k < bands.Count; k++)
            {
                if (bands[k] is IReadOnlyList<object?> row && row.Count > 0
                    && value >= (JsonHelpers.TryGetNumber(row[0]) ?? 0.0))
                {
                    idx = k;
                }
            }
        }
        if (idx >= bands.Count || bands[idx] is not IReadOnlyList<object?> chosen || chosen.Count != 3)
            return (idx, string.Empty, string.Empty);
        return (idx, chosen[1] as string ?? string.Empty, chosen[2] as string ?? string.Empty);
    }

    public static bool Flagged(IReadOnlyDictionary<string, object?> protocol, double value, int bandIndex)
    {
        if (protocol.GetObject("cutOff") is not null) return bandIndex == 1;
        if (JsonHelpers.TryGetNumber(protocol.GetValueOrDefault("flagFrom")) is { } from) return value >= from;
        if (JsonHelpers.TryGetNumber(protocol.GetValueOrDefault("flagBelow")) is { } below) return value < below;
        return false;
    }

    public static Dictionary<string, object?>? FamilySummary(
        IReadOnlyDictionary<string, IReadOnlyList<string>> answers)
    {
        var who = new HashSet<string>(answers.GetValueOrDefault("family-cvd-who") ?? [], StringComparer.Ordinal);
        if (who.Count == 0) return null;
        string? One(string k) => answers.GetValueOrDefault(k)?.FirstOrDefault();

        if (who.Count == 1 && who.Contains("none"))
        {
            return new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["complete"] = true,
                ["band"] = "none",
                ["meaning"] = "no heart disease in parents or siblings",
                ["snomed"] = "160270001",
                ["flag"] = false,
                ["derived"] = new Dictionary<string, object?>(StringComparer.Ordinal) { ["family-cvd"] = "no" },
            };
        }

        var early = new List<string>();
        if (who.Contains("father") && One("family-cvd-father-age") == "<55") early.Add("father before 55");
        if (who.Contains("mother") && One("family-cvd-mother-age") == "<65") early.Add("mother before 65");
        var sibling = who.Contains("brother") || who.Contains("sister");
        if (sibling && One("family-cvd-sibling-age") == "yes") early.Add("a brother or sister early");

        if (early.Count > 0)
        {
            var male = early.Any(s => s.StartsWith("father", StringComparison.Ordinal) || s.StartsWith("a brother", StringComparison.Ordinal));
            return new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["complete"] = true,
                ["band"] = "premature",
                ["flag"] = true,
                ["meaning"] = $"premature heart disease in the family ({string.Join(", ", early)}): an ESC 2021 risk modifier",
                ["snomed"] = male ? "439724007" : "438825005",
                ["derived"] = new Dictionary<string, object?>(StringComparer.Ordinal) { ["family-cvd"] = "yes" },
            };
        }

        var unknown = (who.Contains("father") && (One("family-cvd-father-age") ?? "unknown") == "unknown")
            || (who.Contains("mother") && (One("family-cvd-mother-age") ?? "unknown") == "unknown")
            || (sibling && (One("family-cvd-sibling-age") ?? "unknown") == "unknown");
        if (unknown || (who.Count == 1 && who.Contains("unknown")))
        {
            return new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["complete"] = false,
                ["band"] = "age unknown",
                ["flag"] = false,
                ["meaning"] = "the age at the first event decides whether it counts",
                ["snomed"] = "266894000",
            };
        }

        return new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["complete"] = true,
            ["band"] = "later in life",
            ["flag"] = false,
            ["meaning"] = "heart disease in the family, but not early: not a risk modifier in ESC 2021",
            ["snomed"] = "266894000",
            ["derived"] = new Dictionary<string, object?>(StringComparer.Ordinal) { ["family-cvd"] = "no" },
        };
    }

    public static Dictionary<string, object?>? PlantSummary(
        IReadOnlyDictionary<string, IReadOnlyList<string>> answers)
    {
        string? One(string k) => answers.GetValueOrDefault(k)?.FirstOrDefault();
        var meat = One("plant-meat");
        if (meat is null) return null;
        var fish = One("plant-fish");
        var eggs = One("plant-eggs");
        var dairy = One("plant-dairy");

        string group;
        if (!RareFrequencies.Contains(meat))
        {
            if (meat == "1+/week" || fish == "1+/week")
            {
                group = "non-vegetarian";
            }
            else if (fish is null)
            {
                return new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["complete"] = false,
                    ["band"] = "not vegetarian",
                    ["flag"] = false,
                    ["meaning"] = "meat at least monthly: the fish question decides semi- or non-vegetarian",
                };
            }
            else
            {
                group = "semi-vegetarian";
            }
        }
        else if (fish is not null)
        {
            if (!RareFrequencies.Contains(fish))
            {
                group = "pesco-vegetarian";
            }
            else if (eggs is not null && dairy is not null)
            {
                var e = !RareFrequencies.Contains(eggs);
                var d = !RareFrequencies.Contains(dairy);
                group = e && d ? "lacto-ovo-vegetarian"
                    : d ? "lacto-vegetarian"
                    : e ? "ovo-vegetarian"
                    : "vegan";
            }
            else
            {
                return new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["complete"] = false,
                    ["band"] = "vegetarian",
                    ["snomed"] = "765021002",
                    ["flag"] = false,
                    ["meaning"] = "no meat or fish: eggs and dairy decide lacto-ovo, lacto, ovo or vegan",
                };
            }
        }
        else
        {
            return new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["complete"] = false,
                ["band"] = "vegetarian",
                ["snomed"] = "765021002",
                ["flag"] = false,
                ["meaning"] = "no meat: the fish, egg and dairy questions give the group",
            };
        }

        var (snomed, meaning) = PlantGroups.TryGetValue(group, out var pg) ? pg : (null, group);
        var output = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["complete"] = true,
            ["band"] = group,
            ["meaning"] = meaning,
            ["flag"] = false,
        };
        if (snomed is not null) output["snomed"] = snomed;

        if (RareFrequencies.Contains(meat))
        {
            switch (One("plant-b12"))
            {
                case null:
                    output["complete"] = false;
                    output["meaning"] = meaning + "; how you get vitamin B12 is still open";
                    break;
                case "no":
                case "fortified":
                    output["flag"] = true;
                    output["meaning"] = meaning + "; no reliable vitamin B12 source: DGE 2024 asks vegans for a supplement, and most vegetarians without one run low too (Herrmann 2003)";
                    break;
                default:
                    output["meaning"] = meaning + "; vitamin B12 from a supplement";
                    break;
            }
        }

        return output;
    }

    public static ProtocolChecked Validate(string protocolId, IReadOnlyDictionary<string, object?> answers)
    {
        var p = Definition(protocolId)
            ?? throw new HealthGraphException($"unknown protocol {protocolId}; known: {string.Join(", ", Ids)}");

        var rows = new List<Dictionary<string, object?>>();
        var items = Items(p);
        foreach (var kv in answers.OrderBy(a => a.Key, StringComparer.Ordinal))
        {
            var linkId = kv.Key;
            var item = items.FirstOrDefault(i => i.GetString("linkId") == linkId)
                ?? throw new HealthGraphException($"{protocolId}: unknown question {linkId}");

            var codes = new List<string>();
            string? text = null;
            string? prefilled = null;
            string? observation = null;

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
                    text = UntrustedText.Check(map.GetString("text"), $"{linkId}: text", UntrustedText.MaxAnswer);
                    prefilled = UntrustedText.Check(map.GetString("prefilled"), $"{linkId}: prefilled", UntrustedText.MaxQuestion);
                    observation = UntrustedText.Check(map.GetString("observation"), $"{linkId}: observation", UntrustedText.MaxNote);
                    break;
                default:
                    throw new HealthGraphException($"{linkId}: an answer is a code, a list of codes or an object");
            }

            var question = item.GetString("text") ?? string.Empty;
            if (item.GetString("type") == "month")
            {
                var rawMonth = text ?? codes.FirstOrDefault() ?? string.Empty;
                var month = rawMonth.Length >= 7 ? rawMonth[..7] : rawMonth;
                var parts = month.Split('-');
                if (parts.Length != 2
                    || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var y)
                    || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var m)
                    || y <= 1900 || m < 1 || m > 12)
                {
                    throw new HealthGraphException($"{linkId}: {month} is not a year and month (YYYY-MM)");
                }
                rows.Add(new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["linkId"] = linkId,
                    ["codes"] = new List<string>(),
                    ["labels"] = new List<string>(),
                    ["text"] = month,
                    ["snomed"] = new List<string>(),
                    ["points"] = null,
                    ["riskFactor"] = false,
                    ["question"] = question,
                    ["prefilled"] = prefilled,
                    ["observation"] = observation,
                });
                continue;
            }

            var bad = codes.FirstOrDefault(c => Option(item, c) is null);
            if (bad is not null)
            {
                var allowed = string.Join(", ", Options(item).Select(o => o.GetString("code")).Where(c => c is not null));
                throw new HealthGraphException($"{linkId}: {bad} is not one of [{allowed}]");
            }

            if (codes.Count > 1 && item.GetBool("multiple") != true)
                throw new HealthGraphException($"{linkId} takes one answer, got [{string.Join(", ", codes)}]");

            if (codes.Count == 0 && text is null)
                continue;

            var chosen = codes.Select(c => Option(item, c)!).ToList();
            var pts = chosen.Select(Points).Where(v => v is not null).Select(v => v!.Value).ToList();
            rows.Add(new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["linkId"] = linkId,
                ["codes"] = codes,
                ["labels"] = chosen.Select(o => o.GetString("label") ?? string.Empty).ToList(),
                ["text"] = text,
                ["snomed"] = chosen.Select(o => o.GetNonEmptyText("snomed")).Where(s => s is not null).Cast<string>().ToList(),
                ["points"] = pts.Count == 0 ? null : (object?)pts.Sum(),
                ["riskFactor"] = chosen.Any(o => o.GetBool("riskFactor") == true),
                ["question"] = question,
                ["prefilled"] = prefilled,
                ["observation"] = observation,
            });
        }

        return new ProtocolChecked(protocolId, rows);
    }

    public static Dictionary<string, object?> Store(
        HealthStore store,
        string protocolId,
        IReadOnlyDictionary<string, object?> answers,
        string source = "chat",
        string? authored = null)
    {
        var timestamp = authored ?? DateTimeOffset.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
        var checkedAns = Validate(protocolId, answers);
        var p = Definition(protocolId) ?? throw new HealthGraphException("unknown protocol");
        store.SeedProtocols();

        var patient = store.SinglePatient();
        var sexRow = store.QueryObjects("MATCH (p:Patient) RETURN p.gender AS g").FirstOrDefault();
        var sex = sexRow?.GetNonEmptyText("g");

        var codeMap = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        foreach (var r in checkedAns.Rows)
        {
            var codes = r.GetStringList("codes");
            if (codes.Count > 0 && r.GetString("linkId") is { } link)
                codeMap[link] = codes;
        }
        var scoreResult = Score(p, codeMap, sex) ?? [];
        var responseId = $"{patient}|{protocolId}|{timestamp}";
        var flag = scoreResult.GetBool("flag") == true;
        var complete = scoreResult.GetBool("complete") ?? true;

        var derived = new List<Dictionary<string, object?>>();
        foreach (var kv in scoreResult.GetObject("derived") ?? [])
        {
            if (kv.Value is not string dCode) continue;
            derived.Add(new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["linkId"] = kv.Key,
                ["codes"] = new List<string> { dCode },
                ["labels"] = new List<string> { dCode == "yes" ? "Yes" : "No" },
                ["riskFactor"] = dCode == "yes",
                ["question"] = "Did a parent or sibling have heart disease early (men before 55, women before 65)?",
            });
        }

        using var tx = store.Connection.BeginTransaction();
        tx.Query(Cypher.ProtocolStoreResponse, new Dictionary<string, object?>
        {
            ["patientId"] = patient,
            ["protocol"] = protocolId,
            ["responseId"] = responseId,
            ["authored"] = timestamp,
            ["status"] = complete ? "completed" : "in-progress",
            ["source"] = source,
            ["score"] = scoreResult.GetValueOrDefault("value"),
            ["band"] = scoreResult.GetValueOrDefault("band"),
            ["meaning"] = scoreResult.GetValueOrDefault("meaning"),
            ["flag"] = flag,
            ["answers"] = checkedAns.Rows,
        });
        tx.Query(Cypher.ProtocolStoreAnswerCodes, new Dictionary<string, object?>
        {
            ["responseId"] = responseId,
            ["rows"] = checkedAns.Rows.Where(r => r.GetStringList("snomed").Count > 0).ToList(),
        });
        var prefilled = checkedAns.Rows.Where(r => r.GetNonEmptyText("observation") is not null).ToList();
        if (prefilled.Count > 0)
        {
            tx.Query(Cypher.ProtocolStorePrefilledFrom, new Dictionary<string, object?>
            {
                ["responseId"] = responseId,
                ["rows"] = prefilled,
            });
        }

        var responseCodes = new List<string>();
        if (p.GetNonEmptyText("scoreSnomed") is { } sCode) responseCodes.Add(sCode);
        if (scoreResult.GetNonEmptyText("snomed") is { } bCode) responseCodes.Add(bCode);

        var flagRisks = flag ? (p.GetValueOrDefault("flagRisks") ?? p.GetValueOrDefault("risks")) : new List<string>();
        tx.Query(Cypher.ProtocolStoreResponseLinks, new Dictionary<string, object?>
        {
            ["responseId"] = responseId,
            ["snomed"] = responseCodes,
            ["risks"] = flagRisks ?? new List<string>(),
        });
        if (derived.Count > 0)
        {
            tx.Query(Cypher.ProtocolStoreDerived, new Dictionary<string, object?>
            {
                ["responseId"] = responseId,
                ["rows"] = derived,
                ["authored"] = timestamp,
                ["protocol"] = protocolId,
            });
        }
        tx.Commit();

        return new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["answers"] = checkedAns.Count,
            ["score"] = scoreResult.GetValueOrDefault("value"),
            ["band"] = scoreResult.GetValueOrDefault("band"),
            ["flag"] = flag,
            ["derived"] = derived.Count,
            ["name"] = p.GetString("name") ?? protocolId,
        };
    }
}
