#nullable enable

using System.Diagnostics;
using Klarbefund.Windows.HealthGraph;
using Xunit;

namespace Klarbefund.Windows.HealthGraph.Tests;

public sealed class DomainAndGraph3DTests
{
    [Fact]
    public void ProtocolValidationScoringAndStoreWorkAcrossProtocols()
    {
        var (store, _, dir) = TestFixtures.LoadedStore();
        try
        {
            using (store)
            {
                store.SeedKnowledge();
                store.SeedProtocols();

                // Reject unknown protocol / unknown question / bad option / bad month
                Assert.Throws<HealthGraphException>(() =>
                    ProtocolEngine.Validate("unknown-proto", new Dictionary<string, object?>()));
                Assert.Throws<HealthGraphException>(() =>
                    ProtocolEngine.Validate("audit-c", new Dictionary<string, object?> { ["bogus"] = "x" }));
                Assert.Throws<HealthGraphException>(() =>
                    ProtocolEngine.Validate("audit-c", new Dictionary<string, object?> { ["audit-freq"] = "bad-code" }));
                Assert.Throws<HealthGraphException>(() =>
                    ProtocolEngine.Validate("lipid-medication", new Dictionary<string, object?> { ["lipid-started"] = "2024-19" }));

                // Valid PHQ-2 score + flag
                var phq = ProtocolEngine.Store(store, "phq-2", new Dictionary<string, object?>
                {
                    ["phq2-1"] = "2",
                    ["phq2-2"] = "2",
                }, source: "win-test", authored: "2026-10-01T10:00:00Z");

                Assert.Equal(2, Convert.ToInt32(phq["answers"]));
                Assert.Equal(4.0, JsonHelpers.TryGetNumber(phq["score"]));
                Assert.Equal(true, phq["flag"]);

                // Valid ESC family-history derives family-cvd = yes
                var fam = ProtocolEngine.Store(store, "family-cvd", new Dictionary<string, object?>
                {
                    ["family-cvd-who"] = new[] { "father" },
                    ["family-cvd-father-age"] = "<55",
                }, source: "win-test", authored: "2026-10-02T10:00:00Z");

                Assert.Equal("premature", fam["band"]);
                Assert.Equal(true, fam["flag"]);
                Assert.Equal(1, Convert.ToInt32(fam["derived"]));

                // Valid AHS-2 plant-based vegetarian without B12 flags B12 check
                var plant = ProtocolEngine.Store(store, "plant-based", new Dictionary<string, object?>
                {
                    ["plant-meat"] = "never",
                    ["plant-fish"] = "never",
                    ["plant-eggs"] = "1+/week",
                    ["plant-dairy"] = "1+/week",
                    ["plant-b12"] = "no",
                }, source: "win-test", authored: "2026-10-03T10:00:00Z");

                Assert.Equal("lacto-ovo-vegetarian", plant["band"]);
                Assert.Equal(true, plant["flag"]);

                var planEn = Graph3DBuilder.BuildProtocolPlan(store, "2026-10-15", 1978, "male", "en");
                var planDe = Graph3DBuilder.BuildProtocolPlan(store, "2026-10-15", 1978, "male", "de");
                var protEn = Assert.IsAssignableFrom<IReadOnlyList<object?>>(planEn["protocols"]);
                var protDe = Assert.IsAssignableFrom<IReadOnlyList<object?>>(planDe["protocols"]);
                Assert.True(protEn.Count >= 8);
                Assert.Equal(protEn.Count, protDe.Count);

                var cat = ProtocolEngine.Catalog();
                Assert.True(cat.Count >= 8);
            }
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void AnamnesisPlanAndStoreWorkInEnglishAndGerman()
    {
        var (store, _, dir) = TestFixtures.LoadedStore();
        try
        {
            using (store)
            {
                store.SeedKnowledge();
                store.SeedProtocols();
                store.ReceiveWearables(TestFixtures.LoadBundle(TestFixtures.WearablesPath));

                var planEn = AnamnesisEngine.BuildPlan(store, "2026-10-15", "en");
                var planDe = AnamnesisEngine.BuildPlan(store, "2026-10-15", "de");

                Assert.Equal("2026-10-15", planEn["asOf"]);
                var findingsEn = Assert.IsAssignableFrom<IReadOnlyList<object?>>(planEn["findings"]);
                var findingsDe = Assert.IsAssignableFrom<IReadOnlyList<object?>>(planDe["findings"]);
                Assert.NotEmpty(findingsEn);
                Assert.Equal(findingsEn.Count, findingsDe.Count);

                // Validate unknown question throws
                Assert.Throws<HealthGraphException>(() =>
                    AnamnesisEngine.Validate(new Dictionary<string, object?> { ["does-not-exist"] = "yes" }));

                // Store smoking answer -> reflected in skipped on next plan
                var stored = AnamnesisEngine.Store(store, new Dictionary<string, object?>
                {
                    ["smoking"] = new Dictionary<string, object?>
                    {
                        ["codes"] = new[] { "never" },
                        ["basedOn"] = new[] { "13457-7" },
                    },
                }, source: "win-test", authored: "2026-10-10T10:00:00Z");

                Assert.Equal(1, stored["answers"]);
                Assert.Equal(1, stored["basedOn"]);

                var planAfterDe = AnamnesisEngine.BuildPlan(store, "2026-10-15", "de");
                var skipped = Assert.IsAssignableFrom<IReadOnlyList<object?>>(planAfterDe["skipped"]);
                Assert.NotNull(skipped);
            }
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    /// <summary>A printed "&lt;5" or "&gt;90" is only marked where the bound settles it: the cases of tests/test_graph3d.py.</summary>
    [Theory]
    [InlineData(0.3, "<", null, 0.1, false)] // anything below 0.3: nobody can tell
    [InlineData(0.05, "<", null, 0.1, false)]
    [InlineData(5.0, "<", 5.0, 30.0, true)]
    [InlineData(5.0, "<", 10.0, 30.0, true)]
    [InlineData(5.0, "<", 3.0, 30.0, false)]
    [InlineData(0.6, "<", 0.0, 5.0, false)]
    [InlineData(90.0, ">", null, 90.0, true)]
    [InlineData(90.0, ">", null, 80.0, true)]
    [InlineData(90.0, ">", 100.0, null, false)]
    [InlineData(90.0, ">", 60.0, null, false)]
    [InlineData(90.0, ">", 60.0, 120.0, false)]
    [InlineData(90.0, ">=", null, 80.0, true)]
    [InlineData(5.0, "<=", 10.0, null, true)]
    [InlineData(5.0, "<=", 5.0, 30.0, false)] // exactly 5 is inside
    [InlineData(90.0, ">=", null, 90.0, false)]
    [InlineData(5.0, "<", -2.0, 10.0, false)]
    [InlineData(0.3, null, null, 0.1, true)]
    [InlineData(0.3, null, 0.5, null, true)]
    [InlineData(0.3, null, 0.1, 0.5, false)]
    [InlineData(5.0, "<", null, null, false)]
    public void Graph3DMarksABoundOnlyWhereItSettlesTheQuestion(
        double value, string? comparator, double? low, double? high, bool outside)
    {
        var row = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["id"] = 1L,
            ["label"] = "Observation",
            ["p"] = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["display"] = "Test",
                ["valueQuantity"] = value,
                ["comparator"] = comparator,
                ["unit"] = "g/L",
                ["effectiveDate"] = "2026-09-04",
                ["referenceLow"] = low,
                ["referenceHigh"] = high,
            },
        };
        var page = Graph3DBuilder.Build([row], []);
        var node = Assert.Single(Assert.IsAssignableFrom<IEnumerable<object?>>(page["nodes"])
            .OfType<Dictionary<string, object?>>());
        Assert.Equal(outside, node.ContainsKey("out"));
        Assert.Equal(comparator, node.GetValueOrDefault("cmp"));
    }

    [Fact]
    public void Graph3DDataAndHtmlPageMatchPythonScriptParity()
    {
        var (store, path, dir) = TestFixtures.LoadedStore();
        try
        {
            using (store)
            {
                store.SeedKnowledge();
                store.SeedProtocols();
                store.ReceiveWearables(TestFixtures.LoadBundle(TestFixtures.WearablesPath));

                var dataEn = Graph3DBuilder.Graph3DData(store, "2026-10-15", "en");
                var dataDe = Graph3DBuilder.Graph3DData(store, "2026-10-15", "de");

                Assert.Equal("en", dataEn["lang"]);
                Assert.Equal("de", dataDe["lang"]);

                var nodes = Assert.IsAssignableFrom<IReadOnlyList<object?>>(dataEn["nodes"])
                    .OfType<Dictionary<string, object?>>()
                    .ToList();
                var links = Assert.IsAssignableFrom<IReadOnlyList<object?>>(dataEn["links"])
                    .OfType<Dictionary<string, object?>>()
                    .ToList();

                Assert.Contains(nodes, n => Equals(n["g"], "Patient") && Equals(n["n"], "You"));
                Assert.Contains(nodes, n => Equals(n["g"], "HealthRisk"));
                Assert.Contains(nodes, n => Equals(n["g"], "Lab value") && n.ContainsKey("cur"));
                Assert.Contains(nodes, n => Equals(n["g"], "Apple Watch week"));
                Assert.NotEmpty(links);

                var template = File.ReadAllText(Path.Combine(TestFixtures.RepoRoot, "scripts", "graph3d.html"));
                var html = Graph3DBuilder.Graph3DPage(store, template, "2026-10-15", "de");
                Assert.DoesNotContain("/*DATA*/null", html, StringComparison.Ordinal);
                Assert.Contains("\"lang\":\"de\"", html, StringComparison.Ordinal);
            }

            // Cross-check structural node/link parity against Python scripts/graph3d.py if python & relate CLI are available
            var relateCli = Environment.GetEnvironmentVariable("RELATE_CLI");
            var python = FindPython();
            if (!string.IsNullOrEmpty(relateCli) && !string.IsNullOrEmpty(python))
            {
                Dictionary<long, Dictionary<string, object?>> csNodes;
                int csLinks;
                using (var ro = new HealthStore(path, readOnly: true))
                {
                    var csData = Graph3DBuilder.Graph3DData(ro, "2026-10-15", "en");
                    csNodes = Assert.IsAssignableFrom<IReadOnlyList<object?>>(csData["nodes"])
                        .OfType<Dictionary<string, object?>>()
                        .ToDictionary(n => Convert.ToInt64(n["id"]), n => n);
                    csLinks = Assert.IsAssignableFrom<IReadOnlyList<object?>>(csData["links"]).Count;
                }

                var psi = new ProcessStartInfo(python)
                {
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                };
                psi.ArgumentList.Add("-c");
                psi.ArgumentList.Add(
                    "import json, sys; sys.path.insert(0, sys.argv[1]); " +
                    "from scripts import graph3d; " +
                    "ns = graph3d.query(sys.argv[2], sys.argv[3], 'MATCH (n) RETURN id(n) AS id, labels(n)[0] AS label, properties(n) AS p'); " +
                    "ls = graph3d.query(sys.argv[2], sys.argv[3], \"MATCH (a)-[r]->(b) RETURN id(a) AS s, id(b) AS t, type(r) AS type, CASE WHEN type(r) IN ['RAISES_RISK_OF', 'DISAGREES_WITH', 'AFTER_CUTOFF_OF'] THEN properties(r) END AS p\"); " +
                    "print(json.dumps(graph3d.build(ns, ls)))");
                psi.ArgumentList.Add(TestFixtures.RepoRoot);
                psi.ArgumentList.Add(relateCli);
                psi.ArgumentList.Add(path);

                using var proc = Process.Start(psi)!;
                var stdout = proc.StandardOutput.ReadToEnd();
                var stderr = proc.StandardError.ReadToEnd();
                proc.WaitForExit();
                Assert.True(proc.ExitCode == 0, stderr);

                var pyData = JsonHelpers.ParseObject(stdout);
                var pyNodes = pyData.GetObjects("nodes").ToDictionary(n => Convert.ToInt64(n["id"]), n => n);
                var pyLinks = pyData.GetObjects("links").Count;

                Assert.Equal(pyNodes.Count, csNodes.Count);
                Assert.Equal(pyLinks, csLinks);
                foreach (var (id, pyNode) in pyNodes)
                {
                    var csNode = csNodes[id];
                    Assert.Equal(pyNode["g"], csNode["g"]);
                    Assert.Equal(pyNode["n"], csNode["n"]);
                }
            }
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    private static string? FindPython()
    {
        var workPython = Path.GetFullPath(Path.Combine(TestFixtures.RepoRoot, "..", "..", "work", "uv", "python", "cpython-3.12-windows-x86_64-none", "python.exe"));
        return File.Exists(workPython) ? workPython : null;
    }
}
