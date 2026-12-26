#nullable enable

using System.Diagnostics;
using System.Text.RegularExpressions;
using Klarbefund.Windows.HealthGraph;
using Xunit;

namespace Klarbefund.Windows.HealthGraph.Tests;

internal static class TestFixtures
{
    public static string RepoRoot { get; } = FindRepoRoot();
    public static string FhirDir => Path.Combine(RepoRoot, "fixtures", "fhir");
    public static string GoldenPath => Path.Combine(FhirDir, "2026-09-04-praxis-muster.json");
    public static string WearablesPath => Path.Combine(RepoRoot, "fixtures", "apple-health-weekly.json");

    public static IReadOnlyList<string> BundleFiles =>
        Directory.GetFiles(FhirDir, "*.json").OrderBy(p => p, StringComparer.Ordinal).ToArray();

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "health_graph", "schema.cypher")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate repository root containing health_graph/schema.cypher");
    }

    public static Dictionary<string, object?> LoadBundle(string path) =>
        FhirParser.LoadBundle(File.ReadAllBytes(path));

    public static string CreateTempStorePath(out string tempDir)
    {
        tempDir = Path.Combine(Path.GetTempPath(), "klarbefund-hg-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        return Path.Combine(tempDir, "health.rl");
    }

    public static (HealthStore Store, string Path, string TempDir) LoadedStore()
    {
        var path = CreateTempStorePath(out var dir);
        var store = new HealthStore(path);
        store.InitSchema();
        foreach (var file in BundleFiles)
            store.ImportReport(FhirParser.ParseBundle(LoadBundle(file)));
        store.OmopTransform();
        return (store, path, dir);
    }

    public static Dictionary<string, int> Stats(HealthStore store) =>
        store.Run("stats").ToDictionary(
            r => JsonHelpers.ToPlainString(r["label"]),
            r => Convert.ToInt32(r["n"]),
            StringComparer.Ordinal);
}

public sealed class FhirParsingTests
{
    [Fact]
    public void GoldenBundleMatchesHubContract()
    {
        var p = FhirParser.ParseBundle(TestFixtures.LoadBundle(TestFixtures.GoldenPath));
        Assert.Equal("example-patient", p.PatientId);
        Assert.Equal("rpt-2026-09-04", p.ReportId);
        Assert.Equal(7, p.Observations.Count);
        Assert.Equal("example-patient-rpt-2026-09-04-1", p.Observations[0]["resourceId"]);

        var hba1c = p.Observations.Single(o => Equals(o["code"], "4548-4"));
        Assert.Equal(5.4, JsonHelpers.TryGetNumber(hba1c["valueQuantity"]));
        Assert.Equal("%", hba1c["unit"]);
        Assert.Equal("ocr-transcribed", hba1c["sourceKind"]);
        Assert.Equal("2026-09-05T08:01:00Z", hba1c["verifiedByPatientAt"]);
    }

    [Fact]
    public void UnmappedValueKeepsReasonAndNoFakeCode()
    {
        var p = FhirParser.ParseBundle(TestFixtures.LoadBundle(TestFixtures.GoldenPath));
        var microbe = p.Observations.Single(o => Equals(o["display"], "Akkermansia muciniphila"));
        Assert.Null(microbe["code"]);
        Assert.Contains("NCBI Taxonomy", microbe["unmappedReason"]?.ToString());
        Assert.Equal("239935", microbe["taxonCode"]);
        Assert.Equal(false, microbe["hubEligible"]);
    }

    [Fact]
    public void HubEligibilityFollowsAppRecordRules()
    {
        var digital = FhirParser.ParseBundle(TestFixtures.LoadBundle(TestFixtures.BundleFiles[0]));
        Assert.Equal(["final"], digital.Observations.Select(o => o["status"]?.ToString() ?? string.Empty).Distinct().ToArray());
        Assert.Equal(0, digital.HubReady);
        Assert.Equal(6, FhirParser.ParseBundle(TestFixtures.LoadBundle(TestFixtures.GoldenPath)).HubReady);
    }

