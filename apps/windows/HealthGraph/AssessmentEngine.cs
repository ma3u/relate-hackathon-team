#nullable enable

using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Klarbefund.Windows.HealthGraph;

public sealed record ValidatedAssessment(
    string Title,
    string Summary,
    IReadOnlyList<string> Protocols,
    IReadOnlyList<Dictionary<string, object?>> Findings);

/// <summary>
/// Validates and stores structured clinical reading assessments in Relate, matching
/// <c>health_graph/assessment.py</c> and <c>swift/Sources/HealthGraph/Assessment.swift</c>.
/// An assessment records what the data shows and what to discuss with a doctor — never a diagnosis.
/// </summary>
public static class Assessments
{
    public static ValidatedAssessment Validate(
        IReadOnlyDictionary<string, object?> assessment,
        IReadOnlySet<string>? riskIds = null)
    {
        ArgumentNullException.ThrowIfNull(assessment);

        var title = (assessment.GetNonEmptyText("title") ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(title) || title.Length > AssessmentRules.MaxTitle)
            throw new HealthGraphException($"title: 1 to {AssessmentRules.MaxTitle} characters");

        var summary = (JsonHelpers.ToPlainString(assessment.GetValueOrDefault("summary"))).Trim();
        if (summary.Length > AssessmentRules.MaxSummary)
            throw new HealthGraphException($"summary: at most {AssessmentRules.MaxSummary} characters");
        // Raw values: trimming would hide some invisible characters from the check.
        UntrustedText.Check(assessment.GetString("title") ?? string.Empty, "title", AssessmentRules.MaxTitle);
        UntrustedText.Check(JsonHelpers.ToPlainString(assessment.GetValueOrDefault("summary")), "summary", AssessmentRules.MaxSummary);

        var rawFindings = assessment.GetValueOrDefault("findings");
        if (rawFindings is not IReadOnlyList<object?> findingsList
            || findingsList.Count < 1
            || findingsList.Count > AssessmentRules.MaxFindings)
        {
            throw new HealthGraphException($"findings: a list of 1 to {AssessmentRules.MaxFindings}");
        }

        var protocols = new List<string>();
        var rawProtocols = assessment.GetValueOrDefault("protocols");
        if (rawProtocols is not null)
        {
            if (rawProtocols is string || rawProtocols is not IReadOnlyList<object?> protoList)
                throw new HealthGraphException("protocols: a list of protocol ids");

            var seenProto = new HashSet<string>(StringComparer.Ordinal);
            foreach (var p in protoList)
            {
                if (p is not string ps || string.IsNullOrWhiteSpace(ps))
                    throw new HealthGraphException("protocols: a list of protocol ids");
                if (seenProto.Add(ps))
                    protocols.Add(ps);
            }
        }

        var validatedFindings = new List<Dictionary<string, object?>>(findingsList.Count);
        for (var i = 0; i < findingsList.Count; i++)
        {
            var order = i + 1;
            if (findingsList[i] is not IReadOnlyDictionary<string, object?> f)
                throw new HealthGraphException($"finding {order}: an object");

            var kind = f.GetString("kind") ?? string.Empty;
            if (!AssessmentRules.Kinds.ContainsKey(kind))
                throw new HealthGraphException(
                    $"finding {order}: kind '{kind}' not among [{string.Join(", ", AssessmentRules.KindOrder)}]");

            var severity = f.GetNonEmptyText("severity") ?? "info";
            if (!AssessmentRules.Severities.Contains(severity, StringComparer.Ordinal))
                throw new HealthGraphException(
                    $"finding {order}: severity '{severity}' not among [{string.Join(", ", AssessmentRules.Severities)}]");

            var fTitle = (f.GetNonEmptyText("title") ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(fTitle) || fTitle.Length > AssessmentRules.MaxTitle)
                throw new HealthGraphException($"finding {order}: title of 1 to {AssessmentRules.MaxTitle} characters");

            var fText = JsonHelpers.ToPlainString(f.GetValueOrDefault("text")).Trim();
            if (fText.Length > AssessmentRules.MaxText)
                throw new HealthGraphException($"finding {order}: text of at most {AssessmentRules.MaxText} characters");
            UntrustedText.Check(f.GetString("title") ?? string.Empty, $"finding {order}: title", AssessmentRules.MaxTitle);
            UntrustedText.Check(JsonHelpers.ToPlainString(f.GetValueOrDefault("text")), $"finding {order}: text", AssessmentRules.MaxText);

            var observations = ReadStringIds(f.GetValueOrDefault("observations"), order, "observations", "Observation resourceIds");
            var risks = ReadStringIds(f.GetValueOrDefault("risks"), order, "risks", "health risk ids");

            if (riskIds is { Count: > 0 })
            {
                var unknown = risks.Where(r => !riskIds.Contains(r)).ToList();
                if (unknown.Count > 0)
                {
                    var known = string.Join(", ", riskIds.OrderBy(x => x, StringComparer.Ordinal));
                    throw new HealthGraphException(
                        $"finding {order}: unknown risks [{string.Join(", ", unknown)}]; known: [{known}]");
                }
            }

            validatedFindings.Add(new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["order"] = order,
                ["kind"] = kind,
                ["severity"] = severity,
                ["title"] = fTitle,
                ["text"] = fText,
                ["observations"] = observations,
                ["risks"] = risks,
            });
        }

