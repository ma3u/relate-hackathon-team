#nullable enable

using System.IO.Compression;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Klarbefund.Windows.AppCore;

public enum AiClientKind
{
    Claude,
    ChatGpt,
    Gemini,
    Local,
}

public sealed record AiClientInfo(
    AiClientKind Kind,
    string DisplayName,
    string PrivacyHeadline,
    string SetupHint,
    string PrimaryActionLabel,
    string? SetupCommand,
    string McpServersJson,
    string? DeepLinkUri,
    string ConfigPathDisplay);

/// <summary>
/// Generates Windows AI client setup commands, config patches, <c>.mcpb</c> Desktop Extensions,
/// and bundles the <c>klarbefund-anamnesis</c> Skill archive from repository assets.
/// </summary>
public static class AiClientsSetup
{
    public static string ResolveMcpExePath()
    {
        var bundled = Path.Combine(AppContext.BaseDirectory, "klarbefund-mcp.exe");
        if (File.Exists(bundled))
            return bundled;

        // Dev fallback when running from bin/ or AppCore tests
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var release = Path.Combine(dir.FullName, "apps", "windows", "Klarbefund.Mcp", "bin", "Release", "net10.0-windows10.0.19041.0", "win-x64", "klarbefund-mcp.exe");
            if (File.Exists(release)) return release;
            var anyCpuRelease = Path.Combine(dir.FullName, "apps", "windows", "Klarbefund.Mcp", "bin", "Release", "net10.0-windows10.0.19041.0", "klarbefund-mcp.exe");
            if (File.Exists(anyCpuRelease)) return anyCpuRelease;
            dir = dir.Parent;
        }

