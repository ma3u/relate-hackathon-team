#nullable enable

using Relate.Net;

namespace Klarbefund.Windows.HealthGraph;

/// <summary>
/// Embedded Neo4j Relate store (<c>.rl</c> file) matching <c>health_graph/store.py</c>
/// and <c>swift/Sources/HealthGraph/Store.swift</c>.
/// </summary>
public sealed class HealthStore : IDisposable
{
    static HealthStore()
    {
        Environment.SetEnvironmentVariable("RELATE_TELEMETRY", "0");
        Environment.SetEnvironmentVariable("DO_NOT_TRACK", "1");
    }

    /// <summary>The sealed graph sits next to the store as <c>health.rl.sealed</c> (Seal, AppPaths).</summary>
    public const string SealedSuffix = ".sealed";

    public RelateDatabase Database { get; }
    public RelateConnection Connection { get; }

    public HealthStore(string path, bool readOnly = false)
    {
        var full = Path.GetFullPath(path);
        if (readOnly && !File.Exists(full) && !Directory.Exists(full))
            throw new FileNotFoundException("Relate store does not exist for read-only open.", full);

        Database = readOnly ? RelateDatabase.OpenReadOnly(full) : RelateDatabase.Open(full);
        Connection = Database.Connect();
    }

    /// <summary>
    /// Opens the store to write to it, but never makes a new one next to a sealed graph: Relate would
    /// create an empty <c>health.rl</c>, and the next unlock would take that newer file for a crash
    /// leftover. Where no sealed graph exists (the first import), the store is created as before.
    /// </summary>
    public static HealthStore OpenForWriting(string path)
    {
        var full = Path.GetFullPath(path);
        if (!File.Exists(full) && !Directory.Exists(full) && File.Exists(full + SealedSuffix))
            throw new InvalidOperationException("the health graph is sealed; open Klarbefund to write to it");
        return new HealthStore(full);
    }

    /// <summary>
    /// Whether <paramref name="path"/> holds a health graph worth keeping: a store Relate opens that carries
    /// the knowledge layer every Klarbefund start and every import writes. An empty file, a file Relate
    /// cannot open, or a store without that layer (one a late writer created after sealing) does not.
    /// </summary>
    public static bool HoldsHealthGraph(string path)
    {
        try
        {
            var full = Path.GetFullPath(path);
            if (!File.Exists(full) || new FileInfo(full).Length == 0)
                return false;
            using var store = new HealthStore(full, readOnly: true);
            var res = store.Connection.Query("MATCH (k:Knowledge {id: 'health-graph'}) RETURN count(k) AS n");
            return res.Count > 0 && JsonHelpers.TryGetNumber(res[0]["n"]) is { } n && n > 0;
        }
        catch
        {
            return false;
        }
    }

    public static List<string> Statements(string script)
    {
        var lines = script.Replace("\r\n", "\n").Split('\n')
            .Where(l => !l.TrimStart().StartsWith("//", StringComparison.Ordinal));
        var joined = string.Join('\n', lines);
        return joined.Split(';')
            .Select(s => s.Trim())
            .Where(s => s.Length > 0)
            .ToList();
    }

    public void InitSchema()
    {
        foreach (var statement in Statements(Cypher.Schema))
            Connection.Query(statement);
    }

    public int ImportReport(ParsedReport parsed)
    {
        using var tx = Connection.BeginTransaction();
        tx.Query(Cypher.DeleteReport, new Dictionary<string, object?> { ["reportId"] = parsed.ReportId });
        tx.Query(Cypher.UpsertReport, new Dictionary<string, object?>
        {
            ["patientId"] = parsed.PatientId,
            ["patient"] = parsed.Patient,
            ["report"] = parsed.Report,
            ["document"] = parsed.Document,
            ["provenance"] = parsed.Provenance,
        });
        var stored = tx.Query(Cypher.UpsertObservations, new Dictionary<string, object?>
        {
            ["patientId"] = parsed.PatientId,
            ["reportId"] = parsed.ReportId,
            ["reportResourceId"] = parsed.Report["resourceId"],
            ["rows"] = parsed.Observations,
        });
        tx.Query(Cypher.UnlinkSameMeasurements);
        tx.Query(Cypher.LinkSameMeasurements);
        tx.Commit();
        return stored.Count > 0 ? Convert.ToInt32(stored[0]["stored"]) : 0;
    }

    public int LinkSameMeasurements()
    {
        Connection.Query(Cypher.UnlinkSameMeasurements);
        var linked = Connection.Query(Cypher.LinkSameMeasurements);
        return linked.Count > 0 ? Convert.ToInt32(linked[0]["duplicates"]) : 0;
    }