        return new ValidatedAssessment(title, summary, protocols, validatedFindings);
    }

    private static List<string> ReadStringIds(object? raw, int order, string fieldName, string typeLabel)
    {
        if (raw is null)
            return [];
        if (raw is string || raw is not IReadOnlyList<object?> list)
            throw new HealthGraphException($"finding {order}: {fieldName} are {typeLabel} (strings)");

        var outList = new List<string>(list.Count);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in list)
        {
            if (item is not string s || string.IsNullOrWhiteSpace(s))
                throw new HealthGraphException($"finding {order}: {fieldName} are {typeLabel} (strings)");
            if (seen.Add(s))
                outList.Add(s);
        }
        return outList;
    }

    public static HashSet<string> ReadKnownRiskIds(HealthStore store)
    {
        var rows = store.QueryObjects("MATCH (h:HealthRisk) RETURN h.id AS id");
        var set = new HashSet<string>(StringComparer.Ordinal);
        foreach (var r in rows)
        {
            if (r.GetNonEmptyText("id") is { } id)
                set.Add(id);
        }
        return set;
    }

    public static Dictionary<string, object?> Store(
        HealthStore store,
        IReadOnlyDictionary<string, object?> assessment,
        string source = "claude",
        string? authored = null)
    {
        var riskIds = ReadKnownRiskIds(store);
        var validated = Validate(assessment, riskIds.Count > 0 ? riskIds : null);
        var patientId = store.SinglePatient();
        var timestamp = authored ?? DateTimeOffset.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);

        var digestBytes = SHA256.HashData(Encoding.UTF8.GetBytes($"{patientId}|{timestamp}|{validated.Title}"));
        var digest = Convert.ToHexString(digestBytes).ToLowerInvariant()[..12];
        var assessmentId = $"{patientId}|assessment|{timestamp}|{digest}";

        var findingRows = validated.Findings.ToList();
        var protocolList = validated.Protocols.ToList();

        using var tx = store.Connection.BeginTransaction();
        var found = tx.Query(Cypher.AssessmentStore, new Dictionary<string, object?>
        {
            ["patientId"] = patientId,
            ["assessmentId"] = assessmentId,
            ["authored"] = timestamp,
            ["source"] = source,
            ["title"] = validated.Title,
            ["summary"] = validated.Summary,
            ["findings"] = findingRows,
        });
        var storedCount = found.Count > 0 ? Convert.ToInt32(found[0]["findings"], CultureInfo.InvariantCulture) : 0;
        if (storedCount == 0)
            throw new HealthGraphException($"no person '{patientId}' in the graph");

        var about = tx.Query(Cypher.AssessmentStoreAbout, new Dictionary<string, object?>
        {
            ["assessmentId"] = assessmentId,
            ["findings"] = findingRows,
        });
        var risks = tx.Query(Cypher.AssessmentStoreRisks, new Dictionary<string, object?>
        {
            ["assessmentId"] = assessmentId,
            ["findings"] = findingRows,
        });
        var basedOn = tx.Query(Cypher.AssessmentStoreBasedOn, new Dictionary<string, object?>
        {
            ["assessmentId"] = assessmentId,
            ["protocols"] = protocolList,
        });
        tx.Commit();

        var askedObs = validated.Findings.Sum(f => f.GetStringList("observations").Count);
        var linkedObs = about.Count > 0 ? Convert.ToInt32(about[0]["links"], CultureInfo.InvariantCulture) : 0;
        var riskLinks = risks.Count > 0 ? Convert.ToInt32(risks[0]["links"], CultureInfo.InvariantCulture) : 0;
        var basedLinks = basedOn.Count > 0 ? Convert.ToInt32(basedOn[0]["links"], CultureInfo.InvariantCulture) : 0;

        return new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["id"] = assessmentId,
            ["findings"] = validated.Findings.Count,
            ["observations"] = linkedObs,
            ["unlinkedObservations"] = askedObs - linkedObs,
            ["risks"] = riskLinks,
            ["basedOn"] = basedLinks,
        };
    }

    public static List<Dictionary<string, object?>> List(HealthStore store)
    {
        var byId = new Dictionary<string, Dictionary<string, object?>>(StringComparer.Ordinal);
        var orderList = new List<string>();
        foreach (var r in store.QueryObjects(Cypher.AssessmentList))
        {
            var id = r.GetNonEmptyText("id");
            if (id is null) continue;
            if (!byId.TryGetValue(id, out var entry))
            {
                entry = new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["id"] = id,
                    ["authored"] = r.GetValueOrDefault("authored"),
                    ["title"] = r.GetValueOrDefault("title"),
                    ["summary"] = r.GetValueOrDefault("summary"),
                    ["findings"] = new List<Dictionary<string, object?>>(),
                };
                byId[id] = entry;
                orderList.Add(id);
            }

            if (entry["findings"] is List<Dictionary<string, object?>> list)
            {
                list.Add(new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["order"] = r.GetValueOrDefault("order"),
                    ["kind"] = r.GetValueOrDefault("kind"),
                    ["severity"] = r.GetValueOrDefault("severity"),
                    ["title"] = r.GetValueOrDefault("finding"),
                    ["text"] = r.GetValueOrDefault("text"),
                    ["observations"] = r.GetStringList("observations"),
                    ["risks"] = r.GetStringList("risks"),
                });
            }
        }

        return orderList.Select(id => byId[id]).ToList();
    }
}