        return bundled;
    }

    public const string McpAliasName = "klarbefund-mcp.exe";

    /// <summary>
    /// The command AI clients get: for the packaged app, its App Execution Alias
    /// (<c>%LOCALAPPDATA%\Microsoft\WindowsApps\klarbefund-mcp.exe</c>, declared in Package.appxmanifest),
    /// which stays put across updates while the versioned WindowsApps folder does not; otherwise
    /// the executable itself. The <c>.mcpb</c> archive still packs the real files (ResolveMcpExePath).
    /// </summary>
    public static string ResolveMcpLaunchPath() =>
        McpLaunchPath(
            AppPaths.CurrentPackageFamilyName(),
            ResolveMcpExePath(),
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            File.Exists);

    public static string McpLaunchPath(
        string? packageFamilyName, string bundledExePath, string localAppData, Func<string, bool> exists)
    {
        if (packageFamilyName is null || string.IsNullOrEmpty(localAppData))
            return bundledExePath;
        var alias = Path.Combine(localAppData, "Microsoft", "WindowsApps", McpAliasName);
        // The person can turn the alias off in Settings → Apps → App execution aliases.
        return exists(alias) ? alias : bundledExePath;
    }

    public static string ClaudeDesktopConfigPath() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Claude", "claude_desktop_config.json");

    public static AiClientInfo GetInfo(AiClientKind kind, string? mcpExePath = null, string languageCode = "en")
    {
        var exe = string.IsNullOrWhiteSpace(mcpExePath) ? ResolveMcpLaunchPath() : mcpExePath;
        var de = string.Equals(languageCode, "de", StringComparison.OrdinalIgnoreCase);

        var serverEntry = new JsonObject
        {
            ["command"] = exe,
            ["args"] = new JsonArray(),
        };
        var mcpJsonObj = new JsonObject
        {
            ["mcpServers"] = new JsonObject
            {
                [McpCatalog.ServerName] = serverEntry.DeepClone(),
            },
        };
        var mcpJson = mcpJsonObj.ToJsonString(new JsonSerializerOptions { WriteIndented = true });

        var lmConfigBase64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(serverEntry.ToJsonString()));
        var lmLink = $"lmstudio://add_mcp?name={Uri.EscapeDataString(McpCatalog.ServerName)}&config={Uri.EscapeDataString(lmConfigBase64)}";

        var cloudPrivacy = de
            ? "MCP läuft lokal über stdio, aber Anfragen und abgefragte Zeilen gehen per TLS an den gewählten Cloud-Anbieter."
            : "MCP runs locally over stdio, but query rows your AI reads are sent over TLS to that provider's API.";

        var localPrivacy = de
            ? "100 % lokal auf diesem PC: Mit LM Studio oder Ollama und einem lokalen Modell verlassen keine Zeilen Ihren Rechner."
            : "100% local on this PC: with LM Studio or Ollama and a local model, zero query rows leave your computer.";

        return kind switch
        {
            AiClientKind.Claude => new AiClientInfo(
                kind,
                "Claude Desktop",
                cloudPrivacy,
                de
                    ? "Speichern Sie die Windows-Erweiterung (.mcpb) für einen Doppelklick in Claude Desktop oder schreiben Sie die Konfiguration direkt (Sicherung wird angelegt)."
                    : "Save the Windows Desktop Extension (.mcpb) to double-click into Claude Desktop, or write the MCP server config directly (with automatic .bak backup).",
                de ? "Claude-Konfiguration schreiben" : "Write Claude config",
                null,
                mcpJson,
                null,
                ClaudeDesktopConfigPath()),
            AiClientKind.ChatGpt => new AiClientInfo(
                kind,
                "ChatGPT / Codex",
                cloudPrivacy,
                de
                    ? "Führen Sie den Befehl in PowerShell aus oder fügen Sie den TOML-Block in ~/.codex/config.toml ein."
                    : "Run this command in PowerShell or add the server entry to %USERPROFILE%\\.codex\\config.toml.",
                de ? "Einrichtungsbefehl kopieren" : "Copy setup command",
                $"codex mcp add {McpCatalog.ServerName} -- \"{exe}\"",
                mcpJson,
                null,
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex", "config.toml")),
            AiClientKind.Gemini => new AiClientInfo(
                kind,
                "Gemini CLI",
                cloudPrivacy,
                de
                    ? "Registrieren Sie klarbefund-health in Gemini CLI über PowerShell oder über ~/.gemini/settings.json."
                    : "Register klarbefund-health in Gemini CLI via PowerShell or %USERPROFILE%\\.gemini\\settings.json.",
                de ? "Einrichtungsbefehl kopieren" : "Copy setup command",
                $"gemini mcp add -s user {McpCatalog.ServerName} \"{exe}\"",
                mcpJson,
                null,
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".gemini", "settings.json")),
            _ => new AiClientInfo(
                AiClientKind.Local,
                "LM Studio / Local",
                localPrivacy,
                de
                    ? "Öffnen Sie den Link in LM Studio oder kopieren Sie das mcpServers-JSON für Ihr lokales MCP-Frontend (LM Studio / Ollama)."
                    : "Open directly in LM Studio or copy the mcpServers JSON for your local LLM client (LM Studio / Ollama).",
                de ? "In LM Studio öffnen" : "Open in LM Studio",
                null,
                mcpJson,
                lmLink,
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".lmstudio", "mcp.json")),
        };
    }

    public static string MergeClaudeConfigJson(string? existingJson, string mcpExePath)
    {
        JsonObject root;
        if (string.IsNullOrWhiteSpace(existingJson))
        {
            root = new JsonObject();
        }
        else
        {
            var parsed = JsonNode.Parse(existingJson);
            if (parsed is not JsonObject obj)
                throw new InvalidOperationException("Existing Claude config JSON must have a top-level object.");
            root = obj;
        }

        if (root["mcpServers"] is not JsonObject servers)
        {
            servers = new JsonObject();
            root["mcpServers"] = servers;
        }

        servers[McpCatalog.ServerName] = new JsonObject
        {
            ["command"] = mcpExePath,
            ["args"] = new JsonArray(),
        };

        return root.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }

    public static string WriteClaudeDesktopConfig(string mcpExePath, string? configPath = null)
    {
        var path = configPath ?? ClaudeDesktopConfigPath();
        var dir = Path.GetDirectoryName(path)
            ?? throw new InvalidOperationException("Invalid Claude config path.");
        Directory.CreateDirectory(dir);

        string? existing = null;
        if (File.Exists(path))
        {
            existing = File.ReadAllText(path, Encoding.UTF8);
            File.Copy(path, path + ".bak", overwrite: true);
        }

        var merged = MergeClaudeConfigJson(existing, mcpExePath);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, merged, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        File.Move(tmp, path, overwrite: true);
        return path;
    }

    /// <summary>
    /// Creates a Windows <c>.mcpb</c> Desktop Extension zip bundle for Claude Desktop containing
    /// <c>manifest.json</c> (targeting <c>win32</c>) and <c>server/klarbefund-mcp.exe</c> plus runtime dependencies.
    /// </summary>
    public static void BuildMcpbArchive(string mcpExePath, string destinationPath)
    {
        if (!File.Exists(mcpExePath))
            throw new FileNotFoundException("klarbefund-mcp.exe was not found.", mcpExePath);

        var sourceDir = Path.GetDirectoryName(mcpExePath)
            ?? throw new InvalidOperationException("Missing MCP executable directory.");

        var manifest = new JsonObject
        {
            ["manifest_version"] = "0.3",
            ["name"] = "klarbefund-health-graph",
            ["display_name"] = McpCatalog.ServerTitle,
            ["version"] = "1.0.0",
            ["description"] = "Read-only local health graph in Neo4j Relate (labs, wearables, guidelines, anamnesis).",
            ["author"] = new JsonObject { ["name"] = "Klarbefund" },
            ["server"] = new JsonObject
            {
                ["type"] = "binary",
                ["entry_point"] = "server/klarbefund-mcp.exe",
                ["mcp_config"] = new JsonObject
                {
                    ["command"] = "${__dirname}/server/klarbefund-mcp.exe",
                    ["args"] = new JsonArray(),
                },
            },
            ["compatibility"] = new JsonObject
            {
                ["platforms"] = new JsonArray("win32"),
            },
        };

        var destDir = Path.GetDirectoryName(destinationPath);
        if (!string.IsNullOrEmpty(destDir))
            Directory.CreateDirectory(destDir);

        var tmp = destinationPath + ".tmp";
        if (File.Exists(tmp)) File.Delete(tmp);

        using (var zip = ZipFile.Open(tmp, ZipArchiveMode.Create))
        {
            var seenEntries = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var manifestEntry = zip.CreateEntry("manifest.json", CompressionLevel.Optimal);
            using (var s = manifestEntry.Open())
            using (var w = new StreamWriter(s, new UTF8Encoding(false)))
                w.Write(manifest.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            seenEntries.Add("manifest.json");

            AddFile(zip, seenEntries, mcpExePath, "server/klarbefund-mcp.exe");
            foreach (var sidecarExt in new[] { "klarbefund-mcp.dll", "klarbefund-mcp.deps.json", "klarbefund-mcp.runtimeconfig.json" })
            {
                var sidecarPath = Path.Combine(sourceDir, sidecarExt);
                if (File.Exists(sidecarPath))
                    AddFile(zip, seenEntries, sidecarPath, "server/" + sidecarExt);
            }

            foreach (var dll in Directory.GetFiles(sourceDir, "*.dll", SearchOption.TopDirectoryOnly))
            {
                var name = Path.GetFileName(dll);
                if (name.StartsWith("Klarbefund", StringComparison.OrdinalIgnoreCase)
                    || name.StartsWith("Relate", StringComparison.OrdinalIgnoreCase)
                    || name.StartsWith("Neo4j", StringComparison.OrdinalIgnoreCase)
                    || name.StartsWith("QRCoder", StringComparison.OrdinalIgnoreCase))
                {
                    AddFile(zip, seenEntries, dll, "server/" + name);
                }
            }

            var nativeDir = Path.Combine(sourceDir, "runtimes", "win-x64", "native");
            if (Directory.Exists(nativeDir))
            {
                foreach (var nativeFile in Directory.GetFiles(nativeDir, "relate_ffi.dll", SearchOption.TopDirectoryOnly))
                    AddFile(zip, seenEntries, nativeFile, "server/runtimes/win-x64/native/" + Path.GetFileName(nativeFile));
            }
            else if (File.Exists(Path.Combine(sourceDir, "relate_ffi.dll")))
            {
                AddFile(zip, seenEntries, Path.Combine(sourceDir, "relate_ffi.dll"), "server/relate_ffi.dll");
            }
        }

        File.Move(tmp, destinationPath, overwrite: true);
    }

    private static void AddFile(ZipArchive zip, HashSet<string> seenEntries, string sourcePath, string entryPath)
    {
        if (!seenEntries.Add(entryPath))
            return;
        zip.CreateEntryFromFile(sourcePath, entryPath, CompressionLevel.Optimal);
    }

    public static IReadOnlyList<(string TitleEn, string TitleDe, string PromptEn, string PromptDe)> SampleQuestions { get; } =
    [
        (
            "What is in it?",
            "Was ist im Graphen?",
            "Using klarbefund-health: what is in my health graph? Count the kinds of data, the sources and the time span.",
            "Mit klarbefund-health: Was ist in meinem Gesundheitsgraphen? Zähle Datenarten, Quellen und den Zeitraum."
        ),
        (
            "Scores with their evidence",
            "Risikoscores mit Belegen",
            "What risk scores are stored for me? For each one, show the lab values it was calculated from, with their dates.",
            "Welche Risikoscores sind für mich gespeichert? Zeige zu jedem die verwendeten Laborwerte mit Datum."
        ),
        (
            "Official vs optimal",
            "Leitlinie vs. Optimalbereich",
            "Which of my latest lab values are outside the official guideline range, and which are inside it but not optimal? Use the ReferenceRange nodes, and name the health risk each one is a marker of.",
            "Welche meiner neuesten Laborwerte liegen außerhalb des Leitlinienbereichs, und welche darin, aber nicht optimal? Nutze die ReferenceRange-Knoten."
        ),
        (
            "Wearables meet the lab",
            "Wearables & Laborwerte",
            "How did my resting heart rate and HRV develop over the last year, and how do they line up with my lab report dates?",
            "Wie haben sich Ruhepuls und HRV im letzten Jahr entwickelt, und wie passen sie zu den Daten meiner Laborbefunde?"
        ),
    ];
}

