#nullable enable

using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Klarbefund.Windows.HealthGraph;

public sealed record SkippedItem(string? Id, string Reason)
{
    public Dictionary<string, object?> ToJson() => new(StringComparer.Ordinal)
    {
        ["id"] = Id,
        ["reason"] = Reason
    };
}

public sealed record ParsedReport(
    string PatientId,
    string ReportId,
    Dictionary<string, object?> Report,
    Dictionary<string, object?>? Document,
    Dictionary<string, object?>? Provenance,
    List<Dictionary<string, object?>> Observations,
    Dictionary<string, object?> Patient)
{
    public IReadOnlyList<SkippedItem> Unmapped =>
        Observations
            .Where(o => !o.TryGetValue("code", out var c) || c is null)
            .Select(o => new SkippedItem(
                o.GetString("fhirId"),
                o.GetString("unmappedReason") ?? "no LOINC code"))
            .ToList();

    public int HubReady =>
        Observations.Count(o => o.TryGetValue("hubEligible", out var h) && h is true);
}

public static class FhirParser
{
    public const string Loinc = "http://loinc.org";
    public const string Ucum = "http://unitsofmeasure.org";
    public const string NcbiTaxon = "http://www.ncbi.nlm.nih.gov/taxonomy";
    public const string ExtPrefix = "https://ehds.mabu.red/fhir/StructureDefinition/epa-ingest-";
    public const string DataAbsent = "http://hl7.org/fhir/StructureDefinition/data-absent-reason";
    public const string Rendered = "http://hl7.org/fhir/StructureDefinition/rendered-value";
    public const string ObservationCategory = "http://terminology.hl7.org/CodeSystem/observation-category";

    public const string WearableSourceReport = "apple-health-weekly";
    public const string WearableSourceKind = "device-weekly-mean";

    public static readonly IReadOnlyDictionary<string, (string Unit, double Min, double Max)> WearableMetrics =
        new Dictionary<string, (string Unit, double Min, double Max)>(StringComparer.Ordinal)
        {
            ["40443-4"] = ("/min", 20, 250),
            ["80404-7"] = ("ms", 1, 500),
            ["41950-7"] = ("/d", 0, 200_000),
            ["29463-7"] = ("kg", 2, 500),
            ["55411-3"] = ("min/d", 0, 1440),
            ["94122-9"] = ("mL/min/kg", 5, 95),
            ["9279-1"] = ("/min", 3, 70),
            ["59408-5"] = ("%", 50, 100),
            ["41981-2"] = ("kcal/d", 0, 15000),
            ["41982-0"] = ("%", 1, 75),
            ["93832-4"] = ("h/d", 0, 24),
            ["93831-6"] = ("min/d", 0, 1440),
            ["93829-0"] = ("min/d", 0, 1440),
            ["93830-8"] = ("min/d", 0, 1440),
        };

    private static readonly HashSet<string> ValidGenders = new(StringComparer.Ordinal)
    {
        "male", "female", "other", "unknown"
    };

    /// <summary>Read a FHIR Bundle JSON payload; accepts raw Bundle or <c>{"bundle": ...}</c>.</summary>
    public static Dictionary<string, object?> LoadBundle(ReadOnlySpan<byte> data)
    {
        var top = JsonHelpers.ParseObject(data);
        var bundle = top.GetObject("bundle") ?? top;
        if (bundle.GetString("resourceType") != "Bundle")
            throw new HealthGraphException("not a FHIR Bundle");
        return bundle;
    }

    private static object? ExtValue(IReadOnlyDictionary<string, object?> resource, string name)
    {
        foreach (var ext in resource.GetObjects("extension"))
        {
            if (ext.GetString("url") != ExtPrefix + name) continue;
            var key = ext.Keys.OrderBy(k => k, StringComparer.Ordinal).FirstOrDefault(k => k.StartsWith("value", StringComparison.Ordinal));
            if (key is not null)
                return ext[key];
        }
        return null;
    }

    private static Dictionary<string, object?>? Coding(IReadOnlyDictionary<string, object?>? concept, string system)
    {
        if (concept is null) return null;
        return concept.GetObjects("coding")
            .FirstOrDefault(c => c.GetString("system") == system && c.GetNonEmptyText("code") is not null);
    }

