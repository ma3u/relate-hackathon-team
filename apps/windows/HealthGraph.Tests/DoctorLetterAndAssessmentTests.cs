#nullable enable

using Klarbefund.Windows.HealthGraph;
using Xunit;

namespace Klarbefund.Windows.HealthGraph.Tests;

public sealed class DoctorLetterAndAssessmentTests
{
    private static List<string> ObsIdsForCode(HealthStore store, string code) =>
        store.QueryObjects(
            "MATCH (o:Observation)-[:CODED_BY]->(:LoincCode {code: $c}) RETURN o.resourceId AS id ORDER BY id",
            new Dictionary<string, object?> { ["c"] = code })
            .Select(r => r.GetString("id") ?? string.Empty)
            .Where(s => !string.IsNullOrEmpty(s))
            .ToList();

    [Fact]
    public void AssessmentValidationRejectsInvalidInputs()
    {
        var ok = new Dictionary<string, object?>
        {
            ["title"] = "Reading",
            ["findings"] = new object?[]
            {
                new Dictionary<string, object?> { ["kind"] = "risk", ["title"] = "LDL high" },
            },
        };

        var validated = Assessments.Validate(ok);
        Assert.Equal("info", validated.Findings[0]["severity"]);

        var badCases = new (Dictionary<string, object?> Payload, string Contains)[]
        {
            (new() { ["findings"] = ok["findings"] }, "title"),
            (new() { ["title"] = "x", ["findings"] = Array.Empty<object?>() }, "findings"),
            (new() { ["title"] = "x", ["findings"] = new object?[] { new Dictionary<string, object?> { ["kind"] = "diagnosis", ["title"] = "y" } } }, "kind"),
            (new() { ["title"] = "x", ["findings"] = new object?[] { new Dictionary<string, object?> { ["kind"] = "risk", ["title"] = "y", ["severity"] = "urgent" } } }, "severity"),
            (new() { ["title"] = "x", ["findings"] = new object?[] { new Dictionary<string, object?> { ["kind"] = "risk", ["title"] = "" } } }, "title"),
            (new() { ["title"] = "x", ["findings"] = new object?[] { new Dictionary<string, object?> { ["kind"] = "risk", ["title"] = "y", ["observations"] = new object?[] { 3 } } } }, "observations"),
        };

        foreach (var (payload, msg) in badCases)
        {
            var ex = Assert.Throws<HealthGraphException>(() => Assessments.Validate(payload));
            Assert.Contains(msg, ex.Message, StringComparison.OrdinalIgnoreCase);
        }

        var riskEx = Assert.Throws<HealthGraphException>(() => Assessments.Validate(
            new Dictionary<string, object?>
            {
                ["title"] = "x",
                ["findings"] = new object?[]
                {
                    new Dictionary<string, object?>
                    {
                        ["kind"] = "risk",
                        ["title"] = "y",
                        ["risks"] = new object?[] { "cancer" },
                    },
                },
            },
            new HashSet<string>(StringComparer.Ordinal) { "cardiovascular" }));
        Assert.Contains("unknown risks", riskEx.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void AssessmentStoreLinksFindingsObservationsRisksAndProtocols()
    {
        var (store, _, dir) = TestFixtures.LoadedStore();
        try
        {
            using (store)
            {
                store.SeedKnowledge();
                store.SeedProtocols();

                ProtocolEngine.Store(
                    store,
                    "tobacco",
                    new Dictionary<string, object?>
                    {
                        ["smoking"] = "current",
                        ["tobacco-amount"] = "occasional",
                    },
                    authored: "2026-11-15T10:00:00Z");

                var ferritin = ObsIdsForCode(store, "2276-4");
                Assert.True(ferritin.Count >= 2);

                var counts = Assessments.Store(
                    store,
                    new Dictionary<string, object?>
                    {
                        ["title"] = "Anamnesis 2026-11-15",
                        ["summary"] = "Main risk cardiovascular.",
                        ["protocols"] = new object?[] { "tobacco", "le8" },
                        ["findings"] = new object?[]
                        {
                            new Dictionary<string, object?>
                            {
                                ["kind"] = "risk",
                                ["severity"] = "watch",
                                ["title"] = "Smoking, even occasionally",
                                ["text"] = "SCORE2 counts it.",
                                ["risks"] = new object?[] { "cardiovascular" },
                            },
                            new Dictionary<string, object?>
                            {
                                ["kind"] = "data-quality",
                                ["title"] = "Check a value",
                                ["observations"] = new object?[] { ferritin[0], ferritin[1], "no-such-value" },
                            },
                        },
                    },
                    authored: "2026-11-15T11:00:00Z");

                Assert.Equal(2, Convert.ToInt32(counts["findings"]));
                Assert.Equal(2, Convert.ToInt32(counts["observations"]));
                Assert.Equal(1, Convert.ToInt32(counts["unlinkedObservations"]));
                Assert.Equal(1, Convert.ToInt32(counts["risks"]));
                Assert.Equal(1, Convert.ToInt32(counts["basedOn"])); // le8 unanswered; only tobacco linked

                var stored = Assessments.List(store);
                Assert.Single(stored);
                var findings = Assert.IsAssignableFrom<IReadOnlyList<Dictionary<string, object?>>>(stored[0]["findings"]);
                Assert.Equal(new[] { "Smoking, even occasionally", "Check a value" }, findings.Select(f => f["title"]?.ToString() ?? string.Empty).ToArray());
                Assert.Equal(["cardiovascular"], Assert.IsAssignableFrom<IReadOnlyList<string>>(findings[0]["risks"]));
                Assert.Equal(ferritin.Take(2).OrderBy(x => x, StringComparer.Ordinal).ToArray(),
                    Assert.IsAssignableFrom<IReadOnlyList<string>>(findings[1]["observations"]).OrderBy(x => x, StringComparer.Ordinal).ToArray());
            }
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void AnamnesisInboxAppliesValidatedPayloadsAndQuarantinesCorruptFiles()
    {
        var (store, _, dir) = TestFixtures.LoadedStore();
        var inboxDir = Path.Combine(dir, "Inbox");
        try
        {
            using (store)
            {
                store.SeedKnowledge();
                store.SeedProtocols();

                var riskIds = Assessments.ReadKnownRiskIds(store);
                AnamnesisInbox.SubmitAnamnesis(inboxDir, new Dictionary<string, object?> { ["smoking"] = "never" }, source: "claude");
                AnamnesisInbox.SubmitProtocol(inboxDir, "phq-2", new Dictionary<string, object?> { ["phq2-1"] = "1", ["phq2-2"] = "0" }, source: "claude");
                AnamnesisInbox.SubmitAssessment(
                    inboxDir,
                    new Dictionary<string, object?>
                    {
                        ["title"] = "Inbox Reading",
                        ["summary"] = "Check lipids with GP.",
                        ["protocols"] = new object?[] { "phq-2" },
                        ["findings"] = new object?[]
                        {
                            new Dictionary<string, object?>
                            {
                                ["kind"] = "ask-doctor",
                                ["severity"] = "info",
                                ["title"] = "Discuss target LDL",
                                ["text"] = "Review printed LDL trend.",
                                ["risks"] = new object?[] { "cardiovascular" },
                            },
                        },
                    },
                    riskIds,
                    source: "claude");

                File.WriteAllText(Path.Combine(inboxDir, "999-corrupt.json"), "{ invalid json");

                var summary = AnamnesisInbox.Apply(inboxDir, store, "de");
                Assert.Equal(3, summary.Applied);
                Assert.Equal(1, summary.AnamnesisResponses);
                Assert.Equal(1, summary.ProtocolResponses);
                Assert.Equal(1, summary.AssessmentsStored);
                Assert.Single(summary.Errors);

                Assert.Empty(Directory.GetFiles(inboxDir, "*.json"));
                Assert.Single(Directory.GetFiles(inboxDir, "*.bad"));
                Assert.Single(Assessments.List(store));
            }
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void DoctorLetterSupportsBriefAndFullGpAndSpecialistInGermanAndEnglish()
    {
        var (store, _, dir) = TestFixtures.LoadedStore();
        try
        {
            using (store)
            {
                store.SeedKnowledge();
                store.SeedProtocols();
                store.ReceiveWearables(TestFixtures.LoadBundle(TestFixtures.WearablesPath));

                AnamnesisEngine.Store(store, new Dictionary<string, object?> { ["smoking"] = "former" }, authored: "2026-10-01T09:00:00Z");

                var gpBriefEn = DoctorLetterEngine.Build(store, DoctorLetterVariant.Gp(), DoctorLetterDetail.Brief, "en", "2026-11-15");
                var gpFullDe = DoctorLetterEngine.Build(store, DoctorLetterVariant.Gp(), DoctorLetterDetail.Full, "de", "2026-11-15");
                var cardioDe = DoctorLetterEngine.Build(store, DoctorLetterVariant.Specialist("cardiovascular"), DoctorLetterDetail.Brief, "de", "2026-11-15");

                Assert.NotEmpty(gpFullDe.LatestPrintedValues);
                Assert.NotEmpty(gpFullDe.Wearables);
                Assert.NotEmpty(gpFullDe.MarkerTrends);
                Assert.NotEmpty(cardioDe.RiskLinks);

                var htmlBrief = gpBriefEn.ToHtml();
                var mdBrief = gpBriefEn.ToMarkdown();
                var htmlDeFull = gpFullDe.ToHtml();
                var mdDeFull = gpFullDe.ToMarkdown();

                Assert.Contains("default-src 'none'", htmlBrief, StringComparison.Ordinal);
                Assert.Contains("@page { size: A4;", htmlBrief, StringComparison.Ordinal);
                Assert.Contains("Not a medical device", mdBrief, StringComparison.Ordinal);
                Assert.Contains("Arztbrief", htmlDeFull, StringComparison.Ordinal);
                Assert.Contains("Kein Medizinprodukt", mdDeFull, StringComparison.Ordinal);
                Assert.Contains("Ruhepuls", mdDeFull, StringComparison.Ordinal);

                // Comparator & unit safety checks
                var settledOk = DoctorLetterEngine.EvaluateAgainstRange(5.0, "<", null, 30.0);
                var unsettled = DoctorLetterEngine.EvaluateAgainstRange(50.0, "<", null, 30.0);
                var settledLow = DoctorLetterEngine.EvaluateAgainstRange(5.0, "<", 10.0, 30.0);
                Assert.Equal(RangeJudgment.Within, settledOk.Judgment);
                Assert.Equal(RangeJudgment.Unsettled, unsettled.Judgment);
                Assert.Equal(RangeJudgment.BelowLow, settledLow.Judgment);

                // Incompatible unit conversion must never guess
                Assert.Null(DoctorLetterEngine.ConvertUnit("2089-1", 100, "U/L", "mg/dL"));
                var ldlMmol = DoctorLetterEngine.ConvertUnit("2089-1", 116.01, "mg/dL", "mmol/L");
                Assert.NotNull(ldlMmol);
                Assert.InRange(ldlMmol!.Value, 2.95, 3.05);

                // Values older than 18 months are omitted from Brief red/yellow topics
                var staleLetter = DoctorLetterEngine.Build(store, DoctorLetterVariant.Gp(), DoctorLetterDetail.Brief, "en", "2028-06-01");
                Assert.Empty(staleLetter.RedTopics);
                Assert.Empty(staleLetter.YellowTopics);
            }
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }
}