    [Theory]
    [InlineData("2026-03-12-labor-beispielstadt.json", "rpt-5ab49633f448")]
    [InlineData("2026-06-10-praxis-muster.json", "rpt-fc11d51dd45b")]
    [InlineData("2026-09-04-praxis-muster.json", "rpt-24dba7bd0575")]
    public void FallbackReportIdMatchesPython(string file, string expected)
    {
        var b = TestFixtures.LoadBundle(Path.Combine(TestFixtures.FhirDir, file));
        b.Remove("identifier");
        Assert.Equal(expected, FhirParser.ParseBundle(b).ReportId);
    }

    [Fact]
    public void HeaderReportIdWins()
    {
        var p = FhirParser.ParseBundle(TestFixtures.LoadBundle(TestFixtures.GoldenPath), reportId: "3f2a");
        Assert.Equal("3f2a", p.ReportId);
        Assert.Equal("example-patient-3f2a-1", p.Observations[0]["resourceId"]);
    }

    [Fact]
    public void RejectsBundleWithoutOnePatient()
    {
        var emptyBundle = new Dictionary<string, object?> { ["resourceType"] = "Bundle", ["entry"] = new List<object?>() };
        Assert.Throws<HealthGraphException>(() => FhirParser.ParseBundle(emptyBundle));
    }

    [Fact]
    public void UnmappedValueFromKlarbefundLocalExportIsPreserved()
    {
        var b = TestFixtures.LoadBundle(TestFixtures.GoldenPath);
        var entries = (List<object?>)b["entry"]!;
        entries.Add(new Dictionary<string, object?>
        {
            ["resource"] = new Dictionary<string, object?>
            {
                ["resourceType"] = "Observation",
                ["id"] = "unmapped-1",
                ["status"] = "preliminary",
                ["extension"] = new List<object?>
                {
                    new Dictionary<string, object?> { ["url"] = FhirParser.ExtPrefix + "source-kind", ["valueCode"] = "ocr-transcribed" },
                    new Dictionary<string, object?> { ["url"] = FhirParser.ExtPrefix + "source-line", ["valueString"] = "Zonulin  >48,2  ng/ml  < 55" },
                },
                ["code"] = new Dictionary<string, object?>
                {
                    ["text"] = "Zonulin",
                    ["extension"] = new List<object?>
                    {
                        new Dictionary<string, object?>
                        {
                            ["url"] = FhirParser.DataAbsent,
                            ["valueCode"] = "unknown",
                            ["_valueCode"] = new Dictionary<string, object?>
                            {
                                ["extension"] = new List<object?>
                                {
                                    new Dictionary<string, object?> { ["url"] = FhirParser.Rendered, ["valueString"] = "Not coded: not in the analyte dictionary" }
                                }
                            }
                        }
                    }
                },
                ["effectiveDateTime"] = "2026-09-04",
                ["valueQuantity"] = new Dictionary<string, object?> { ["value"] = 48.2, ["unit"] = "ng/ml", ["comparator"] = ">" },
                ["referenceRange"] = new List<object?>
                {
                    new Dictionary<string, object?>
                    {
                        ["high"] = new Dictionary<string, object?> { ["value"] = 55L, ["unit"] = "ng/ml" },
                        ["text"] = "< 55"
                    }
                }
            }
        });

        var p = FhirParser.ParseBundle(b);
        var z = p.Observations[^1];
        Assert.Null(z["code"]);
        Assert.Equal("Zonulin", z["display"]);
        Assert.Equal("Not coded: not in the analyte dictionary", z["unmappedReason"]);
        Assert.Equal(48.2, JsonHelpers.TryGetNumber(z["valueQuantity"]));
        Assert.Equal("ng/ml", z["unit"]);
        Assert.Equal(">", z["comparator"]);
        Assert.Equal(false, z["hubEligible"]);
        Assert.EndsWith("-8", z["resourceId"]?.ToString());
    }
}

public sealed class WearableParsingTests
{
    [Fact]
    public void FixtureIsAcceptedInFull()
    {
        var (rows, skipped) = FhirParser.ParseWearables(TestFixtures.LoadBundle(TestFixtures.WearablesPath), "p");
        Assert.Equal(16, rows.Count);
        Assert.Empty(skipped);
        Assert.All(rows, r => Assert.Equal("device-weekly-mean", r["sourceKind"]));
    }