    private static string? UnmappedReason(IReadOnlyDictionary<string, object?> code)
    {
        foreach (var ext in code.GetObjects("extension"))
        {
            if (ext.GetString("url") != DataAbsent) continue;
            var nested = ext.GetObject("_valueCode");
            if (nested is not null)
            {
                foreach (var r in nested.GetObjects("extension"))
                {
                    if (r.GetString("url") == Rendered && r.GetString("valueString") is { } s)
                        return s;
                }
            }
            return ext.GetString("valueCode");
        }
        return null;
    }

    private static string ComputeReportId(IReadOnlyDictionary<string, object?> bundle, IReadOnlyDictionary<string, object?> report)
    {
        if (bundle.GetObject("identifier")?.GetNonEmptyText("value") is { } id)
            return id;

        var basis = JsonHelpers.PythonDumps(new object?[]
        {
            report.TryGetValue("effectiveDateTime", out var eff) ? eff : null,
            report.TryGetValue("presentedForm", out var pf) ? pf : null,
            report.TryGetValue("performer", out var perf) ? perf : null,
        });
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(basis));
        return "rpt-" + Convert.ToHexString(hash).ToLowerInvariant()[..12];
    }

    public static ParsedReport ParseBundle(IReadOnlyDictionary<string, object?> bundle, string? reportId = null)
    {
        var byType = new Dictionary<string, List<Dictionary<string, object?>>>(StringComparer.Ordinal);
        foreach (var entry in bundle.GetObjects("entry"))
        {
            var res = entry.GetObject("resource");
            var rt = res?.GetString("resourceType");
            if (res is null || rt is null) continue;
            if (!byType.TryGetValue(rt, out var list))
            {
                list = [];
                byType[rt] = list;
            }
            list.Add(res);
        }

        if (!byType.TryGetValue("Patient", out var patients) || patients.Count != 1 || patients[0].GetString("id") is not { } patientId)
            throw new HealthGraphException("expected exactly one Patient in the bundle");

        var dr = byType.TryGetValue("DiagnosticReport", out var drList) && drList.Count > 0
            ? drList[0]
            : new Dictionary<string, object?>(StringComparer.Ordinal);

        var rid = !string.IsNullOrEmpty(reportId) ? reportId : ComputeReportId(bundle, dr);
        var prefix = $"{patientId}-{rid}";
        var patient = PatientAttributes(patients[0]);
        var performer = dr.GetObjects("performer").Select(p => p.GetNonEmptyText("display")).FirstOrDefault(d => d is not null);

        var drCode = dr.GetObject("code");
        var report = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["resourceId"] = prefix,
            ["reportId"] = rid,
            ["fhirId"] = dr.TryGetValue("id", out var drId) ? drId : null,
            ["status"] = dr.TryGetValue("status", out var drStatus) ? drStatus : null,
            ["code"] = Coding(drCode, Loinc)?.GetValueOrDefault("code"),
            ["title"] = drCode?.GetValueOrDefault("text"),
            ["effectiveDate"] = dr.TryGetValue("effectiveDateTime", out var drEff) ? drEff : null,
            ["issued"] = dr.TryGetValue("issued", out var drIssued) ? drIssued : null,
            ["performer"] = performer,
        };

        Dictionary<string, object?>? document = null;
        if (byType.TryGetValue("DocumentReference", out var docs) && docs.Count > 0)
        {
            var doc = docs[0];
            var att = doc.GetObjects("content").FirstOrDefault()?.GetObject("attachment")
                ?? new Dictionary<string, object?>(StringComparer.Ordinal);
            document = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["resourceId"] = $"{prefix}-doc",
                ["fhirId"] = doc.GetValueOrDefault("id"),
                ["title"] = att.GetNonEmptyText("title") ?? doc.GetString("description"),
                ["created"] = att.GetValueOrDefault("creation"),
            };
        }

        Dictionary<string, object?>? provenance = null;
        if (byType.TryGetValue("Provenance", out var provs) && provs.Count > 0)
        {
            var prov = provs[0];
            provenance = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["resourceId"] = $"{prefix}-prov",
                ["recorded"] = prov.GetValueOrDefault("recorded"),
                ["activity"] = prov.GetObject("activity")?.GetValueOrDefault("text"),
                ["agent"] = prov.GetObjects("agent").FirstOrDefault()?.GetObject("who")?.GetValueOrDefault("display"),
            };
        }

        var observations = new List<Dictionary<string, object?>>();
        var rawObs = byType.TryGetValue("Observation", out var obsList) ? obsList : [];
        for (var offset = 0; offset < rawObs.Count; offset++)
        {
            var o = rawObs[offset];
            var code = o.GetObject("code") ?? new Dictionary<string, object?>(StringComparer.Ordinal);
            var lc = Coding(code, Loinc);
            var q = o.GetObject("valueQuantity") ?? new Dictionary<string, object?>(StringComparer.Ordinal);
            var range = o.GetObjects("referenceRange").FirstOrDefault() ?? new Dictionary<string, object?>(StringComparer.Ordinal);
            var category = Coding(o.GetObjects("category").FirstOrDefault(), ObservationCategory);

            Dictionary<string, object?>? taxon = null;
            foreach (var comp in o.GetObjects("component"))
            {
                taxon = Coding(comp.GetObject("valueCodeableConcept"), NcbiTaxon) ?? taxon;
            }

            var valNum = q.TryGetValue("value", out var rawVal) ? rawVal : null;
            var hasNumber = JsonHelpers.TryGetNumber(valNum) is not null;
            var unit = q.GetNonEmptyText("code") ?? q.GetNonEmptyText("unit");
            var ucum = !q.TryGetValue("system", out var sysObj) || sysObj is null || Equals(sysObj, Ucum);
            var status = o.GetString("status");
            var effective = o.GetNonEmptyText("effectiveDateTime");

            var row = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["resourceId"] = $"{prefix}-{offset + 1}",
                ["fhirId"] = o.GetValueOrDefault("id"),
                ["code"] = lc?.GetValueOrDefault("code"),
                ["loincDisplay"] = lc?.GetValueOrDefault("display"),
                ["display"] = code.GetNonEmptyText("text") ?? lc?.GetNonEmptyText("display") ?? "Unknown",
                ["valueQuantity"] = valNum,
                ["comparator"] = q.GetValueOrDefault("comparator"),
                ["unit"] = unit,
                ["ucum"] = ucum,
                ["referenceLow"] = range.GetObject("low")?.GetValueOrDefault("value"),
                ["referenceHigh"] = range.GetObject("high")?.GetValueOrDefault("value"),
                ["referenceText"] = range.GetValueOrDefault("text"),
                ["effectiveDate"] = o.GetValueOrDefault("effectiveDateTime"),
                ["category"] = category?.GetString("code") ?? "laboratory",
                ["status"] = status,
                ["sourceKind"] = ExtValue(o, "source-kind"),
                ["sourceLine"] = ExtValue(o, "source-line"),
                ["ocrConfidence"] = ExtValue(o, "ocr-confidence"),
                ["verifiedByPatientAt"] = ExtValue(o, "verified-by-patient"),
                ["originalReading"] = ExtValue(o, "original-reading"),
                ["unmappedReason"] = lc is null ? UnmappedReason(code) : null,
                ["performer"] = performer,
                ["taxonCode"] = taxon?.GetValueOrDefault("code"),
                ["taxonDisplay"] = taxon?.GetValueOrDefault("display"),
                ["hubEligible"] = status == "preliminary" && lc?.GetNonEmptyText("code") is not null
                    && hasNumber && unit is not null && ucum && effective is not null,
            };
            observations.Add(row);
        }

        return new ParsedReport(patientId, rid, report, document, provenance, CollapseRepeats(observations), patient);
    }

    public static Dictionary<string, object?> PatientAttributes(IReadOnlyDictionary<string, object?> patient)
    {
        var attrs = new Dictionary<string, object?>(StringComparer.Ordinal);
        if (patient.GetString("birthDate") is { Length: >= 4 } date
            && int.TryParse(date[..4], NumberStyles.None, CultureInfo.InvariantCulture, out var year)
            && year is >= 1900 and <= 2100)
        {
            attrs["birthYear"] = (long)year;
        }
        if (patient.GetString("gender") is { } gender && ValidGenders.Contains(gender))
            attrs["gender"] = gender;
        return attrs;
    }

    public static List<Dictionary<string, object?>> CollapseRepeats(List<Dictionary<string, object?>> rows)
    {
        var kept = new List<Dictionary<string, object?>>();
        var seen = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var row in rows)
        {
            if (row.TryGetValue("valueQuantity", out var v) && JsonHelpers.TryGetNumber(v) is not null)
                Fold(row, kept, seen);
            else
                kept.Add(row);
        }
        return kept;
    }

    private static void Fold(
        Dictionary<string, object?> row,
        List<Dictionary<string, object?>> kept,
        Dictionary<string, int> seen)
    {
        string[] fields = ["display", "code", "taxonCode", "valueQuantity", "comparator", "unit", "effectiveDate"];
        var key = string.Join('\x1f', fields.Select(f =>
            row.TryGetValue(f, out var v) ? JsonHelpers.ToPlainString(v) : string.Empty));
        if (seen.TryGetValue(key, out var index))
        {
            var prev = kept[index].TryGetValue("repeatedOnReport", out var r) && r is long l ? l : 1L;
            kept[index]["repeatedOnReport"] = prev + 1L;
        }
        else
        {
            seen[key] = kept.Count;
            kept.Add(row);
        }
    }

    public static (List<Dictionary<string, object?>> Rows, List<SkippedItem> Skipped) ParseWearables(
        IReadOnlyDictionary<string, object?> bundle, string patientId)
    {
        var rows = new List<Dictionary<string, object?>>();
        var skipped = new List<SkippedItem>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        var entries = bundle.GetObjects("entry");
        for (var offset = 0; offset < entries.Count; offset++)
        {
            var o = entries[offset].GetObject("resource") ?? new Dictionary<string, object?>(StringComparer.Ordinal);
            if (o.GetString("resourceType") != "Observation") continue;
            var rid = o.GetNonEmptyText("id") ?? $"#{offset + 1}";

            if (o.GetString("status") != "final")
            {
                skipped.Add(new SkippedItem(rid, "a device value is sent as final"));
                continue;
            }
            var lc = Coding(o.GetObject("code"), Loinc);
            var code = lc?.GetString("code");
            if (code is null || !WearableMetrics.TryGetValue(code, out var metric))
            {
                skipped.Add(new SkippedItem(rid, "not a device metric Klarbefund sends"));
                continue;
            }
            var q = o.GetObject("valueQuantity") ?? new Dictionary<string, object?>(StringComparer.Ordinal);
            var rawVal = q.TryGetValue("value", out var vObj) ? vObj : null;
            var num = JsonHelpers.TryGetNumber(rawVal);
            if (num is null || q.GetString("system") != Ucum || q.GetString("code") != metric.Unit)
            {
                skipped.Add(new SkippedItem(rid, $"a number in {metric.Unit} (UCUM) is required"));
                continue;
            }
            if (num.Value < metric.Min || num.Value > metric.Max)
            {
                skipped.Add(new SkippedItem(rid, "the value is not plausible"));
                continue;
            }
            var period = o.GetObject("effectivePeriod") ?? new Dictionary<string, object?>(StringComparer.Ordinal);
            var start = period.GetNonEmptyText("start");
            var end = period.GetNonEmptyText("end");
            if (start is null || end is null || string.CompareOrdinal(end, start) < 0)
            {
                skipped.Add(new SkippedItem(rid, "a week (effectivePeriod start and end) is required"));
                continue;
            }
            var dayPrefix = start.Length >= 10 ? start[..10] : start;
            var key = $"{code}-{dayPrefix}";
            if (!seen.Add(key))
            {
                skipped.Add(new SkippedItem(rid, "the same metric and week twice"));
                continue;
            }
            var category = Coding(o.GetObjects("category").FirstOrDefault(), ObservationCategory);
            rows.Add(new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["resourceId"] = $"{patientId}-wear-{key}",
                ["fhirId"] = o.GetValueOrDefault("id"),
                ["code"] = code,
                ["loincDisplay"] = lc?.GetValueOrDefault("display"),
                ["display"] = o.GetObject("code")?.GetNonEmptyText("text") ?? lc?.GetString("display"),
                ["valueQuantity"] = rawVal,
                ["unit"] = metric.Unit,
                ["effectiveStart"] = start,
                ["effectiveDate"] = end,
                ["category"] = category?.GetString("code") ?? "vital-signs",
                ["status"] = "final",
                ["sourceKind"] = WearableSourceKind,
                ["performer"] = o.GetObject("device")?.GetValueOrDefault("display"),
                ["note"] = o.GetObjects("note").FirstOrDefault()?.GetValueOrDefault("text"),
                ["hubEligible"] = true,
            });
        }
        return (rows, skipped);
    }
}
