#nullable enable

using System.Globalization;

namespace Klarbefund.Windows.HealthGraph;

/// <summary>
/// Builds the interactive 3D graph payload and HTML injection matching <c>scripts/graph3d.py</c>
/// and <c>swift/Sources/HealthGraph/Graph3D.swift</c>.
/// </summary>
public static class Graph3DBuilder
{
    public static string Num(object? value) => value switch
    {
        null => string.Empty,
        double d => d.ToString("G6", CultureInfo.InvariantCulture),
        float f => f.ToString("G6", CultureInfo.InvariantCulture),
        int or long or short or byte or sbyte or uint or ulong or ushort or decimal =>
            Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty,
        string s => s,
        _ => value.ToString() ?? string.Empty,
    };

    public static (string Group, string Name, List<string> Lines) Describe(
        string label, IReadOnlyDictionary<string, object?> p)
    {
        switch (label)
        {
            case "Observation":
            {
                var device = p.GetString("sourceKind") == "device-weekly-mean";
                var name = p.GetNonEmptyText("display") ?? p.GetNonEmptyText("loincDisplay") ?? p.GetNonEmptyText("code") ?? "Observation";
                var valStr = $"{p.GetNonEmptyText("comparator") ?? string.Empty}{Num(p.GetValueOrDefault("valueQuantity"))} {p.GetNonEmptyText("unit") ?? string.Empty}".Trim();
                var lines = new List<string>
                {
                    valStr,
                    p.GetNonEmptyText("effectiveDate") ?? p.GetNonEmptyText("effectiveStart") ?? string.Empty,
                };
                if (p.GetNonEmptyText("code") is { } code) lines.Add($"LOINC {code}");
                if (p.GetValueOrDefault("referenceLow") is not null || p.GetValueOrDefault("referenceHigh") is not null)
                    lines.Add($"Lab range {Num(p.GetValueOrDefault("referenceLow"))} – {Num(p.GetValueOrDefault("referenceHigh"))}");
                else if (p.GetNonEmptyText("referenceText") is { } refText)
                    lines.Add($"Lab range {refText}");
                if (p.GetNonEmptyText("taxonDisplay") is { } taxon) lines.Add(taxon);
                if (p.GetNonEmptyText("sourceLine") is { } srcLine) lines.Add($"Source {srcLine}");
                if (p.GetNonEmptyText("duplicateOf") is not null) lines.Add("Also in another report");
                return (device ? "Apple Watch week" : "Lab value", name, lines);
            }
            case "DiagnosticReport":
                return (label, p.GetNonEmptyText("title") ?? "Report",
                    [p.GetNonEmptyText("effectiveDate") ?? string.Empty, p.GetNonEmptyText("performer") ?? string.Empty]);
            case "DocumentReference":
                return (label, p.GetNonEmptyText("title") ?? "Document", [p.GetNonEmptyText("created") ?? string.Empty]);
            case "Provenance":
                return (label, $"Provenance: {p.GetNonEmptyText("activity") ?? "scan"}", [p.GetNonEmptyText("recorded") ?? string.Empty]);
            case "Organization":
                return (label, p.GetNonEmptyText("name") ?? "Lab", []);
            case "Patient":
                return (label, "You", []);
            case "LoincCode":
                return (label, p.GetNonEmptyText("display") ?? p.GetNonEmptyText("code") ?? label,
                    [$"LOINC {Num(p.GetValueOrDefault("code"))}"]);
            case "NcbiTaxon":
                return (label, p.GetNonEmptyText("display") ?? p.GetNonEmptyText("code") ?? label,
                    [$"NCBI {Num(p.GetValueOrDefault("code"))}"]);
            case "ReferenceRange":
            {
                var g = $"{Num(p.GetValueOrDefault("guidelineLow"))} – {Num(p.GetValueOrDefault("guidelineHigh"))} {p.GetNonEmptyText("ucum") ?? string.Empty}";
                var o = $"{Num(p.GetValueOrDefault("optimalLow"))} – {Num(p.GetValueOrDefault("optimalHigh"))}";
                var lines = new List<string>
                {
                    $"Guideline {g}".Trim(),
                    $"Optimal {o}",
                    p.GetNonEmptyText("sex") ?? string.Empty,
                    p.GetNonEmptyText("sourceLabel") ?? string.Empty,
                    p.GetNonEmptyText("validFrom") is { } vf ? $"Valid from {vf}" : string.Empty,
                };
                if (p.GetNonEmptyText("validUntil") is { } vu)
                    lines.Insert(0, $"Superseded on {vu}: {p.GetNonEmptyText("supersededBy") ?? string.Empty}".Trim());
                return (label, $"Range: {p.GetNonEmptyText("analyteKey") ?? Num(p.GetValueOrDefault("loinc"))}", lines);
            }
            case "HealthRisk":
                return (label, p.GetNonEmptyText("name") ?? label, [p.GetNonEmptyText("description") ?? string.Empty]);
            case "RiskScore":
                return (label, p.GetNonEmptyText("name") ?? label, [p.GetNonEmptyText("source") ?? string.Empty]);
            case "Knowledge":
                return (label, "Knowledge layer", [p.GetNonEmptyText("rangesSource") ?? string.Empty]);
            case "Study":
            {
                var cit = p.GetNonEmptyText("citation") ?? string.Empty;
                var paren = cit.IndexOf(" (", StringComparison.Ordinal);
                string name;
                if (paren >= 0)
                {
                    name = cit[..paren];
                }
                else
                {
                    var first = cit.Split(',', 2)[0].Replace(" et al.", string.Empty, StringComparison.Ordinal);
                    name = $"{first} {Num(p.GetValueOrDefault("year"))}".Trim();
                }
                var topics = p.GetStringList("topics");
                var lines = new List<string>
                {
                    p.GetNonEmptyText("title") ?? string.Empty,
                    cit,
                    p.GetNonEmptyText("design") ?? string.Empty,
                    topics.Count == 0 ? string.Empty : "Topics: " + string.Join(", ", topics),
                    p.GetNonEmptyText("pmid") is { } pmid ? $"PubMed {pmid}" : string.Empty,
                };
                lines.AddRange(EvidenceLines(p));
                return (p.GetString("kind") == "guideline" ? "Guideline" : "Study", name, lines);
            }
            case "GuidelineRecommendation":
                return ("Recommendation", RecommendationName(p), RecommendationLines(p));
            case "ClinicalQuestion":
            {
                var reasons = p.GetStringList("reasons");
                var lines = new List<string>
                {
                    p.GetNonEmptyText("title") ?? string.Empty,
                    p.GetNonEmptyText("population") is { } pop ? $"For {pop}" : string.Empty,
                };
                lines.AddRange(reasons.Select(r => $"Other countries shown: {r}"));
                lines.Add(reasons.Count == 0 ? "The German answer stands alone: no reason to look abroad" : string.Empty);
                return ("Question", p.GetNonEmptyText("topic") ?? p.GetNonEmptyText("id") ?? label, lines);
            }
            case "AnamnesisCategory":
            case "AnamnesisProtocol":
            case "Questionnaire":
            {
                return ("Anamnesis protocol", p.GetNonEmptyText("name") ?? p.GetNonEmptyText("title") ?? label,
                    [
                        p.GetNonEmptyText("title") ?? string.Empty,
                        p.GetNonEmptyText("source") ?? string.Empty,
                        p.GetNonEmptyText("why") ?? p.GetNonEmptyText("description") ?? string.Empty,
                        p.GetNonEmptyText("pmid") is { } protoPmid ? $"PubMed {protoPmid}" : string.Empty,
                    ]);
            }
            case "ProtocolItem":
            case "QuestionnaireItem":
            {
                return ("Protocol question", p.GetNonEmptyText("text") ?? p.GetNonEmptyText("linkId") ?? label,
                    [
                        p.GetNonEmptyText("loinc") is { } loinc ? $"LOINC {loinc}" : string.Empty,
                        p.GetNonEmptyText("snomed") is { } snomed ? $"SNOMED CT {snomed}" : string.Empty,
                        "Options: " + string.Join(", ", p.GetStringList("labels")),
                        p.GetNonEmptyText("prefill") is { } itemPre ? $"Prefilled from {itemPre}" : string.Empty,
                    ]);
            }
            case "SnomedCode":
                return ("SNOMED code", p.GetNonEmptyText("display") ?? Num(p.GetValueOrDefault("code")),
                    [$"SNOMED CT {Num(p.GetValueOrDefault("code"))}", p.GetNonEmptyText("semanticTag") ?? string.Empty]);
            case "QuestionnaireResponse":
            {
                var what = p.GetNonEmptyText("protocol") ?? "anamnesis";
                var score = p.GetValueOrDefault("score") is not null ? $"score {Num(p.GetValueOrDefault("score"))}" : string.Empty;
                return ("Your answer", $"Your {what} answers",
                    [p.GetNonEmptyText("authored") ?? string.Empty, score, p.GetNonEmptyText("band") ?? string.Empty, p.GetNonEmptyText("meaning") ?? string.Empty]);
            }
            case "Answer":
            {
                var labels = string.Join(", ", p.GetStringList("labels"));
                var main = string.IsNullOrEmpty(labels) ? (p.GetNonEmptyText("text") ?? string.Empty) : labels;
                return ("Your answer", $"{Num(p.GetValueOrDefault("linkId"))}: {main}",
                    [
                        p.GetNonEmptyText("question") ?? string.Empty,
                        p.GetNonEmptyText("authored") ?? string.Empty,
                        p.GetNonEmptyText("prefilled") is { } ansPre ? $"Prefilled from {ansPre}" : string.Empty,
                    ]);
            }
            case "ScoreResult":
            {
                var shown = JsonHelpers.TryGetNumber(p.GetValueOrDefault("value")) is { } v
                    ? Num(Math.Round(v, 2, MidpointRounding.ToEven))
                    : Num(p.GetValueOrDefault("value"));
                return (label, string.IsNullOrEmpty(shown) ? "Your result" : $"Your result: {shown}",
                    [p.GetNonEmptyText("band") ?? string.Empty, p.GetNonEmptyText("note") ?? string.Empty, p.GetNonEmptyText("computedAt") ?? string.Empty]);
            }
            case "OMOPPerson":
                return (label, "OMOP person", []);
            case "OMOPMeasurement":
            {
                var value = $"{Num(p.GetValueOrDefault("valueAsNumber"))} {p.GetNonEmptyText("unitSourceValue") ?? string.Empty}".Trim();
                return (label, p.GetNonEmptyText("measurementSourceValue") ?? "OMOP measurement",
                    [value, p.GetNonEmptyText("measurementDate") ?? string.Empty]);
            }
            default:
                return (label, label, []);
        }
    }

