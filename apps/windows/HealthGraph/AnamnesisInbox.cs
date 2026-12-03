#nullable enable

using System.Globalization;
using System.Text;

namespace Klarbefund.Windows.HealthGraph;

public sealed record InboxSubmissionResult(string FilePath, string Kind, int ItemCount);

public sealed record InboxApplySummary(
    int Applied,
    int AnamnesisResponses,
    int ProtocolResponses,
    int AssessmentsStored,
    IReadOnlyList<string> Messages,
    IReadOnlyList<string> Errors);

/// <summary>
/// Atomic hand-off directory between the read-only <c>klarbefund-mcp</c> process and the main
/// Klarbefund app, mirroring <c>swift/Sources/HealthGraph/AnamnesisInbox.swift</c>.
/// The MCP server holds no write lock on <c>health.rl</c>; it writes validated payloads to
/// <c>Inbox/</c>, and the app ingests and removes them inside its single-writer graph lock.
/// </summary>
public static class AnamnesisInbox
{
    public const string AnamnesisKind = "anamnesis";
    public const string ProtocolKind = "protocol";
    public const string AssessmentKind = "assessment";

    public static InboxSubmissionResult SubmitAnamnesis(
        string inboxDir,
        IReadOnlyDictionary<string, object?> answers,
        string source = "claude",
        string? authored = null)
    {
        var checkedAns = AnamnesisEngine.Validate(answers);
        var ts = authored ?? NowIsoUtc();
        var envelope = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["kind"] = AnamnesisKind,
            ["source"] = string.IsNullOrWhiteSpace(source) ? "claude" : source.Trim(),
            ["authored"] = ts,
            ["answers"] = new Dictionary<string, object?>(answers, StringComparer.Ordinal),
        };
        var path = WriteAtomicEnvelope(inboxDir, AnamnesisKind, envelope);
        return new InboxSubmissionResult(path, AnamnesisKind, checkedAns.Count);
    }

    public static InboxSubmissionResult SubmitProtocol(
        string inboxDir,
        string protocolId,
        IReadOnlyDictionary<string, object?> answers,
        string source = "claude",
        string? authored = null)
    {
        var checkedAns = ProtocolEngine.Validate(protocolId, answers);
        var ts = authored ?? NowIsoUtc();
        var envelope = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["kind"] = ProtocolKind,
            ["protocolId"] = protocolId,
            ["source"] = string.IsNullOrWhiteSpace(source) ? "claude" : source.Trim(),
            ["authored"] = ts,
            ["answers"] = new Dictionary<string, object?>(answers, StringComparer.Ordinal),
        };
        var path = WriteAtomicEnvelope(inboxDir, ProtocolKind, envelope);
        return new InboxSubmissionResult(path, ProtocolKind, checkedAns.Count);
    }

    public static InboxSubmissionResult SubmitAssessment(
        string inboxDir,
        IReadOnlyDictionary<string, object?> assessment,
        IReadOnlySet<string>? knownRiskIds = null,
        string source = "claude",
        string? authored = null)
    {
        var validated = Assessments.Validate(assessment, knownRiskIds is { Count: > 0 } ? knownRiskIds : null);
        var ts = authored ?? NowIsoUtc();
        var envelope = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["kind"] = AssessmentKind,
            ["source"] = string.IsNullOrWhiteSpace(source) ? "claude" : source.Trim(),
            ["authored"] = ts,
            ["assessment"] = new Dictionary<string, object?>(assessment, StringComparer.Ordinal),
        };
        var path = WriteAtomicEnvelope(inboxDir, AssessmentKind, envelope);
        return new InboxSubmissionResult(path, AssessmentKind, validated.Findings.Count);
    }

    public static InboxApplySummary Apply(string inboxDir, HealthStore store, string languageCode = "en")
    {
        if (!Directory.Exists(inboxDir))
            return new InboxApplySummary(0, 0, 0, 0, [], []);

        var files = Directory.GetFiles(inboxDir, "*.json", SearchOption.TopDirectoryOnly)
            .OrderBy(p => Path.GetFileName(p), StringComparer.Ordinal)
            .ToArray();

        if (files.Length == 0)
            return new InboxApplySummary(0, 0, 0, 0, [], []);

        var applied = 0;
        var anamnesisCount = 0;
        var protocolCount = 0;
        var assessmentCount = 0;
        var messages = new List<string>();
        var errors = new List<string>();
        var de = string.Equals(languageCode, "de", StringComparison.OrdinalIgnoreCase);

        foreach (var file in files)
        {
            try
            {
                var doc = JsonHelpers.ParseObject(File.ReadAllBytes(file));
                var kind = doc.GetNonEmptyText("kind")
                    ?? InferKindFromFilename(Path.GetFileName(file))
                    ?? throw new HealthGraphException("Inbox envelope is missing 'kind'.");
                var source = doc.GetNonEmptyText("source") ?? "claude";
                var authored = doc.GetNonEmptyText("authored");

                switch (kind)
                {
                    case AnamnesisKind:
                    {
                        var answers = doc.GetObject("answers")
                            ?? throw new HealthGraphException("Anamnesis envelope is missing 'answers'.");
                        var counts = AnamnesisEngine.Store(store, answers, source, authored);
                        anamnesisCount++;
                        applied++;
                        var n = counts.GetValueOrDefault("answers");
                        messages.Add(de
                            ? $"Anamnese über {source}: {n} Antworten gespeichert."
                            : $"Anamnesis from {source}: {n} answers stored.");
                        break;
                    }
                    case ProtocolKind:
                    {
                        var protocolId = doc.GetNonEmptyText("protocolId")
                            ?? doc.GetNonEmptyText("protocol")
                            ?? throw new HealthGraphException("Protocol envelope is missing 'protocolId'.");
                        var answers = doc.GetObject("answers")
                            ?? throw new HealthGraphException("Protocol envelope is missing 'answers'.");
                        var counts = ProtocolEngine.Store(store, protocolId, answers, source, authored);
                        protocolCount++;
                        applied++;
                        var n = Convert.ToInt32(counts.GetValueOrDefault("answers") ?? 0, CultureInfo.InvariantCulture);
                        var rawName = (de ? GermanTexts.ProtocolName(protocolId) : null)
                            ?? counts.GetString("name")
                            ?? protocolId;
                        var rawBand = counts.GetString("band");
                        var band = rawBand is null
                            ? string.Empty
                            : ", " + ((de ? GermanTexts.Band(protocolId, rawBand) : null) ?? rawBand);
                        messages.Add(de
                            ? $"{rawName} über {source}: {n} Antworten gespeichert{band}."
                            : $"{rawName} from {source}: {n} answers stored{band}.");
                        break;
                    }
                    case AssessmentKind:
                    {
                        var assessment = doc.GetObject("assessment")
                            ?? throw new HealthGraphException("Assessment envelope is missing 'assessment'.");
                        var counts = Assessments.Store(store, assessment, source, authored);
                        assessmentCount++;
                        applied++;
                        var f = Convert.ToInt32(counts.GetValueOrDefault("findings") ?? 0, CultureInfo.InvariantCulture);
                        var title = assessment.GetNonEmptyText("title") ?? "Assessment";
                        messages.Add(de
                            ? $"Einschätzung „{title}“ über {source}: {f} Hinweise gespeichert."
                            : $"Assessment \"{title}\" from {source}: {f} findings stored.");
                        break;
                    }
                    default:
                        throw new HealthGraphException($"Unknown inbox item kind '{kind}'.");
                }

                File.Delete(file);
            }
            catch (Exception ex)
            {
                errors.Add($"{Path.GetFileName(file)}: {ex.Message}");
                QuarantineInvalidFile(file);
            }
        }

        return new InboxApplySummary(applied, anamnesisCount, protocolCount, assessmentCount, messages, errors);
    }

    private static string WriteAtomicEnvelope(string inboxDir, string kind, Dictionary<string, object?> envelope)
    {
        Directory.CreateDirectory(inboxDir);
        var stamp = DateTimeOffset.UtcNow.ToString("yyyyMMdd'T'HHmmssfff'Z'", CultureInfo.InvariantCulture);
        var id = Guid.NewGuid().ToString("N")[..8];
        var target = Path.Combine(inboxDir, $"{stamp}-{id}.{kind}.json");
        var tmp = Path.Combine(inboxDir, $".{stamp}-{id}.{kind}.tmp");
        var json = JsonHelpers.SerializeJson(envelope);
        File.WriteAllText(tmp, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        File.Move(tmp, target, overwrite: true);
        return target;
    }

    private static string NowIsoUtc() =>
        DateTimeOffset.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);

    private static string? InferKindFromFilename(string fileName)
    {
        if (fileName.EndsWith(".anamnesis.json", StringComparison.OrdinalIgnoreCase)) return AnamnesisKind;
        if (fileName.EndsWith(".protocol.json", StringComparison.OrdinalIgnoreCase)) return ProtocolKind;
        if (fileName.EndsWith(".assessment.json", StringComparison.OrdinalIgnoreCase)) return AssessmentKind;
        return null;
    }

    private static void QuarantineInvalidFile(string file)
    {
        try
        {
            var bad = file + ".bad";
            if (File.Exists(bad)) File.Delete(bad);
            File.Move(file, bad, overwrite: true);
        }
        catch
        {
            // Ignore cleanup failure if file was concurrently locked or removed.
        }
    }
}