    [Fact]
    public void RefusesWrongUnitDuplicatesNonFinalAndImplausible()
    {
        static Dictionary<string, object?> Obs(string id, string status = "final", string unit = "/min", double value = 55) =>
            new()
            {
                ["resource"] = new Dictionary<string, object?>
                {
                    ["resourceType"] = "Observation",
                    ["id"] = id,
                    ["status"] = status,
                    ["code"] = new Dictionary<string, object?>
                    {
                        ["coding"] = new List<object?>
                        {
                            new Dictionary<string, object?> { ["system"] = FhirParser.Loinc, ["code"] = "40443-4" }
                        }
                    },
                    ["effectivePeriod"] = new Dictionary<string, object?> { ["start"] = "2026-11-02", ["end"] = "2026-11-08" },
                    ["valueQuantity"] = new Dictionary<string, object?> { ["value"] = value, ["system"] = FhirParser.Ucum, ["code"] = unit }
                }
            };

        var bundle = new Dictionary<string, object?>
        {
            ["resourceType"] = "Bundle",
            ["entry"] = new List<object?>
            {
                Obs("a"),
                Obs("b"),
                Obs("c", status: "preliminary"),
                Obs("d", unit: "bpm"),
                Obs("e", value: 999),
            }
        };

        var (rows, skipped) = FhirParser.ParseWearables(bundle, "p");
        Assert.Single(rows);
        Assert.Equal(
            ["the same metric and week twice", "a device value is sent as final", "a number in /min (UCUM) is required", "the value is not plausible"],
            skipped.Select(s => s.Reason).ToArray());
    }
}