/// <summary>
/// Exports the bundled <c>klarbefund-anamnesis</c> Skill as a clean zip archive with
/// <c>klarbefund-anamnesis/SKILL.md</c> at the zip root, ready for Claude Desktop Settings → Capabilities → Upload skill.
/// </summary>
public static class SkillBundle
{
    public const string ResourceName = "Klarbefund.Assets.klarbefund-anamnesis.SKILL.md";
    public const string ZipEntryName = "klarbefund-anamnesis/SKILL.md";
    public const string DefaultFileName = "klarbefund-anamnesis.zip";

    public static string ReadSkillMarkdown()
    {
        var asm = Assembly.GetExecutingAssembly();
        using var stream = asm.GetManifestResourceStream(ResourceName)
            ?? throw new FileNotFoundException($"Embedded skill resource '{ResourceName}' was not found.");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    public static void WriteZip(string destinationPath)
    {
        var markdown = ReadSkillMarkdown();
        var dir = Path.GetDirectoryName(destinationPath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        var tmp = destinationPath + ".tmp";
        if (File.Exists(tmp)) File.Delete(tmp);

        using (var zip = ZipFile.Open(tmp, ZipArchiveMode.Create))
        {
            var entry = zip.CreateEntry(ZipEntryName, CompressionLevel.Optimal);
            using var s = entry.Open();
            using var w = new StreamWriter(s, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            w.Write(markdown);
        }

        File.Move(tmp, destinationPath, overwrite: true);
    }
}