    public static string RecommendationName(IReadOnlyDictionary<string, object?> p)
    {
        var register = p.GetNonEmptyText("register") ?? p.GetNonEmptyText("guidelineId") ?? "Guideline";
        var number = p.GetNonEmptyText("number") ?? "?";
        if (register.StartsWith("HDIR", StringComparison.Ordinal))
        {
            var parts = number.Split('-');
            if (parts.Length > 2 && !string.IsNullOrEmpty(parts[2]))
                number = parts[2];
            return $"{register} · {number} {p.GetNonEmptyText("grade") ?? string.Empty}".Trim();
        }
        var grade = string.Join(" ", new[] { p.GetNonEmptyText("grade"), p.GetNonEmptyText("strength") }
            .Where(s => !string.IsNullOrEmpty(s)));
        return $"{register} · {number} {grade}".Trim();
    }

    public static List<string> RecommendationLines(IReadOnlyDictionary<string, object?> p)
    {
        var held = p.GetBool("needsReview") == true;
        var direction = p.GetNonEmptyText("direction") switch
        {
            "do" => "Recommends doing it",
            "do not" => "Recommends against it",
            "open" => "Open: it may be done",
            _ => p.GetNonEmptyText("type") == "statement" ? "Statement, no grade" : string.Empty,
        };
        var page = p.GetValueOrDefault("printedPage") ?? p.GetValueOrDefault("page");
        var chapterPage = string.Join(", ", new[]
        {
            p.GetNonEmptyText("section") is { } sec ? $"Chapter {sec}" : null,
            page is not null ? $"page {Num(page)}" : null,
        }.Where(s => !string.IsNullOrEmpty(s)));

        var basis = p.GetNonEmptyText("basis") switch
        {
            "evidence" => "Evidence-based",
            "consensus" => "Expert consensus",
            _ => string.Empty,
        };

        return
        [
            held ? "Held back: a check failed, read it in the guideline" : direction,
            chapterPage,
            basis,
            p.GetNonEmptyText("consensus") is { } cons ? $"Consensus: {cons}" : string.Empty,
            p.GetBool("dissent") == true ? "Other societies dissent: see the guideline" : string.Empty,
            p.GetNonEmptyText("status") ?? string.Empty,
            string.Join(", ", new[]
            {
                p.GetNonEmptyText("guidelineTitle"),
                p.GetNonEmptyText("guidelineVersion") is { } ver ? $"version {ver}" : null,
            }.Where(s => !string.IsNullOrEmpty(s))),
        ];
    }