    /// <summary>
    /// Replaces the patient's Apple Health weekly means (same rule as the Hub). Without a single value it
    /// keeps the ones it has: iPhone builds before 37 send an empty bundle when Apple Health gives them nothing.
    /// </summary>
    public int ImportWearables(string patientId, IReadOnlyList<Dictionary<string, object?>> rows)
    {
        if (rows.Count == 0) return 0;
        using var tx = Connection.BeginTransaction();
        var baseParams = new Dictionary<string, object?>
        {
            ["patientId"] = patientId,
            ["source"] = FhirParser.WearableSourceReport,
        };
        tx.Query(Cypher.ReplaceWearables, baseParams);
        var upsert = new Dictionary<string, object?>(baseParams)
        {
            ["rows"] = rows
        };
        var res = tx.Query(Cypher.UpsertWearables, upsert);
        var stored = res.Count > 0 ? Convert.ToInt32(res[0]["stored"]) : 0;
        tx.Commit();
        return stored;
    }

    public string SinglePatient(string fallback = "meinbefund-local")
    {
        var res = Connection.Query("MATCH (p:Patient) RETURN p.id AS id");
        if (res.Count == 1 && res[0]["id"] is string id && !string.IsNullOrEmpty(id))
            return id;
        return fallback;
    }

    public Dictionary<string, int> OmopTransform()
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var statement in Statements(Cypher.Omop))
        {
            var res = Connection.Query(statement);
            if (res.Count == 0) continue;
            foreach (var col in res.Columns)
            {
                var val = res[0][col];
                if (JsonHelpers.TryGetNumber(val) is { } n)
                    counts[col] = (int)n;
            }
        }
        return counts;
    }

    public (int Stored, ParsedReport Parsed) ReceiveReport(
        IReadOnlyDictionary<string, object?> bundle, string? reportId = null)
    {
        var parsed = FhirParser.ParseBundle(bundle, reportId);
        var stored = ImportReport(parsed);
        OmopTransform();
        return (stored, parsed);
    }

    public (int Stored, IReadOnlyList<SkippedItem> Skipped) ReceiveWearables(
        IReadOnlyDictionary<string, object?> bundle)
    {
        var patient = SinglePatient();
        var (rows, skipped) = FhirParser.ParseWearables(bundle, patient);
        var stored = ImportWearables(patient, rows);
        OmopTransform();
        return (stored, skipped);
    }

    public Dictionary<string, int> SeedKnowledge(bool force = false)
    {
        var check = Connection.Query("MATCH (k:Knowledge {id: 'health-graph'}) RETURN k.fingerprint AS f");
        var current = check.Count > 0 ? JsonHelpers.ToPlainString(check[0]["f"]) : null;
        if (current == KnowledgeData.Fingerprint && !force)
            return [];

        var data = JsonHelpers.ParseObject(KnowledgeData.Json);
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        (string CypherStmt, string Key)[] steps =
        [
            (Cypher.SeedRisks, "risks"),
            (Cypher.SeedScores, "scores"),
            (Cypher.SeedMarkers, "markers"),
            (Cypher.SeedPruneRanges, "rangeIds"),
            (Cypher.SeedRanges, "ranges"),
            (Cypher.SeedRangeSources, "rangeSources"),
            (Cypher.SeedStudies, "studies"),
            (Cypher.SeedStudyCitations, "citations"),
            (Cypher.SeedStudyMarkers, "examines"),
            (Cypher.SeedStudyScores, "informs"),
            (Cypher.SeedRiskLinks, "links"),
            (Cypher.SeedStudyRisks, "about"),
            (Cypher.SeedStudyAfterCutoff, "afterCutoff"),
            (Cypher.SeedStudyDisagrees, "disagrees"),
            (Cypher.SeedQuestions, "questions"),
            (Cypher.SeedStudyQuestions, "bearsOn"),
        ];
        foreach (var (stmt, key) in steps)
        {
            var res = Connection.Query(stmt, new Dictionary<string, object?> { [key] = data[key] });
            if (res.Count == 0) continue;
            foreach (var col in res.Columns)
            {
                if (JsonHelpers.TryGetNumber(res[0][col]) is { } n)
                    counts[col] = (int)n;
            }
        }
        Connection.Query(Cypher.SeedVersion, new Dictionary<string, object?>
        {
            ["fingerprint"] = KnowledgeData.Fingerprint,
            ["rangesSource"] = KnowledgeData.RangesSource,
        });
        return counts;
    }

    public Dictionary<string, int> SeedProtocols(bool force = false)
    {
        var data = JsonHelpers.ParseObject(ProtocolData.Json);
        var category = data.GetObject("category") ?? new Dictionary<string, object?>(StringComparer.Ordinal);
        var check = Connection.Query(
            "MATCH (c:AnamnesisCategory {id: $id}) RETURN c.version AS v",
            new Dictionary<string, object?> { ["id"] = category.GetValueOrDefault("id") });
        var current = check.Count > 0 ? JsonHelpers.ToPlainString(check[0]["v"]) : null;
        if (current == ProtocolData.Version && !force)
            return [];

        var rows = data.GetObjects("rows");
        var itemRows = rows.SelectMany(r => r.GetObjects("items")).ToList();

        using var tx = Connection.BeginTransaction();
        var codes = tx.Query(Cypher.ProtocolSeedCategory, new Dictionary<string, object?>
        {
            ["category"] = category,
            ["snomed"] = data["snomed"],
            ["version"] = ProtocolData.Version,
        });
        var links = tx.Query(Cypher.ProtocolSeedProtocols, new Dictionary<string, object?>
        {
            ["categoryId"] = category.GetValueOrDefault("id"),
            ["protocols"] = rows,
        });
        tx.Query(Cypher.ProtocolSeedLoinc, new Dictionary<string, object?> { ["protocols"] = rows });
        tx.Query(Cypher.ProtocolSeedSnomed, new Dictionary<string, object?> { ["protocols"] = rows });
        var answerCodes = tx.Query(Cypher.ProtocolSeedItems, new Dictionary<string, object?> { ["protocols"] = rows });
        tx.Query(Cypher.ProtocolSeedItemLoinc, new Dictionary<string, object?>
        {
            ["items"] = itemRows.Where(i => i.GetNonEmptyText("loinc") is not null).ToList(),
        });
        tx.Query(Cypher.ProtocolSeedItemSnomed, new Dictionary<string, object?>
        {
            ["items"] = itemRows.Where(i => i.GetNonEmptyText("snomed") is not null).ToList(),
        });
        tx.Commit();

        return new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["protocols"] = rows.Count,
            ["items"] = itemRows.Count,
            ["snomedCodes"] = codes.Count > 0 ? Convert.ToInt32(codes[0]["codes"]) : 0,
            ["riskLinks"] = links.Count > 0 ? Convert.ToInt32(links[0]["links"]) : 0,
            ["answerCodes"] = answerCodes.Count > 0 ? Convert.ToInt32(answerCodes[0]["links"]) : 0,
        };
    }

    public List<Dictionary<string, string>> QuestionsForMe(int year) =>
        RowsRaw(Cypher.GuidelineQuestionsForMe, new Dictionary<string, object?> { ["year"] = (long)year });

    public List<Dictionary<string, object?>> Run(
        string queryName, IReadOnlyDictionary<string, object?>? parameters = null)
    {
        if (!Queries.All.TryGetValue(queryName, out var query))
            throw new HealthGraphException($"unknown query {queryName}");
        var res = parameters is null ? Connection.Query(query.Cypher) : Connection.Query(query.Cypher, parameters);
        return Materialize(res);
    }

    public List<Dictionary<string, string>> Rows(
        string queryName, IReadOnlyDictionary<string, object?>? parameters = null) =>
        Run(queryName, parameters)
            .Select(r => r.ToDictionary(kv => kv.Key, kv => JsonHelpers.ToPlainString(kv.Value), StringComparer.Ordinal))
            .ToList();

    public List<Dictionary<string, string>> RowsRaw(
        string cypher, IReadOnlyDictionary<string, object?>? parameters = null)
    {
        var res = parameters is null ? Connection.Query(cypher) : Connection.Query(cypher, parameters);
        return Materialize(res)
            .Select(r => r.ToDictionary(kv => kv.Key, kv => JsonHelpers.ToPlainString(kv.Value), StringComparer.Ordinal))
            .ToList();
    }

    public List<Dictionary<string, object?>> QueryObjects(
        string cypher, IReadOnlyDictionary<string, object?>? parameters = null)
    {
        var res = parameters is null ? Connection.Query(cypher) : Connection.Query(cypher, parameters);
        return Materialize(res);
    }

    public int Count(string label)
    {
        if (!label.All(c => char.IsLetterOrDigit(c) || c == '_'))
            throw new HealthGraphException("invalid label identifier");
        var res = Connection.Query($"MATCH (n:{label}) RETURN count(n) AS n");
        return res.Count > 0 ? Convert.ToInt32(res[0]["n"]) : 0;
    }

    private static List<Dictionary<string, object?>> Materialize(QueryResult result)
    {
        var rows = new List<Dictionary<string, object?>>(result.Count);
        foreach (var rec in result)
        {
            var dict = new Dictionary<string, object?>(StringComparer.Ordinal);
            foreach (var col in result.Columns)
                dict[col] = JsonHelpers.NormalizeValue(rec[col]);
            rows.Add(dict);
        }
        return rows;
    }

    public void Dispose()
    {
        Connection.Dispose();
        Database.Dispose();
    }
}
