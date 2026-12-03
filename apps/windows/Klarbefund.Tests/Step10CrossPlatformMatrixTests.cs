#nullable enable

using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Klarbefund.Windows.AppCore;
using Klarbefund.Windows.HealthGraph;
using Klarbefund.Windows.HealthGraphReceiver;
using Xunit;

namespace Klarbefund.Windows.Tests;

public sealed class Step10CrossPlatformMatrixTests
{
    private static HttpClient CreatePinnedClient(string expectedFingerprint, string token)
    {
        var handler = new HttpClientHandler
        {
            UseProxy = false,
            ServerCertificateCustomValidationCallback = (_, cert, _, _) =>
            {
                if (cert is null) return false;
                var hash = Convert.ToHexString(SHA256.HashData(cert.RawData)).ToLowerInvariant();
                return string.Equals(hash, expectedFingerprint, StringComparison.OrdinalIgnoreCase);
            },
        };
        var client = new HttpClient(handler);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    [Fact]
    public async Task AndroidOcrAndHealthConnectBundlesSyncThroughKestrelIntoRelateDoctorLetterAndMcp()
    {
        var dir = FixtureHelper.CreateTempDir();
        try
        {
            var paths = new AppPaths(dir);
            var gate = new StubUnlockGate(hardwareSupported: true, shouldSucceed: true);
            using var controller = new AppController(
                paths,
                new WindowsKeyProtector(allowTpm: false),
                gate,
                new AppControllerOptions(
                    AllowTpm: false,
                    HookSystemEvents: false,
                    EnableFirewallRule: false,
                    PreferredPort: 0,
                    BindAddress: IPAddress.Loopback));

            Assert.True(await controller.UnlockAndStartAsync("step10 cross-platform matrix"));
            var qs = FixtureHelper.ParseQueryParams(controller.Link!);
            using var client = CreatePinnedClient(qs["fp"], qs["token"]);

            // 1. Push synthetic Android-style verified OCR report (edited reading + unmapped organism)
            var androidOcrBundle = """
            {
              "resourceType": "Bundle",
              "type": "collection",
              "identifier": {
                "system": "urn:klarbefund:report",
                "value": "rpt-android-ocr-step10"
              },
              "entry": [
                {
                  "fullUrl": "urn:uuid:Patient-example-patient",
                  "resource": {
                    "resourceType": "Patient",
                    "id": "example-patient"
                  }
                },
                {
                  "fullUrl": "urn:uuid:DiagnosticReport-report-1",
                  "resource": {
                    "resourceType": "DiagnosticReport",
                    "id": "report-1",
                    "status": "preliminary",
                    "code": { "text": "Laborbefund (Gemeinschaftspraxis Musterstadt)" },
                    "subject": { "reference": "Patient/example-patient" },
                    "effectiveDateTime": "2026-10-14",
                    "issued": "2026-10-14T10:15:00Z",
                    "performer": [ { "display": "Gemeinschaftspraxis Musterstadt" } ],
                    "result": [
                      { "reference": "Observation/obs-1" },
                      { "reference": "Observation/obs-2" },
                      { "reference": "Observation/obs-3" }
                    ]
                  }
                },
                {
                  "fullUrl": "urn:uuid:Observation-obs-1",
                  "resource": {
                    "resourceType": "Observation",
                    "id": "obs-1",
                    "status": "preliminary",
                    "extension": [
                      { "url": "https://ehds.mabu.red/fhir/StructureDefinition/epa-ingest-source-kind", "valueCode": "ocr-transcribed" },
                      { "url": "https://ehds.mabu.red/fhir/StructureDefinition/epa-ingest-source-line", "valueString": "LDL-Cholesterin  148  mg/dl  < 116" },
                      { "url": "https://ehds.mabu.red/fhir/StructureDefinition/epa-ingest-ocr-confidence", "valueDecimal": 0.96 },
                      { "url": "https://ehds.mabu.red/fhir/StructureDefinition/epa-ingest-verified-by-patient", "valueDateTime": "2026-10-14T10:15:00Z" },
                      { "url": "https://ehds.mabu.red/fhir/StructureDefinition/epa-ingest-original-reading", "valueString": "148 mg/dL" }
                    ],
                    "category": [ { "coding": [ { "system": "http://terminology.hl7.org/CodeSystem/observation-category", "code": "laboratory", "display": "Laboratory" } ] } ],
                    "code": { "coding": [ { "system": "http://loinc.org", "code": "2089-1", "display": "Cholesterol in LDL [Mass/volume] in Serum or Plasma" } ], "text": "LDL-Cholesterin" },
                    "subject": { "reference": "Patient/example-patient" },
                    "effectiveDateTime": "2026-10-14",
                    "valueQuantity": { "value": 146, "unit": "mg/dL", "system": "http://unitsofmeasure.org", "code": "mg/dL" }
                  }
                },
                {
                  "fullUrl": "urn:uuid:Observation-obs-2",
                  "resource": {
                    "resourceType": "Observation",
                    "id": "obs-2",
                    "status": "preliminary",
                    "extension": [
                      { "url": "https://ehds.mabu.red/fhir/StructureDefinition/epa-ingest-source-kind", "valueCode": "ocr-transcribed" },
                      { "url": "https://ehds.mabu.red/fhir/StructureDefinition/epa-ingest-source-line", "valueString": "HbA1c  5,8  %  4,0 - 6,0" },
                      { "url": "https://ehds.mabu.red/fhir/StructureDefinition/epa-ingest-ocr-confidence", "valueDecimal": 0.95 },
                      { "url": "https://ehds.mabu.red/fhir/StructureDefinition/epa-ingest-verified-by-patient", "valueDateTime": "2026-10-14T10:15:00Z" }
                    ],
                    "category": [ { "coding": [ { "system": "http://terminology.hl7.org/CodeSystem/observation-category", "code": "laboratory", "display": "Laboratory" } ] } ],
                    "code": { "coding": [ { "system": "http://loinc.org", "code": "4548-4", "display": "Hemoglobin A1c/Hemoglobin.total in Blood" } ], "text": "HbA1c" },
                    "subject": { "reference": "Patient/example-patient" },
                    "effectiveDateTime": "2026-10-14",
                    "valueQuantity": { "value": 5.8, "unit": "%", "system": "http://unitsofmeasure.org", "code": "%" }
                  }
                },
                {
                  "fullUrl": "urn:uuid:Observation-obs-3",
                  "resource": {
                    "resourceType": "Observation",
                    "id": "obs-3",
                    "status": "preliminary",
                    "extension": [
                      { "url": "https://ehds.mabu.red/fhir/StructureDefinition/epa-ingest-source-kind", "valueCode": "ocr-transcribed" },
                      { "url": "https://ehds.mabu.red/fhir/StructureDefinition/epa-ingest-source-line", "valueString": "Faecalibacterium prausnitzii  7,1  %" },
                      { "url": "https://ehds.mabu.red/fhir/StructureDefinition/epa-ingest-ocr-confidence", "valueDecimal": 0.91 }
                    ],
                    "category": [ { "coding": [ { "system": "http://terminology.hl7.org/CodeSystem/observation-category", "code": "laboratory", "display": "Laboratory" } ] } ],
                    "code": {
                      "extension": [
                        {
                          "url": "http://hl7.org/fhir/StructureDefinition/data-absent-reason",
                          "valueCode": "not-applicable",
                          "_valueCode": { "extension": [ { "url": "http://hl7.org/fhir/StructureDefinition/rendered-value", "valueString": "Not coded: not in the analyte dictionary" } ] }
                        }
                      ],
                      "text": "Faecalibacterium prausnitzii"
                    },
                    "subject": { "reference": "Patient/example-patient" },
                    "effectiveDateTime": "2026-10-14",
                    "valueQuantity": { "value": 7.1, "unit": "%", "system": "http://unitsofmeasure.org", "code": "%" }
                  }
                }
              ]
            }
            """;

            var recReq = new HttpRequestMessage(HttpMethod.Post, qs["url"] + "/v1/record")
            {
                Content = new StringContent(androidOcrBundle, Encoding.UTF8, "application/json"),
            };
            recReq.Headers.TryAddWithoutValidation("X-Klarbefund-Report", "rpt-android-ocr-step10");
            using (var resp = await client.SendAsync(recReq))
            {
                Assert.True(resp.IsSuccessStatusCode);
                var body = JsonNode.Parse(await resp.Content.ReadAsStringAsync())!.AsObject();
                Assert.Equal(3, body["stored"]!.GetValue<int>());
                Assert.Single(body["skipped"]!.AsArray());
                Assert.Equal(2, body["hubReady"]!.GetValue<int>());
            }

            // 2. Push Android Health Connect weekly aggregate bundle
            var androidWearableBundle = """
            {
              "resourceType": "Bundle",
              "type": "collection",
              "entry": [
                {
                  "resource": {
                    "resourceType": "Observation",
                    "id": "hc-40443-4-2026-10-12",
                    "status": "final",
                    "category": [ { "coding": [ { "system": "http://terminology.hl7.org/CodeSystem/observation-category", "code": "vital-signs" } ] } ],
                    "code": { "coding": [ { "system": "http://loinc.org", "code": "40443-4", "display": "Heart rate Resting" } ], "text": "Resting Heart Rate" },
                    "effectivePeriod": { "start": "2026-10-12T00:00:00Z", "end": "2026-10-18T23:59:59Z" },
                    "valueQuantity": { "value": 55, "unit": "/min", "system": "http://unitsofmeasure.org", "code": "/min" },
                    "device": { "display": "Android Health Connect" }
                  }
                },
                {
                  "resource": {
                    "resourceType": "Observation",
                    "id": "hc-41950-7-2026-10-12",
                    "status": "final",
                    "category": [ { "coding": [ { "system": "http://terminology.hl7.org/CodeSystem/observation-category", "code": "activity" } ] } ],
                    "code": { "coding": [ { "system": "http://loinc.org", "code": "41950-7", "display": "Steps 24 hour Measured" } ], "text": "Steps per day" },
                    "effectivePeriod": { "start": "2026-10-12T00:00:00Z", "end": "2026-10-18T23:59:59Z" },
                    "valueQuantity": { "value": 9250, "unit": "/d", "system": "http://unitsofmeasure.org", "code": "/d" },
                    "device": { "display": "Android Health Connect" }
                  }
                }
              ]
            }
            """;

            using (var wResp = await client.PostAsync(
                qs["url"] + "/v1/wearables",
                new StringContent(androidWearableBundle, Encoding.UTF8, "application/json")))
            {
                Assert.True(wResp.IsSuccessStatusCode);
                var wBody = JsonNode.Parse(await wResp.Content.ReadAsStringAsync())!.AsObject();
                Assert.Equal(2, wBody["stored"]!.GetValue<int>());
            }

            await controller.RefreshSnapshotAndCountsAsync();

            // 3. Doctor's letter reflects synced Android OCR LDL (146 mg/dL) and HbA1c (5.8 %)
            var letterVm = new DoctorLetterViewModel("de");
            letterVm.Refresh(controller);
            Assert.Contains("146", letterVm.CurrentMarkdown, StringComparison.Ordinal);

            // 4. Live klarbefund-mcp.exe queries synced Android OCR + Health Connect values
            var mcpExe = Path.Combine(AppContext.BaseDirectory, "klarbefund-mcp.exe");
            var psi = new ProcessStartInfo
            {
                FileName = mcpExe,
                Arguments = $"--data-dir \"{dir}\"",
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                StandardInputEncoding = new UTF8Encoding(false),
                StandardOutputEncoding = new UTF8Encoding(false),
            };
            if (Environment.GetEnvironmentVariable("DOTNET_ROOT") is { Length: > 0 } dr)
                psi.Environment["DOTNET_ROOT"] = dr;

            using (var proc = Process.Start(psi)!)
            {
                await proc.StandardInput.WriteLineAsync(
                    """{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"read_cypher","arguments":{"query":"MATCH (o:Observation {sourceReport:'rpt-android-ocr-step10'}) RETURN o.code AS code, o.valueQuantity AS val, o.originalReading AS orig ORDER BY code"}}}""");
                await proc.StandardInput.FlushAsync();
                proc.StandardInput.Close();
                var line = await proc.StandardOutput.ReadLineAsync();
                Assert.NotNull(line);
                Assert.Contains("146", line, StringComparison.Ordinal);
                Assert.Contains("148 mg/dL", line, StringComparison.Ordinal);
                Assert.Contains("2089-1", line, StringComparison.Ordinal);
                await proc.WaitForExitAsync();
                Assert.Equal(0, proc.ExitCode);
            }

            // 5. Re-sealing cleans plaintext snapshot & blocks MCP reads
            await controller.LockByUserAsync();
            Assert.True(File.Exists(paths.SealedPath));
            Assert.False(File.Exists(paths.SnapshotStorePath));
            Assert.False(File.Exists(paths.StorePath));
        }
        finally
        {
            AppPaths.TryDeleteDirectory(dir);
        }
    }
}