    public static List<string> EvidenceLines(IReadOnlyDictionary<string, object?> p)
    {
        var lines = new List<string>();
        if (p.GetNonEmptyText("adoptedDate") is { } adopted)
        {
            lines.Add($"{p.GetNonEmptyText("publisher") ?? string.Empty} {p.GetNonEmptyText("guidelineClass") ?? string.Empty}, version {p.GetNonEmptyText("version") ?? string.Empty}".Trim());
            var valid = $"Adopted {adopted}, valid until {p.GetNonEmptyText("validUntil") ?? "?"}";
            if (p.GetNonEmptyText("validity") == "partly-expired")
                valid += $"; parts expired on {p.GetNonEmptyText("earliestValidUntil") ?? string.Empty}";
            lines.Add(valid);
            if (p.GetValueOrDefault("evidenceMedianAge") is not null)
            {
                lines.Add($"Cited evidence: median {Num(p.GetValueOrDefault("evidenceMedianAge"))} years old on adoption, newest from {Num(p.GetValueOrDefault("newestCitedYear"))}, {Num(p.GetValueOrDefault("referencesCount"))} references");
            }
            lines.AddRange(p.GetStringList("currency").Select(c => $"Behind: {c}"));
        }
        if (p.GetNonEmptyText("studyType") is { } st)
        {
            var reg = p.GetNonEmptyText("registryId") is { } rid ? $" ({rid})" : string.Empty;
            var late = p.GetBool("registeredAfterStart") == true ? "; registered after it started" : string.Empty;
            lines.Add($"Study type: {st}{reg}{late}");
        }
        if (p.GetNonEmptyText("publicationStatus") is { } status)
        {
            var head = status == "ok"
                ? "Status: no retraction, correction or concern"
                : $"Status: {status.ToUpperInvariant()}";
            lines.Add($"{head} (PubMed, checked {p.GetNonEmptyText("statusCheckedAt") ?? string.Empty})");
        }
        if (p.GetBool("gatePassed") is { } passed)
        {
            if (!passed)
                lines.Add($"Quality gate: not passed ({string.Join("; ", p.GetStringList("gateReasons"))}), context only");
            else if (p.GetNonEmptyText("gateStatus") == "provisional")
                lines.Add($"Quality gate: form and precision passed, set against a guideline provisionally ({string.Join("; ", p.GetStringList("gateOpen"))})");
            else
                lines.Add("Quality gate: passed, risk of bias judged by a person, may be set against a guideline");

            if (p.GetNonEmptyText("gatePrecision") is { } prec)
                lines.Add($"Precision: {prec}");
        }
        if (p.GetNonEmptyText("appraisalVerdict") is { } verdict)
        {
            lines.Add($"Question: {p.GetNonEmptyText("appraisalQuestion") ?? string.Empty}");
            lines.Add($"Verdict: {verdict}");
            lines.Add($"Certainty: {p.GetNonEmptyText("certainty") ?? string.Empty}");
            lines.Add("Checked by code: " + string.Join("; ", p.GetStringList("appraisalChecked")));
            lines.Add("Left to a person: " + string.Join("; ", p.GetStringList("appraisalOpen")));
            lines.Add($"Appraised {p.GetNonEmptyText("appraisedAt") ?? string.Empty}: {p.GetNonEmptyText("appraisalSource") ?? string.Empty}");
        }
        return lines;
    }

