#nullable enable

using System.Diagnostics;
using System.IO.Compression;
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

public sealed class Step5AndMcpTests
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

    private static async Task<AppController> CreateSeededUnlockedControllerAsync(string dir)
    {
        var paths = new AppPaths(dir);
        var gate = new StubUnlockGate(hardwareSupported: true, shouldSucceed: true);
        var controller = new AppController(
            paths,
            new WindowsKeyProtector(allowTpm: false),
            gate,
            new AppControllerOptions(
                AllowTpm: false,
                HookSystemEvents: false,
                EnableFirewallRule: false,
                PreferredPort: 0,
                BindAddress: IPAddress.Loopback,
                AutoPollInbox: false));

        Assert.True(await controller.UnlockAndStartAsync("step5 test"));
        var qs = FixtureHelper.ParseQueryParams(controller.Link!);
        using var client = CreatePinnedClient(qs["fp"], qs["token"]);

        var bundleFiles = Directory.GetFiles(Path.Combine(FixtureHelper.RepoRoot, "fixtures", "fhir"), "*.json")
            .OrderBy(p => p, StringComparer.Ordinal)
            .ToArray();
        foreach (var path in bundleFiles)
        {
            var payload = await File.ReadAllBytesAsync(path);
            var req = new HttpRequestMessage(HttpMethod.Post, qs["url"] + "/v1/record")
            {
                Content = new ByteArrayContent(payload),
            };
            req.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
            using var resp = await client.SendAsync(req);
            Assert.True(resp.IsSuccessStatusCode, $"Expected 2xx for /v1/record, got {resp.StatusCode}");
        }

        var wearableBytes = await File.ReadAllBytesAsync(FixtureHelper.WearablesPath);
        var wReq = new HttpRequestMessage(HttpMethod.Post, qs["url"] + "/v1/wearables")
        {
            Content = new ByteArrayContent(wearableBytes),
        };
        wReq.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        using var wResp = await client.SendAsync(wReq);
        Assert.True(wResp.IsSuccessStatusCode, $"Expected 2xx for /v1/wearables, got {wResp.StatusCode}");

        await controller.RefreshSnapshotAndCountsAsync();
        return controller;
    }

    [Fact]
    public async Task StdioMcpServerEnforcesProtocolSecurityAndInboxRoundTrip()
    {
        var dir = FixtureHelper.CreateTempDir();
        try
        {
            using var controller = await CreateSeededUnlockedControllerAsync(dir);
            var mcpExe = Path.Combine(AppContext.BaseDirectory, "klarbefund-mcp.exe");
            Assert.True(File.Exists(mcpExe), $"Expected klarbefund-mcp.exe at {mcpExe}");

            var psi = new ProcessStartInfo
            {
                FileName = mcpExe,
                Arguments = $"--data-dir \"{dir}\"",
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                StandardInputEncoding = new UTF8Encoding(false),
                StandardOutputEncoding = new UTF8Encoding(false),
            };
            var dotnetRoot = Environment.GetEnvironmentVariable("DOTNET_ROOT");
            if (!string.IsNullOrEmpty(dotnetRoot))
                psi.Environment["DOTNET_ROOT"] = dotnetRoot;

            using var proc = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start klarbefund-mcp.exe");

            async Task<JsonObject> SendRpcAsync(string jsonLine)
            {
                await proc.StandardInput.WriteLineAsync(jsonLine);
                await proc.StandardInput.FlushAsync();
                var respLine = await proc.StandardOutput.ReadLineAsync();
                Assert.False(string.IsNullOrWhiteSpace(respLine));
                return JsonNode.Parse(respLine!)!.AsObject();
            }

            // 1. Discover & Initialize across protocol versions + -32022 check
            var disc = await SendRpcAsync("""{"jsonrpc":"2.0","id":1,"method":"server/discover","params":{}}""");
            Assert.Equal(8, disc["result"]!["tools"]!.GetValue<int>());
            Assert.Equal(28, disc["result"]!["prompts"]!.GetValue<int>());
            Assert.Equal(8, disc["result"]!["resources"]!.GetValue<int>());

            var init = await SendRpcAsync("""{"jsonrpc":"2.0","id":2,"method":"initialize","params":{"protocolVersion":"2026-07-28","clientInfo":{"name":"test","version":"1"}}}""");
            Assert.Equal("2026-07-28", init["result"]!["protocolVersion"]!.GetValue<string>());

            var badMeta = await SendRpcAsync("""{"jsonrpc":"2.0","id":3,"method":"ping","params":{"_meta":{"modelcontextprotocol.io/protocolVersion":"2020-01-01"}}}""");
            Assert.Equal(-32022, badMeta["error"]!["code"]!.GetValue<int>());

            // 2. Tools, 28 prompts across 6 groups, and 8 resources
            var toolsResp = await SendRpcAsync("""{"jsonrpc":"2.0","id":4,"method":"tools/list","params":{}}""");
            Assert.Equal(8, toolsResp["result"]!["tools"]!.AsArray().Count);
            Assert.Equal(3600000, toolsResp["result"]!["_meta"]!["cacheHint"]!["ttlMs"]!.GetValue<int>());

            var promptsResp = await SendRpcAsync("""{"jsonrpc":"2.0","id":5,"method":"prompts/list","params":{}}""");
            Assert.Equal(28, promptsResp["result"]!["prompts"]!.AsArray().Count);

            var promptGet = await SendRpcAsync("""{"jsonrpc":"2.0","id":6,"method":"prompts/get","params":{"name":"anamnesis-doctor-letter-specialist","arguments":{"risk":"cardiovascular","language":"de"}}}""");
            var promptText = promptGet["result"]!["messages"]![0]!["content"]!["text"]!.GetValue<string>();
            Assert.Contains("cardiovascular", promptText, StringComparison.Ordinal);

            var resList = await SendRpcAsync("""{"jsonrpc":"2.0","id":7,"method":"resources/list","params":{}}""");
            Assert.Equal(8, resList["result"]!["resources"]!.AsArray().Count);

            var resRead = await SendRpcAsync("""{"jsonrpc":"2.0","id":8,"method":"resources/read","params":{"uri":"klarbefund://guide/security"}}""");
            Assert.Contains("AES-256-GCM", resRead["result"]!["contents"]![0]!["text"]!.GetValue<string>(), StringComparison.Ordinal);

            // 3. Schema + read_cypher + write rejection
            var schemaCall = await SendRpcAsync("""{"jsonrpc":"2.0","id":9,"method":"tools/call","params":{"name":"get_schema","arguments":{}}}""");
            Assert.False(schemaCall["result"]!["isError"]!.GetValue<bool>());
            Assert.Contains("DiagnosticReport", schemaCall["result"]!["content"]![0]!["text"]!.GetValue<string>(), StringComparison.Ordinal);

            var cypherRead = await SendRpcAsync("""{"jsonrpc":"2.0","id":10,"method":"tools/call","params":{"name":"read_cypher","arguments":{"query":"MATCH (o:Observation) WHERE o.duplicateOf IS NULL RETURN count(o) AS n"}}}""");
            Assert.False(cypherRead["result"]!["isError"]!.GetValue<bool>());

            var cypherWrite = await SendRpcAsync("""{"jsonrpc":"2.0","id":11,"method":"tools/call","params":{"name":"read_cypher","arguments":{"query":"CREATE (x:ShouldNotExist {id: '1'}) RETURN x"}}}""");
            Assert.True(cypherWrite["result"]!["isError"]!.GetValue<bool>());
            Assert.Contains("refused", cypherWrite["result"]!["content"]![0]!["text"]!.GetValue<string>(), StringComparison.OrdinalIgnoreCase);

            // 4. Doctor letter + Anamnesis Plan + Protocols via MCP
            var letterCall = await SendRpcAsync("""{"jsonrpc":"2.0","id":12,"method":"tools/call","params":{"name":"doctor_letter","arguments":{"variant":"specialist","risk":"cardiovascular","detail":"brief","language":"de"}}}""");
            Assert.False(letterCall["result"]!["isError"]!.GetValue<bool>());
            Assert.Contains("Herz-Kreislauf", letterCall["result"]!["content"]![0]!["text"]!.GetValue<string>(), StringComparison.Ordinal);

            var planCall = await SendRpcAsync("""{"jsonrpc":"2.0","id":13,"method":"tools/call","params":{"name":"anamnesis_plan","arguments":{"language":"en"}}}""");
            Assert.False(planCall["result"]!["isError"]!.GetValue<bool>());

            var protoCall = await SendRpcAsync("""{"jsonrpc":"2.0","id":14,"method":"tools/call","params":{"name":"anamnesis_protocols","arguments":{"language":"de"}}}""");
            Assert.False(protoCall["result"]!["isError"]!.GetValue<bool>());

            // 5. Queue confirmed writes -> Inbox -> AppController applies -> verify stored
            var qAnam = await SendRpcAsync("""{"jsonrpc":"2.0","id":15,"method":"tools/call","params":{"name":"save_anamnesis_answers","arguments":{"answers":{"smoking":"never"},"source":"mcp-test"}}}""");
            Assert.False(qAnam["result"]!["isError"]!.GetValue<bool>());

            var qProto = await SendRpcAsync("""{"jsonrpc":"2.0","id":16,"method":"tools/call","params":{"name":"save_protocol_answers","arguments":{"protocol":"phq-2","answers":{"phq2-1":"0","phq2-2":"1"},"source":"mcp-test"}}}""");
            Assert.False(qProto["result"]!["isError"]!.GetValue<bool>());

            var qAssess = await SendRpcAsync("""{"jsonrpc":"2.0","id":17,"method":"tools/call","params":{"name":"save_assessment","arguments":{"title":"MCP Reading","summary":"Reviewed values.","protocols":["phq-2"],"findings":[{"kind":"ask-doctor","severity":"info","title":"Confirm statin target","text":"Check LDL goal.","risks":["cardiovascular"]}]}}}""");
            Assert.False(qAssess["result"]!["isError"]!.GetValue<bool>());

            var applied = controller.ApplyInboxNow();
            Assert.Equal(3, applied.Applied);
            Assert.Equal(1, applied.AnamnesisResponses);
            Assert.Equal(1, applied.ProtocolResponses);
            Assert.Equal(1, applied.AssessmentsStored);
            await controller.RefreshSnapshotAndCountsAsync();

            var letterAfter = await SendRpcAsync("""{"jsonrpc":"2.0","id":18,"method":"tools/call","params":{"name":"doctor_letter","arguments":{"variant":"gp","detail":"full","language":"en"}}}""");
            var letterText = letterAfter["result"]!["content"]![0]!["text"]!.GetValue<string>();
            Assert.Contains("MCP Reading", letterText, StringComparison.Ordinal);

            // 6. Stale / missing heartbeat refuses tool calls when app is locked
            await controller.LockByUserAsync();
            var lockedCall = await SendRpcAsync("""{"jsonrpc":"2.0","id":19,"method":"tools/call","params":{"name":"get_schema","arguments":{}}}""");
            Assert.True(lockedCall["result"]!["isError"]!.GetValue<bool>());

            proc.StandardInput.Close();
            await proc.WaitForExitAsync();
            Assert.Equal(0, proc.ExitCode);
        }
        finally
        {
            AppPaths.TryDeleteDirectory(dir);
        }
    }

    [Fact]
    public async Task ViewModelsAiClientsAndSkillAndMcpbBundlesWork()
    {
        var dir = FixtureHelper.CreateTempDir();
        try
        {
            using var controller = await CreateSeededUnlockedControllerAsync(dir);

            // DoctorLetterViewModel
            var letterVm = new DoctorLetterViewModel("de");
            var risks = letterVm.Refresh(controller);
            Assert.NotEmpty(risks);
            Assert.Contains("Arztbrief", letterVm.CurrentHtml, StringComparison.Ordinal);

            letterVm.SelectedRiskId = "cardiovascular";
            letterVm.Detail = DoctorLetterDetail.Full;
            letterVm.Language = "en";
            letterVm.Refresh(controller);
            Assert.Contains("Cardiovascular disease", letterVm.CurrentMarkdown, StringComparison.Ordinal);

            // AnamnesisWorkspaceState
            var anamState = AnamnesisWorkspaceState.Load(controller, "en");
            Assert.NotEmpty(anamState.Protocols);
            var tobacco = anamState.Protocols.Single(p => p.Id == "tobacco");
            var amountItem = tobacco.Items.First(i => i.EnableWhen is { Count: > 0 });

            anamState.SetSingleOption("tobacco", "smoking", "never");
            Assert.False(amountItem.IsEnabled(anamState.GetScopeCodeMap("tobacco")));
            anamState.SetSingleOption("tobacco", "smoking", "current");
            Assert.True(amountItem.IsEnabled(anamState.GetScopeCodeMap("tobacco")));

            var saveUi = controller.StoreAnamnesisFromUi(new Dictionary<string, object?> { ["smoking"] = "former" });
            Assert.Equal(true, saveUi["ok"]);

            // SkillBundle zip export
            var skillZip = Path.Combine(dir, "klarbefund-anamnesis.zip");
            SkillBundle.WriteZip(skillZip);
            using (var z = ZipFile.OpenRead(skillZip))
            {
                var entry = z.GetEntry(SkillBundle.ZipEntryName);
                Assert.NotNull(entry);
            }

            // Claude config merge + write + backup + .mcpb bundle
            var mcpExe = Path.Combine(AppContext.BaseDirectory, "klarbefund-mcp.exe");
            var cfgPath = Path.Combine(dir, "Claude", "claude_desktop_config.json");
            Directory.CreateDirectory(Path.GetDirectoryName(cfgPath)!);
            File.WriteAllText(cfgPath, """{"mcpServers":{"other":{"command":"other.exe"}}}""");
            AiClientsSetup.WriteClaudeDesktopConfig(mcpExe, cfgPath);
            Assert.True(File.Exists(cfgPath + ".bak"));
            var writtenJson = File.ReadAllText(cfgPath);
            Assert.Contains("other.exe", writtenJson, StringComparison.Ordinal);
            Assert.Contains("klarbefund-health", writtenJson, StringComparison.Ordinal);

            var localInfo = AiClientsSetup.GetInfo(AiClientKind.Local, mcpExe, "de");
            Assert.StartsWith("lmstudio://add_mcp?", localInfo.DeepLinkUri, StringComparison.Ordinal);

            var mcpbPath = Path.Combine(dir, "Klarbefund.mcpb");
            AiClientsSetup.BuildMcpbArchive(mcpExe, mcpbPath);
            var unpackedDir = Path.Combine(dir, "unpacked-mcpb");
            ZipFile.ExtractToDirectory(mcpbPath, unpackedDir);
            Assert.True(File.Exists(Path.Combine(unpackedDir, "manifest.json")));
            Assert.Contains("win32", File.ReadAllText(Path.Combine(unpackedDir, "manifest.json")), StringComparison.Ordinal);

            var unpackedExe = Path.Combine(unpackedDir, "server", "klarbefund-mcp.exe");
            Assert.True(File.Exists(unpackedExe));

            var mcpbPsi = new ProcessStartInfo
            {
                FileName = unpackedExe,
                Arguments = $"--data-dir \"{dir}\"",
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                StandardInputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true), // Also verify BOM tolerance
                StandardOutputEncoding = new UTF8Encoding(false),
            };
            if (Environment.GetEnvironmentVariable("DOTNET_ROOT") is { Length: > 0 } dr)
                mcpbPsi.Environment["DOTNET_ROOT"] = dr;

            using (var mcpbProc = Process.Start(mcpbPsi)!)
            {
                await mcpbProc.StandardInput.WriteLineAsync("""{"jsonrpc":"2.0","id":99,"method":"tools/call","params":{"name":"get_schema","arguments":{}}}""");
                await mcpbProc.StandardInput.FlushAsync();
                mcpbProc.StandardInput.Close();
                var outLine = await mcpbProc.StandardOutput.ReadLineAsync();
                Assert.Contains("DiagnosticReport", outLine ?? string.Empty, StringComparison.Ordinal);
                await mcpbProc.WaitForExitAsync();
                Assert.Equal(0, mcpbProc.ExitCode);
            }
        }
        finally
        {
            AppPaths.TryDeleteDirectory(dir);
        }
    }
}