public sealed class HealthStoreGraphTests
{
    [Fact]
    public void CountsAndReimportAndOmopMatchPython()
    {
        var (store, _, dir) = TestFixtures.LoadedStore();
        try
        {
            using (store)
            {
                var s = TestFixtures.Stats(store);
                Assert.Equal(21, s["Observation"]);
                Assert.Equal(3, s["DiagnosticReport"]);
                Assert.Equal(6, s["LoincCode"]);
                Assert.Equal(18, s["OMOPMeasurement"]);
                Assert.Equal(1, s["Patient"]);
                Assert.Equal(1, s["OMOPPerson"]);

                // Re-import replaces instead of duplicating
                store.ImportReport(FhirParser.ParseBundle(TestFixtures.LoadBundle(TestFixtures.GoldenPath)));
                store.OmopTransform();
                var s2 = TestFixtures.Stats(store);
                Assert.Equal(21, s2["Observation"]);
                Assert.Equal(18, s2["OMOPMeasurement"]);

                var trend = store.Rows("trend", new Dictionary<string, object?> { ["loinc"] = "4548-4" });
                Assert.Equal(["2026-03-12", "2026-06-10", "2026-09-04"], trend.Select(r => r["date"]).ToArray());
                Assert.Equal(["5.9", "5.6", "5.4"], trend.Select(r => r["value"]).ToArray());
                Assert.Equal("lab-issued-digital", trend[0]["source"]);

                Assert.Equal("<10", store.Rows("trend", new Dictionary<string, object?> { ["loinc"] = "2276-4" })[^1]["value"]);

                var unmapped = store.Rows("unmapped");
                Assert.Equal(3, unmapped.Count);
                Assert.All(unmapped, r => Assert.Equal("239935", r["ncbiTaxon"]));

                var prov = store.Rows("provenance", new Dictionary<string, object?> { ["resourceId"] = "example-patient-rpt-2026-09-04-7" });
                Assert.Single(prov);
                Assert.Equal("Körpergewicht", prov[0]["label"]);
                Assert.Equal("80", prov[0]["value"]);
                Assert.Equal("Körpergewicht 30 kg", prov[0]["correctedFrom"]);

                var omop = store.Run("omop");
                Assert.Equal(18, omop.Count);
                Assert.All(omop, r => Assert.Equal(0L, Convert.ToInt64(r["conceptId"])));
            }
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void WearablesMeetLabValuesAndReadOnlyNeverCreatesStore()
    {
        var missingPath = TestFixtures.CreateTempStorePath(out var missingDir);
        try
        {
            Assert.ThrowsAny<Exception>(() => new HealthStore(missingPath, readOnly: true));
            Assert.False(File.Exists(missingPath));
        }
        finally { Directory.Delete(missingDir, true); }

        var (store, path, dir) = TestFixtures.LoadedStore();
        try
        {
            using (store)
            {
                var (stored, skipped) = store.ReceiveWearables(TestFixtures.LoadBundle(TestFixtures.WearablesPath));
                Assert.Equal(16, stored);
                Assert.Empty(skipped);
                Assert.Equal(16, store.ReceiveWearables(TestFixtures.LoadBundle(TestFixtures.WearablesPath)).Stored);
                // Nothing to import erases nothing: the counts below still hold all 16.
                Assert.Equal(0, store.ImportWearables(store.SinglePatient(), []));
            }

            using var reader = new HealthStore(path, readOnly: true);
            var weight = reader.RowsRaw("""
                MATCH (o:Observation)-[:CODED_BY]->(:LoincCode {code: '29463-7'})
                RETURN o.sourceKind AS kind, count(*) AS n ORDER BY kind
                """);
            Assert.Equal(["device-weekly-mean", "lab-issued-digital", "ocr-transcribed"], weight.Select(r => r["kind"]).ToArray());
            Assert.Equal(["4", "1", "2"], weight.Select(r => r["n"]).ToArray());
            Assert.Equal(37, reader.Count("Observation"));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void DuplicatesPreferDigitalOverOcrAndRestoreOnDelete()
    {
        var bundle = TestFixtures.LoadBundle(TestFixtures.GoldenPath);
        foreach (var entry in bundle.GetObjects("entry"))
        {
            var res = entry.GetObject("resource");
            if (res?.GetString("resourceType") != "Observation") continue;
            foreach (var ext in res.GetObjects("extension"))
            {
                if (ext.GetString("url")?.EndsWith("source-kind", StringComparison.Ordinal) == true)
                    ext["valueCode"] = "lab-issued-digital";
            }
        }

        var (store, _, dir) = TestFixtures.LoadedStore();
        try
        {
            using (store)
            {
                store.ImportReport(FhirParser.ParseBundle(bundle, reportId: "rescan"));
                store.OmopTransform();
                var stats = TestFixtures.Stats(store);
                Assert.Equal(28, stats["Observation"]);
                Assert.Equal(18, stats["OMOPMeasurement"]);

                var dups = store.Rows("duplicates");
                Assert.Equal(7, dups.Count);
                Assert.Equal(["lab-issued-digital"], dups.Select(d => d["keptSource"]).Distinct().ToArray());

                store.Connection.Query(Cypher.DeleteReport, new Dictionary<string, object?> { ["reportId"] = "rescan" });
                Assert.Equal(0, store.LinkSameMeasurements());
                store.OmopTransform();
                Assert.Empty(store.Rows("duplicates"));
            }
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void YearOfBirthAndSexReachPatientAndOmop()
    {
        var b = TestFixtures.LoadBundle(TestFixtures.GoldenPath);
        Assert.Empty(FhirParser.ParseBundle(b).Patient);

        foreach (var entry in b.GetObjects("entry"))
        {
            var res = entry.GetObject("resource");
            if (res?.GetString("resourceType") != "Patient") continue;
            res["birthDate"] = "1971-05-03";
            res["gender"] = "male";
        }
        var parsed = FhirParser.ParseBundle(b);
        Assert.Equal(1971L, parsed.Patient["birthYear"]);
        Assert.Equal("male", parsed.Patient["gender"]);

        var path = TestFixtures.CreateTempStorePath(out var dir);
        try
        {
            using var store = new HealthStore(path);
            store.InitSchema();
            store.ImportReport(parsed);
            store.OmopTransform();

            var p = store.RowsRaw("MATCH (p:Patient) RETURN p.birthYear AS y, p.gender AS g, p.birthDate AS d");
            Assert.Equal("1971", p[0]["y"]);
            Assert.Equal("male", p[0]["g"]);
            Assert.Equal("", p[0]["d"]);

            var op = store.RowsRaw("MATCH (op:OMOPPerson) RETURN op.yearOfBirth AS y, op.genderConceptId AS g");
            Assert.Equal("1971", op[0]["y"]);
            Assert.Equal("8507", op[0]["g"]);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void SeedsKnowledgeAndProtocolsIdenticallyToPython()
    {
        var path = TestFixtures.CreateTempStorePath(out var dir);
        try
        {
            using var store = new HealthStore(path);
            store.InitSchema();
            var k1 = store.SeedKnowledge();
            Assert.NotEmpty(k1);
            Assert.Empty(store.SeedKnowledge());

            Assert.Equal(6, store.Count("HealthRisk"));
            Assert.Equal(6, store.Count("RiskScore"));
            Assert.Equal(173, store.Count("ReferenceRange"));
            Assert.Equal(75, store.Count("Study"));
            Assert.Equal(5, store.Count("ClinicalQuestion"));
            Assert.Equal("55", store.RowsRaw("MATCH (:LoincCode)-[k:MARKER_OF]->(:HealthRisk) RETURN count(k) AS n")[0]["n"]);
            Assert.Equal("10", store.RowsRaw("MATCH (:HealthRisk)-[k:RAISES_RISK_OF]->(:HealthRisk) RETURN count(k) AS n")[0]["n"]);
            Assert.Equal("223", store.RowsRaw("MATCH (:Study)-[k:EXAMINES]->(:LoincCode) RETURN count(k) AS n")[0]["n"]);
            Assert.Equal("173", store.RowsRaw("MATCH (:ReferenceRange)-[k:SOURCED_FROM]->(:Study) RETURN count(k) AS n")[0]["n"]);

            var p1 = store.SeedProtocols();
            Assert.Equal(10, p1["protocols"]);
            Assert.Equal(63, p1["items"]);
            Assert.Equal(58, p1["snomedCodes"]);
            Assert.Equal(22, p1["riskLinks"]);
            Assert.Equal(63, p1["answerCodes"]);
            Assert.Empty(store.SeedProtocols());
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void GeneratedCypherMatchesPythonSources()
    {
        static string Squash(string s) => Regex.Replace(s, @"\s+", " ").Trim();
        string PyFile(string name) => File.ReadAllText(Path.Combine(TestFixtures.RepoRoot, "health_graph", name));

        Assert.Equal(HealthStore.Statements(PyFile("schema.cypher")), HealthStore.Statements(Cypher.Schema));
        Assert.Equal(HealthStore.Statements(PyFile("omop.cypher")), HealthStore.Statements(Cypher.Omop));

        var storePy = Squash(PyFile("store.py"));
        foreach (var stmt in new[]
        {
            Cypher.DeleteReport, Cypher.UpsertReport, Cypher.UpsertObservations,
            Cypher.UnlinkSameMeasurements, Cypher.LinkSameMeasurements,
            Cypher.ReplaceWearables, Cypher.UpsertWearables
        })
        {
            Assert.Contains(Squash(stmt), storePy, StringComparison.Ordinal);
        }

        var queriesPy = Squash(PyFile("queries.py"));
        foreach (var (name, query) in Queries.All)
        {
            Assert.True(queriesPy.Contains(Squash(query.Cypher), StringComparison.Ordinal), $"Query {name} drifted");
        }
    }

    [Fact]
    public void RelateCliReadsStoreWrittenByCSharp()
    {
        var cli = Environment.GetEnvironmentVariable("RELATE_CLI");
        Assert.False(string.IsNullOrWhiteSpace(cli), "Set RELATE_CLI to relate-windows-amd64.exe to verify cross-engine CLI interoperability.");
        Assert.True(File.Exists(cli), $"RELATE_CLI not found at: {cli}");

        var (store, path, dir) = TestFixtures.LoadedStore();
        try
        {
            store.SeedKnowledge();
            store.SeedProtocols();
            store.Dispose();

            var psi = new ProcessStartInfo(cli)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            psi.Environment["RELATE_TELEMETRY"] = "0";
            psi.Environment["DO_NOT_TRACK"] = "1";
            psi.ArgumentList.Add("--database");
            psi.ArgumentList.Add(path);
            psi.ArgumentList.Add("--read-only");
            psi.ArgumentList.Add("--json");
            psi.ArgumentList.Add("-c");
            psi.ArgumentList.Add("MATCH (r:DiagnosticReport) RETURN count(r) AS reports;");

            using var proc = Process.Start(psi)!;
            var stdout = proc.StandardOutput.ReadToEnd();
            var stderr = proc.StandardError.ReadToEnd();
            proc.WaitForExit();
            Assert.True(proc.ExitCode == 0, $"relate CLI exited {proc.ExitCode}: {stderr}");
            Assert.Contains("\"reports\":3", stdout.Replace(" ", ""));
        }
        finally { Directory.Delete(dir, true); }
    }
}