    public static Dictionary<string, object?> Build(
        IReadOnlyList<Dictionary<string, object?>> nodeRows,
        IReadOnlyList<Dictionary<string, object?>> linkRows)
    {
        var byId = new Dictionary<long, Dictionary<string, object?>>();
        foreach (var r in nodeRows)
        {
            if (r.GetLong("id") is { } id)
                byId[id] = new Dictionary<string, object?>(r, StringComparer.Ordinal);
        }

        string LabelOf(long id) => byId.TryGetValue(id, out var r) ? (r.GetString("label") ?? string.Empty) : string.Empty;
        Dictionary<string, object?> PropsOf(long id) =>
            byId.TryGetValue(id, out var r) && r.GetObject("p") is { } p ? p : [];

        void SetProp(long id, string key, object? value)
        {
            if (!byId.TryGetValue(id, out var r)) r = [];
            var p = r.GetObject("p") is { } existing
                ? new Dictionary<string, object?>(existing, StringComparer.Ordinal)
                : [];
            p[key] = value;
            r["p"] = p;
            byId[id] = r;
        }

        var links = linkRows.Select(l => (
            S: l.GetLong("s") ?? -1L,
            T: l.GetLong("t") ?? -1L,
            Type: l.GetString("type") ?? string.Empty,
            P: l.GetObject("p")
        )).ToList();

        // LoincCode borrows the most common Observation name; Observations without own name borrow code's display.
        var nameCounts = new Dictionary<long, List<(string Name, int Count)>>();
        foreach (var l in links)
        {
            if (l.Type != "CODED_BY" || LabelOf(l.S) != "Observation") continue;
            var p = PropsOf(l.S);
            var n = p.GetNonEmptyText("loincDisplay") ?? p.GetNonEmptyText("display");
            if (n is null) continue;
            if (!nameCounts.TryGetValue(l.T, out var list))
            {
                list = [];
                nameCounts[l.T] = list;
            }
            var idx = list.FindIndex(x => x.Name == n);
            if (idx >= 0) list[idx] = (n, list[idx].Count + 1);
            else list.Add((n, 1));
        }

        foreach (var r in nodeRows)
        {
            if (r.GetString("label") != "LoincCode" || r.GetLong("id") is not { } id) continue;
            if (PropsOf(id).GetNonEmptyText("display") is not null) continue;
            if (!nameCounts.TryGetValue(id, out var list) || list.Count == 0) continue;
            var best = list[0];
            foreach (var c in list.Skip(1))
            {
                if (c.Count > best.Count) best = c;
            }
            SetProp(id, "display", best.Name);
        }

        foreach (var l in links)
        {
            if (l.Type != "CODED_BY" || LabelOf(l.S) != "Observation" || LabelOf(l.T) != "LoincCode") continue;
            var o = PropsOf(l.S);
            var c = PropsOf(l.T);
            var own = o.GetNonEmptyText("display") ?? o.GetNonEmptyText("loincDisplay");
            var codeName = c.GetNonEmptyText("display");
            if ((own is null || own == o.GetString("code"))
                && codeName is not null && codeName != c.GetString("code"))
            {
                SetProp(l.S, "display", codeName);
            }
        }

        var markers = new HashSet<long>(
            links.Where(l => l.Type == "MARKER_OF").Select(l => l.S)
                .Concat(links.Where(l => l.Type == "USES").Select(l => l.T)));

        var latest = new Dictionary<long, long>();
        foreach (var l in links)
        {
            if (l.Type != "CODED_BY" || !markers.Contains(l.T)) continue;
            if (LabelOf(l.S) != "Observation") continue;
            var p = PropsOf(l.S);
            if (p.GetString("sourceKind") == "device-weekly-mean" || p.GetNonEmptyText("duplicateOf") is not null)
                continue;
            var date = p.GetString("effectiveDate") ?? string.Empty;
            if (latest.TryGetValue(l.T, out var bestId)
                && string.CompareOrdinal(PropsOf(bestId).GetString("effectiveDate") ?? string.Empty, date) >= 0)
            {
                continue;
            }
            latest[l.T] = l.S;
        }
        var current = new HashSet<long>(latest.Values);

        var reportLab = new Dictionary<long, string?>();
        foreach (var l in links)
        {
            if (l.Type == "HAS_RESULT")
                reportLab[l.T] = PropsOf(l.S).GetString("performer");
        }

        var omopCode = new Dictionary<long, Dictionary<string, object?>>();
        foreach (var l in links)
        {
            if (l.Type == "CODED_BY" && LabelOf(l.S) == "OMOPMeasurement")
                omopCode[l.S] = PropsOf(l.T);
        }

        string? sex = null;
        foreach (var r in nodeRows)
        {
            if (r.GetString("label") != "OMOPPerson" || r.GetLong("id") is not { } pid) continue;
            sex = PropsOf(pid).GetLong("genderConceptId") switch
            {
                8507 => "male",
                8532 => "female",
                _ => null,
            };
        }

        var itemOf = new Dictionary<long, Dictionary<string, object?>>();
        foreach (var l in links)
        {
            if (l.Type == "ANSWERS" && LabelOf(l.T) == "QuestionnaireItem")
                itemOf[l.S] = PropsOf(l.T);
        }

        var nodes = new List<Dictionary<string, object?>>(nodeRows.Count);
        foreach (var r in nodeRows)
        {
            if (r.GetLong("id") is not { } id) continue;
            var lab = r.GetString("label") ?? string.Empty;
            var p = PropsOf(id);
            var (group, name, rawLines) = Describe(lab, p);
            var cleanLines = rawLines.Where(s => !string.IsNullOrEmpty(s)).ToList();

            var node = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["id"] = id,
                ["g"] = group,
                ["n"] = name,
                ["d"] = cleanLines,
            };

            if (lab == "OMOPMeasurement")
            {
                node["dt"] = p.GetString("measurementDate") ?? string.Empty;
                node["val"] = rawLines.FirstOrDefault() ?? string.Empty;
                if (omopCode.TryGetValue(id, out var code)
                    && code.GetNonEmptyText("display") is { } d
                    && d != code.GetString("code"))
                {
                    node["n"] = d;
                }
            }

            if (lab == "Observation" && JsonHelpers.TryGetNumber(p.GetValueOrDefault("valueQuantity")) is { } obsVal)
            {
                node["v"] = p["valueQuantity"];
                node["u"] = p.GetString("unit") ?? string.Empty;
                if (group == "Lab value")
                {
                    node["lab"] = p.GetNonEmptyText("performer") ?? reportLab.GetValueOrDefault(id) ?? string.Empty;
                    if (JsonHelpers.TryGetNumber(p.GetValueOrDefault("referenceLow")) is not null)
                        node["rl"] = p["referenceLow"];
                    if (JsonHelpers.TryGetNumber(p.GetValueOrDefault("referenceHigh")) is not null)
                        node["rh"] = p["referenceHigh"];
                    if (p.GetNonEmptyText("comparator") is { } cmp)
                        node["cmp"] = cmp;
                }
            }

            if (lab == "HealthRisk") node["rid"] = p.GetValueOrDefault("id");
            if (lab == "Answer")
            {
                node["lk"] = p.GetNonEmptyText("linkId") ?? string.Empty;
                node["ctx"] = p.GetNonEmptyText("context") ?? string.Empty;
                node["au"] = p.GetNonEmptyText("authored") ?? string.Empty;
                var codes = new HashSet<string>(p.GetStringList("codes"), StringComparer.Ordinal);
                var explains = itemOf.TryGetValue(id, out var qItem) ? qItem.GetStringList("explains") : [];
                if (explains.Any(codes.Contains))
                    node["ex"] = 1;
            }
            if (lab == "Study")
            {
                node["sid"] = p.GetValueOrDefault("id");
                node["year"] = p.GetValueOrDefault("year");
                node["topics"] = p.GetStringList("topics");
                node["url"] = p.GetValueOrDefault("url");
                node["pubmed"] = p.GetValueOrDefault("pubmedUrl");
                if (p.GetNonEmptyText("publicationStatus") is { } ps) node["ps"] = ps;
                if (p.GetNonEmptyText("validity") is { } gv) node["gv"] = gv;
            }
            if (lab == "ClinicalQuestion") node["qid"] = p.GetNonEmptyText("id");
            if (lab == "GuidelineRecommendation")
            {
                node["url"] = p.GetValueOrDefault("pdfUrl");
                node["gr"] = p.GetValueOrDefault("grade");
                if (p.GetBool("needsReview") == true) node["held"] = 1;
            }
            if (lab == "ReferenceRange")
            {
                var rr = new Dictionary<string, object?>(StringComparer.Ordinal);
                foreach (var (k, f) in new[]
                         {
                             ("gl", "guidelineLow"), ("gh", "guidelineHigh"), ("ol", "optimalLow"),
                             ("oh", "optimalHigh"), ("u", "ucum"), ("sex", "sex"), ("src", "sourceLabel"),
                             ("from", "validFrom"), ("until", "validUntil"), ("y", "sourceYear"),
                             ("by", "supersededBy"),
                         })
                {
                    if (p.TryGetValue(f, out var val) && val is not null)
                        rr[k] = val;
                }
                node["r"] = rr;
            }

            if (markers.Contains(id)) node["mk"] = 1;
            if (current.Contains(id)) node["cur"] = 1;

            if (lab == "Observation")
            {
                node["dt"] = p.GetNonEmptyText("effectiveDate") ?? p.GetNonEmptyText("effectiveStart") ?? string.Empty;
                node["val"] = rawLines.FirstOrDefault() ?? string.Empty;
                if (p.GetNonEmptyText("duplicateOf") is not null) node["dup"] = 1;
                if (group == "Lab value" && JsonHelpers.TryGetNumber(p.GetValueOrDefault("valueQuantity")) is { } v)
                {
                    var lo = JsonHelpers.TryGetNumber(p.GetValueOrDefault("referenceLow"));
                    var hi = JsonHelpers.TryGetNumber(p.GetValueOrDefault("referenceHigh"));
                    // The doctor's letter's rule: a "<0.3" is only judged where the bound settles it.
                    var (judgment, _) = DoctorLetterEngine.EvaluateAgainstRange(v, p.GetNonEmptyText("comparator"), lo, hi);
                    if (judgment is RangeJudgment.BelowLow or RangeJudgment.AboveHigh)
                    {
                        node["out"] = 1;
                        cleanLines.Insert(Math.Min(1, cleanLines.Count), "Outside the lab's range");
                    }
                }
            }
            nodes.Add(node);
        }

        var outLinks = new List<Dictionary<string, object?>>(links.Count);
        foreach (var l in links)
        {
            var o = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["source"] = l.S,
                ["target"] = l.T,
                ["t"] = l.Type,
            };
            if (l.P is not null && l.P.Count > 0)
                o["p"] = l.P;
            outLinks.Add(o);
        }

        return new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["nodes"] = nodes,
            ["links"] = outLinks,
            ["sex"] = sex,
        };
    }

    public static Dictionary<string, object?> BuildProtocolPlan(
        HealthStore store, string today, long? birthYear, string? sex, string language = "en")
    {
        var de = language == "de";
        var answers = new Dictionary<string, Dictionary<string, object?>>(StringComparer.Ordinal);
        foreach (var a in store.QueryObjects(Cypher.ProtocolLatestAnswers))
        {
            if (a.GetString("linkId") is { } lid)
                answers[lid] = a;
        }
        var done = new Dictionary<string, Dictionary<string, object?>>(StringComparer.Ordinal);
        foreach (var r in store.QueryObjects(Cypher.ProtocolResponses))
        {
            if (r.GetString("protocol") is { } pid)
                done[pid] = r;
        }

        static string DayOf(IReadOnlyDictionary<string, object?> a)
        {
            var s = a.GetString("authored") ?? string.Empty;
            return s.Length >= 10 ? s[..10] : s;
        }

        List<string> Codes(string link) =>
            answers.TryGetValue(link, out var a) ? a.GetStringList("codes") : [];

        Dictionary<string, object?>? Said(string link)
        {
            if (!answers.TryGetValue(link, out var a)) return null;
            var rawLabels = a.GetStringList("labels");
            var labels = rawLabels.Count > 0 ? rawLabels : Codes(link);
            var day = DayOf(a);
            if (de)
            {
                var german = GermanTexts.Labels(link, null, Codes(link), labels) ?? labels;
                return new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["text"] = $"Ihre Antwort vom {GermanTexts.Date(day)}: {string.Join(", ", german)}",
                    ["date"] = day,
                };
            }
            return new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["text"] = $"your answer on {day}: {string.Join(", ", labels)}",
                ["date"] = day,
            };
        }

        static Dictionary<string, object?> Out(string code, Dictionary<string, object?>? src) =>
            new(StringComparer.Ordinal)
            {
                ["code"] = code,
                ["text"] = src?.GetValueOrDefault("text"),
                ["observation"] = null,
                ["date"] = src?.GetValueOrDefault("date"),
            };

        var year = today.Length >= 4 && int.TryParse(today[..4], NumberStyles.None, CultureInfo.InvariantCulture, out var yr) ? yr : 0;

        Dictionary<string, object?>? Prefill(string name, Dictionary<string, object?> item)
        {
            var options = new HashSet<string>(
                ProtocolEngine.Options(item).Select(o => o.GetString("code")).Where(c => c is not null).Cast<string>(),
                StringComparer.Ordinal);

            if (name == "age" && birthYear is { } b)
            {
                var age = year - (int)b;
                var code = age < 45 ? "<45" : age < 55 ? "45-54" : age < 65 ? "55-64" : "65+";
                return options.Contains(code)
                    ? Out(code, new Dictionary<string, object?>(StringComparer.Ordinal)
                    {
                        ["text"] = de ? $"Geburtsjahr {b}" : $"year of birth {b}",
                        ["date"] = null,
                    })
                    : null;
            }
            if (name.StartsWith("answer:", StringComparison.Ordinal))
            {
                var link = name[7..];
                var c = Codes(link).FirstOrDefault();
                return c is not null && options.Contains(c) ? Out(c, Said(link)) : null;
            }
            if (name.StartsWith("diet:", StringComparison.Ordinal))
            {
                var d = Codes("diet-pattern").FirstOrDefault();
                var food = name[5..];
                if (d == "vegan" || (d == "vegetarian" && (food == "meat" || food == "fish")))
                    return Out("never", Said("diet-pattern"));
                return null;
            }
            switch (name)
            {
                case "bp_drug":
                {
                    var c = Codes("blood-pressure").FirstOrDefault();
                    if (c is "treated" or "no" or "untreated")
                        return Out(c == "treated" ? "yes" : "no", Said("blood-pressure"));
                    break;
                }
                case "lipid_drug":
                {
                    var c = Codes("lipid-medication").FirstOrDefault();
                    if (c is not null)
                        return Out(c is "statin" or "combination" ? "yes" : "no", Said("lipid-medication"));
                    break;
                }
                case "tobacco":
                    switch (Codes("smoking").FirstOrDefault())
                    {
                        case "never": return Out("never", Said("smoking"));
                        case "current": return Out("current", Said("smoking"));
                        case "former":
                            var q = Codes("tobacco-quit").FirstOrDefault();
                            var mapped = q switch { "<1y" => "quit-recent", "1-5y" => "quit-1y", "5y+" => "quit-5y", _ => null };
                            if (mapped is not null) return Out(mapped, Said("tobacco-quit"));
                            break;
                    }
                    break;
                case "home_smoke":
                    if (Codes("tobacco-home").FirstOrDefault() is { } hs) return Out(hs, Said("tobacco-home"));
                    break;
                case "family_diabetes":
                    if (Codes("family-diabetes").FirstOrDefault() == "yes") return Out("close", Said("family-diabetes"));
                    break;
                case "alcohol_none":
                    if (Codes("alcohol").FirstOrDefault() == "none") return Out("never", Said("alcohol"));
                    break;
                case "wine_week":
                {
                    var c = Codes("alcohol").FirstOrDefault();
                    if (c is "none" or "1-7") return Out("no", Said("alcohol"));
                    break;
                }
            }
            return null;
        }

        var prefillText = ProtocolEngine.Data.GetObject("prefillText") ?? [];
        var evidence = ProtocolEngine.Data.GetObject("evidence") ?? [];
        DateTime.TryParseExact(today, "yyyy-MM-dd", CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var todayDate);
        string AnsweredOn(Dictionary<string, object?> a) =>
            de ? $"Ihre Antwort vom {GermanTexts.Date(DayOf(a))}" : $"your answer on {DayOf(a)}";

        var result = new List<(Dictionary<string, object?> Entry, double Relevance, int Order)>();
        var defs = ProtocolEngine.Definitions;
        for (var order = 0; order < defs.Count; order++)
        {
            var p = defs[order];
            var pid = p.GetString("id") ?? string.Empty;
            var given = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
            var items = new List<Dictionary<string, object?>>();

            foreach (var it in ProtocolEngine.Items(p))
            {
                var link = it.GetString("linkId") ?? string.Empty;
                answers.TryGetValue(link, out var a);
                Dictionary<string, object?>? pre = null;

                if (it.GetString("type") == "month")
                {
                    if (a is not null && a.GetNonEmptyText("text") is { } t)
                    {
                        pre = new Dictionary<string, object?>(StringComparer.Ordinal)
                        {
                            ["code"] = null,
                            ["value"] = t,
                            ["text"] = AnsweredOn(a),
                            ["observation"] = null,
                            ["date"] = DayOf(a),
                        };
                    }
                }
                else if (it.GetString("prefill") is { } pName)
                {
                    pre = Prefill(pName, it);
                }

                if (pre is null && a is not null)
                {
                    var c = a.GetStringList("codes").FirstOrDefault();
                    if (c is not null && ProtocolEngine.Option(it, c) is not null)
                    {
                        pre = new Dictionary<string, object?>(StringComparer.Ordinal)
                        {
                            ["code"] = c,
                            ["text"] = AnsweredOn(a),
                            ["observation"] = null,
                            ["date"] = DayOf(a),
                        };
                    }
                }

                if (pre?.GetNonEmptyText("code") is { } preCode)
                    given[link] = [preCode];

                var item = new Dictionary<string, object?>(StringComparer.Ordinal);
                foreach (var k in new[] { "linkId", "text", "loinc", "snomed", "type", "metric", "enableWhen", "skipIf", "multiple" })
                    item[k] = it.GetValueOrDefault(k);
                item["options"] = it.GetObjects("options");
                item["prefilled"] = pre;
                item["prefillFrom"] = it.GetString("prefill") is { } pf ? prefillText.GetValueOrDefault(pf) : null;

                if (de)
                {
                    item["text"] = GermanTexts.Question(link, pid) ?? item["text"];
                    item["options"] = ProtocolEngine.Options(it).Select(o =>
                    {
                        var copy = new Dictionary<string, object?>(o, StringComparer.Ordinal);
                        if (copy.GetString("code") is { } oc && GermanTexts.Label(link, pid, oc) is { } dl)
                            copy["label"] = dl;
                        return copy;
                    }).ToList();
                    if (it.GetString("prefill") is { } pfKey && GermanTexts.Prefill(pfKey) is { } pfDe)
                        item["prefillFrom"] = pfDe;
                }
                items.Add(item);
            }

            foreach (var item in items)
                item["enabled"] = ProtocolEngine.Enabled(item, given);

            var prefilledCount = items.Count(x => x.GetValueOrDefault("prefilled") is not null);
            var relevance = (double)prefilledCount / Math.Max(1, items.Count);
            if (pid == "tobacco" && !answers.ContainsKey("smoking")) relevance += 1.0;

            done.TryGetValue(pid, out var last);
            if (last?.GetString("authored") is { } authored)
            {
                var dPart = authored.Length >= 10 ? authored[..10] : authored;
                if (DateTime.TryParseExact(dPart, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                        DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var when)
                    && (todayDate - when).TotalDays <= 365.0)
                {
                    relevance -= 10.0;
                }
            }

            var entry = new Dictionary<string, object?>(StringComparer.Ordinal);
            foreach (var k in new[]
                     {
                         "id", "name", "title", "kind", "year", "source", "pmid", "doi", "url", "licence", "loinc", "snomed",
                         "scoreSnomed", "risks", "why", "method", "bands", "cutOff", "flagFrom", "flagBelow", "bandSnomed",
                     })
            {
                entry[k] = p.GetValueOrDefault(k);
            }
            entry["critical"] = p.GetValueOrDefault("critical") ?? new List<string>();
            if (de)
            {
                entry["name"] = GermanTexts.ProtocolName(pid) ?? entry["name"];
                entry["title"] = GermanTexts.ProtocolTitle(pid) ?? entry["title"];
                entry["why"] = GermanTexts.ProtocolWhy(pid) ?? entry["why"];
                entry["critical"] = GermanTexts.ProtocolCritical(pid) ?? entry["critical"];
            }
            entry["evidence"] = p.GetStringList("evidence")
                .Select(eid =>
                {
                    if (evidence.GetObject(eid) is not { } e) return null;
                    var copy = new Dictionary<string, object?>(e, StringComparer.Ordinal) { ["id"] = eid };
                    return copy;
                })
                .Where(e => e is not null)
                .Cast<Dictionary<string, object?>>()
                .ToList();
            entry["forYou"] = new List<string>();
            entry["relevance"] = Math.Round(relevance, 2, MidpointRounding.ToEven);
            entry["items"] = items;
            entry["prefilled"] = prefilledCount;
            entry["score"] = ProtocolEngine.Score(p, given, sex);
            entry["lastAnswered"] = last;
            entry["labs"] = null;
            result.Add((entry, relevance, order));
        }

        var sorted = result
            .OrderByDescending(x => x.Relevance)
            .ThenBy(x => x.Order)
            .Select(x => x.Entry)
            .ToList();

        var snomedMap = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var s in ProtocolEngine.Data.GetObjects("snomed"))
        {
            if (s.GetString("code") is { } c)
            {
                snomedMap[c] = new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["display"] = s.GetValueOrDefault("display") ?? string.Empty,
                    ["tag"] = s.GetValueOrDefault("tag") ?? string.Empty,
                };
            }
        }

        return new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["asOf"] = today,
            ["sex"] = sex,
            ["birthYear"] = birthYear,
            ["category"] = ProtocolEngine.Data.GetValueOrDefault("category") ?? new Dictionary<string, object?>(),
            ["protocols"] = sorted,
            ["treatedLipids"] = new List<object?>(),
            ["snomed"] = snomedMap,
        };
    }

    public static Dictionary<string, object?> Graph3DData(
        HealthStore store, string today, string language = "en")
    {
        var nodes = store.QueryObjects(
            "MATCH (n) RETURN id(n) AS id, labels(n)[0] AS label, properties(n) AS p");
        var links = store.QueryObjects("""
            MATCH (a)-[r]->(b) RETURN id(a) AS s, id(b) AS t, type(r) AS type,
                   CASE WHEN type(r) IN ['RAISES_RISK_OF', 'DISAGREES_WITH', 'AFTER_CUTOFF_OF'] THEN properties(r) END AS p
            """);

        var data = Build(nodes, links);
        var person = store.QueryObjects("MATCH (p:Patient) RETURN p.birthYear AS y, p.gender AS g")
            .FirstOrDefault() ?? [];
        var birth = person.GetLong("y");
        var gender = person.GetNonEmptyText("g");
        var year = today.Length >= 4 && int.TryParse(today[..4], NumberStyles.None, CultureInfo.InvariantCulture, out var y)
            ? y
            : DateTime.UtcNow.Year;

        data["birthYear"] = birth;
        data["age"] = birth is { } b ? (long)(year - b) : null;
        data["gender"] = gender;
        data["region"] = "moderate";
        if (data.GetValueOrDefault("sex") is null) data["sex"] = gender;
        data["protocols"] = BuildProtocolPlan(store, today, birth, gender, language);
        data["anamnesis"] = AnamnesisEngine.BuildPlan(store, today, language);
        data["questions"] = store.QueryObjects(Cypher.GuidelineQuestionsForMe,
            new Dictionary<string, object?> { ["year"] = (long)year });
        data["today"] = today;
        data["lang"] = language;
        return data;
    }

    public static string Graph3DPage(
        HealthStore store, string template, string today, string language = "en")
    {
        var json = JsonHelpers.SerializeJson(Graph3DData(store, today, language))
            .Replace("</", "<\\/", StringComparison.Ordinal);
        return template.Replace("/*DATA*/null", json, StringComparison.Ordinal);
    }
}
