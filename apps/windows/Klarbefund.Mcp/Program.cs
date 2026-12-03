#nullable enable

using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Klarbefund.Windows.AppCore;
using Klarbefund.Windows.HealthGraph;

namespace Klarbefund.Windows.Mcp;

public static partial class Program
{
    private static readonly string[] SupportedProtocolVersions =
    [
        "2026-07-28",
        "2025-11-25",
        "2025-06-18",
        "2025-03-26",
        "2024-11-05",
    ];

    private static readonly TimeSpan HeartbeatMaxAge = TimeSpan.FromSeconds(20);
    private const int MaxCypherRows = 500;

    [GeneratedRegex(@"'(?:\\.|[^'\\])*'|""(?:\\.|[^""\\])*""|//[^\r\n]*|/\*[\s\S]*?\*/", RegexOptions.Compiled)]
    private static partial Regex CypherLiteralOrCommentRegex();

    [GeneratedRegex(@"\b(CREATE|MERGE|SET|DELETE|DETACH|REMOVE|DROP|ALTER|LOAD|COPY|CALL|FOREACH|APOC|ADMIN|IMPORT)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex CypherWriteClauseRegex();

    public static int Main(string[] args)
    {
        Environment.SetEnvironmentVariable("RELATE_TELEMETRY", "0");
        Environment.SetEnvironmentVariable("DO_NOT_TRACK", "1");

        Console.InputEncoding = Encoding.UTF8;
        Console.OutputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

        var dataDir = ResolveDataDir(args);
        var paths = new AppPaths(dataDir);
        var server = new McpStdioServer(paths);

        string? line;
        while ((line = Console.In.ReadLine()) is not null)
        {
            line = line.TrimStart('\uFEFF');
            if (string.IsNullOrWhiteSpace(line))
                continue;

            var response = server.HandleLine(line);
            if (response is not null)
            {
                Console.Out.WriteLine(response);
                Console.Out.Flush();
            }
        }

        return 0;
    }

    private static string? ResolveDataDir(string[] args)
    {
        for (var i = 0; i < args.Length - 1; i++)
        {
            if (args[i] == "--data-dir")
                return args[i + 1];
        }
        return Environment.GetEnvironmentVariable("KLARBEFUND_DATA_DIR");
    }

    internal sealed class McpStdioServer(AppPaths paths)
    {
        public string? HandleLine(string rawJson)
        {
            JsonNode? rootNode;
            try
            {
                rootNode = JsonNode.Parse(rawJson);
            }
            catch (Exception ex)
            {
                return ErrorResponse(null, -32700, $"Parse error: {ex.Message}");
            }

            if (rootNode is not JsonObject req)
                return ErrorResponse(null, -32600, "Invalid Request: expected JSON object.");

            var hasId = req.TryGetPropertyValue("id", out var idNode);
            var idClone = idNode?.DeepClone();
            var method = req["method"]?.GetValue<string>();
            if (string.IsNullOrEmpty(method))
                return hasId ? ErrorResponse(idClone, -32600, "Invalid Request: missing method.") : null;

            var p = req["params"] as JsonObject ?? new JsonObject();

            // Check optional protocolVersion metadata negotiation rule
            if (p["_meta"]?["modelcontextprotocol.io/protocolVersion"]?.GetValue<string>() is { } metaProto
                && !SupportedProtocolVersions.Contains(metaProto, StringComparer.Ordinal))
            {
                return hasId
                    ? ErrorResponse(idClone, -32022, $"Unsupported protocolVersion in _meta: {metaProto}")
                    : null;
            }

            if (!hasId || method.StartsWith("notifications/", StringComparison.Ordinal))
                return null;

            try
            {
                JsonNode result = method switch
                {
                    "server/discover" => HandleDiscover(),
                    "initialize" => HandleInitialize(p),
                    "ping" => new JsonObject(),
                    "tools/list" => HandleToolsList(),
                    "tools/call" => HandleToolsCall(p),
                    "prompts/list" => HandlePromptsList(),
                    "prompts/get" => HandlePromptsGet(p),
                    "resources/list" => HandleResourcesList(),
                    "resources/templates/list" => HandleResourcesTemplatesList(),
                    "resources/read" => HandleResourcesRead(p),
                    _ => throw new RpcException(-32601, $"Method not found: {method}"),
                };

                var ok = new JsonObject
                {
                    ["jsonrpc"] = "2.0",
                    ["id"] = idClone,
                    ["result"] = result,
                };
                return ok.ToJsonString();
            }
            catch (RpcException rex)
            {
                return ErrorResponse(idClone, rex.Code, rex.Message);
            }
            catch (Exception ex)
            {
                return ErrorResponse(idClone, -32603, ex.Message);
            }
        }

        private static JsonObject CacheHintMeta() => new()
        {
            ["cacheHint"] = new JsonObject { ["ttlMs"] = 3_600_000 },
        };

        private static JsonObject HandleDiscover() => new()
        {
            ["name"] = McpCatalog.ServerName,
            ["title"] = McpCatalog.ServerTitle,
            ["version"] = "1.0.0",
            ["protocolVersions"] = new JsonArray(SupportedProtocolVersions.Select(v => JsonValue.Create(v)).ToArray()),
            ["tools"] = McpCatalog.Tools.Count,
            ["prompts"] = McpCatalog.Prompts.Count,
            ["resources"] = McpCatalog.Guides.Count,
        };

        private static JsonObject HandleInitialize(JsonObject p)
        {
            var requested = p["protocolVersion"]?.GetValue<string>();
            var negotiated = requested is not null && SupportedProtocolVersions.Contains(requested, StringComparer.Ordinal)
                ? requested
                : SupportedProtocolVersions[0];

            return new JsonObject
            {
                ["protocolVersion"] = negotiated,
                ["capabilities"] = new JsonObject
                {
                    ["tools"] = new JsonObject { ["listChanged"] = false },
                    ["prompts"] = new JsonObject { ["listChanged"] = false },
                    ["resources"] = new JsonObject { ["subscribe"] = false, ["listChanged"] = false },
                },
                ["serverInfo"] = new JsonObject
                {
                    ["name"] = McpCatalog.ServerName,
                    ["title"] = McpCatalog.ServerTitle,
                    ["version"] = "1.0.0",
                },
                ["instructions"] =
                    "Local read-only health graph in Neo4j Relate (FHIR R4 lab reports, wearables, LOINC/SNOMED/OMOP, clinical guidelines, and anamnesis). "
                    + "Always filter copies with o.duplicateOf IS NULL, verify units before comparing values, never diagnose, and confirm with the user before saving answers or assessments.",
            };
        }

        private static JsonObject HandleToolsList()
        {
            var tools = new JsonArray();
            foreach (var t in McpCatalog.Tools)
            {
                tools.Add(new JsonObject
                {
                    ["name"] = t.Name,
                    ["title"] = t.Title,
                    ["description"] = t.Description,
                    ["inputSchema"] = ToJsonNode(t.InputSchema),
                    ["annotations"] = new JsonObject
                    {
                        ["title"] = t.Title,
                        ["readOnlyHint"] = t.ReadOnlyHint,
                        ["destructiveHint"] = t.DestructiveHint,
                        ["idempotentHint"] = t.IdempotentHint,
                        ["openWorldHint"] = false,
                    },
                });
            }
            return new JsonObject
            {
                ["_meta"] = CacheHintMeta(),
                ["tools"] = tools,
            };
        }

        private static JsonObject HandlePromptsList()
        {
            var list = new JsonArray();
            foreach (var p in McpCatalog.Prompts)
            {
                var args = new JsonArray();
                foreach (var a in p.Arguments)
                {
                    args.Add(new JsonObject
                    {
                        ["name"] = a.Name,
                        ["description"] = a.Description,
                        ["required"] = a.Required,
                    });
                }

                list.Add(new JsonObject
                {
                    ["name"] = p.Name,
                    ["title"] = p.Title,
                    ["description"] = $"[{p.Group}] {p.Description}",
                    ["arguments"] = args,
                });
            }

            return new JsonObject
            {
                ["_meta"] = CacheHintMeta(),
                ["prompts"] = list,
            };
        }

        private static JsonObject HandlePromptsGet(JsonObject p)
        {
            var name = p["name"]?.GetValue<string>();
            var prompt = McpCatalog.Prompts.FirstOrDefault(x => x.Name == name)
                ?? throw new RpcException(-32602, $"Unknown prompt: {name}");

            var argDict = new Dictionary<string, string>(StringComparer.Ordinal);
            if (p["arguments"] is JsonObject argsObj)
            {
                foreach (var kv in argsObj)
                {
                    if (kv.Value is not null)
                        argDict[kv.Key] = kv.Value.GetValue<string>();
                }
            }

            foreach (var reqArg in prompt.Arguments.Where(a => a.Required))
            {
                if (!argDict.TryGetValue(reqArg.Name, out var v) || string.IsNullOrWhiteSpace(v))
                    throw new RpcException(-32602, $"Missing required prompt argument: {reqArg.Name}");
            }

            var rendered = McpCatalog.RenderPrompt(prompt, argDict);
            return new JsonObject
            {
                ["_meta"] = CacheHintMeta(),
                ["description"] = prompt.Description,
                ["messages"] = new JsonArray
                {
                    new JsonObject
                    {
                        ["role"] = "user",
                        ["content"] = new JsonObject
                        {
                            ["type"] = "text",
                            ["text"] = rendered,
                        },
                    },
                },
            };
        }

        private static JsonObject HandleResourcesList()
        {
            var arr = new JsonArray();
            foreach (var g in McpCatalog.Guides)
            {
                arr.Add(new JsonObject
                {
                    ["uri"] = g.Uri,
                    ["name"] = g.Name,
                    ["title"] = g.Title,
                    ["description"] = g.Description,
                    ["mimeType"] = g.MimeType,
                });
            }
            return new JsonObject
            {
                ["_meta"] = CacheHintMeta(),
                ["resources"] = arr,
            };
        }

        private static JsonObject HandleResourcesTemplatesList() => new()
        {
            ["_meta"] = CacheHintMeta(),
            ["resourceTemplates"] = new JsonArray
            {
                new JsonObject
                {
                    ["uriTemplate"] = "klarbefund://guide/{name}",
                    ["name"] = "guide",
                    ["description"] = "Documentation guide about Klarbefund graph schema, units, knowledge, or security.",
                    ["mimeType"] = "text/markdown",
                },
            },
        };

        private static JsonObject HandleResourcesRead(JsonObject p)
        {
            var uri = p["uri"]?.GetValue<string>();
            var guide = McpCatalog.Guides.FirstOrDefault(g => g.Uri == uri)
                ?? throw new RpcException(-32602, $"Unknown resource URI: {uri}");

            return new JsonObject
            {
                ["_meta"] = CacheHintMeta(),
                ["contents"] = new JsonArray
                {
                    new JsonObject
                    {
                        ["uri"] = guide.Uri,
                        ["mimeType"] = guide.MimeType,
                        ["text"] = guide.Content.Trim(),
                    },
                },
            };
        }

        private JsonObject HandleToolsCall(JsonObject p)
        {
            var toolName = p["name"]?.GetValue<string>();
            if (string.IsNullOrEmpty(toolName))
                throw new RpcException(-32602, "Missing tool name.");

            if (!IsSnapshotOpen(out var closedReason))
                return ToolError(closedReason);

            var argsNode = p["arguments"] as JsonObject ?? new JsonObject();
            var argsDict = ToPlainDict(argsNode);

            try
            {
                return toolName switch
                {
                    "get_schema" => ToolJsonResult(CallGetSchema()),
                    "read_cypher" => ToolJsonResult(CallReadCypher(argsDict)),
                    "anamnesis_plan" => ToolJsonResult(CallAnamnesisPlan(argsDict)),
                    "doctor_letter" => ToolTextResult(CallDoctorLetter(argsDict)),
                    "anamnesis_protocols" => ToolJsonResult(CallAnamnesisProtocols(argsDict)),
                    "save_anamnesis_answers" => ToolJsonResult(CallSaveAnamnesisAnswers(argsDict)),
                    "save_protocol_answers" => ToolJsonResult(CallSaveProtocolAnswers(argsDict)),
                    "save_assessment" => ToolJsonResult(CallSaveAssessment(argsDict)),
                    _ => throw new RpcException(-32602, $"Unknown tool: {toolName}"),
                };
            }
            catch (RpcException)
            {
                throw;
            }
            catch (Exception ex)
            {
                return ToolError(ex.Message);
            }
        }

        private bool IsSnapshotOpen(out string reason)
        {
            if (!File.Exists(paths.SnapshotStorePath))
            {
                reason = "Klarbefund for Windows is locked or has no open health graph snapshot yet. Unlock Klarbefund to open your graph.";
                return false;
            }

            if (!File.Exists(paths.HeartbeatPath))
            {
                reason = "Klarbefund for Windows appears closed or locked (heartbeat missing). Keep Klarbefund open while querying.";
                return false;
            }

            var age = DateTime.UtcNow - File.GetLastWriteTimeUtc(paths.HeartbeatPath);
            if (age > HeartbeatMaxAge)
            {
                reason = "Klarbefund for Windows appears locked or closed (snapshot heartbeat expired). Unlock Klarbefund to continue.";
                return false;
            }

            reason = string.Empty;
            return true;
        }

        private Dictionary<string, object?> CallGetSchema()
        {
            using var store = new HealthStore(paths.SnapshotStorePath, readOnly: true);
            var labelNames = new[]
            {
                "Patient", "DiagnosticReport", "DocumentReference", "Observation", "Provenance", "Organization",
                "OMOPPerson", "OMOPMeasurement", "LoincCode", "NcbiTaxon", "SnomedCode",
                "HealthRisk", "RiskScore", "ScoreResult", "ReferenceRange", "Study",
                "GuidelineRecommendation", "ClinicalQuestion", "AnamnesisCategory", "AnamnesisProtocol",
                "QuestionnaireResponse", "Answer", "Assessment", "Finding",
            };

            var counts = new Dictionary<string, object?>(StringComparer.Ordinal);
            foreach (var lbl in labelNames)
            {
                var n = store.Count(lbl);
                if (n > 0)
                    counts[lbl] = n;
            }

            var relRows = store.QueryObjects("MATCH ()-[r]->() RETURN DISTINCT type(r) AS t ORDER BY t");
            var relTypes = relRows.Select(r => r.GetString("t")).Where(s => s is not null).Cast<string>().ToList();
            var patient = store.QueryObjects(Cypher.LetterPatient).FirstOrDefault();
            var span = store.QueryObjects(
                "MATCH (o:Observation) WHERE o.duplicateOf IS NULL RETURN min(left(o.effectiveDate, 10)) AS first, max(left(o.effectiveDate, 10)) AS last")
                .FirstOrDefault();

            // The patient row is graph text: screened like every other answer from the graph.
            return Screened(new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["nodeCounts"] = counts,
                ["relationshipTypes"] = relTypes,
                ["patient"] = patient ?? [],
                ["dateSpan"] = span ?? [],
                ["snapshotReadOnly"] = true,
            });
        }

        private Dictionary<string, object?> CallReadCypher(IReadOnlyDictionary<string, object?> args)
        {
            var query = args.GetNonEmptyText("query")
                ?? throw new HealthGraphException("Argument 'query' is required.");

            ValidateReadOnlyCypher(query);

            var cypherParams = args.GetObject("params");
            using var store = new HealthStore(paths.SnapshotStorePath, readOnly: true);
            var rows = store.QueryObjects(query, cypherParams);
            var truncated = rows.Count > MaxCypherRows;
            var limited = truncated ? rows.Take(MaxCypherRows).ToList() : rows;

            // Text in the rows came from scanned paper and earlier answers: screened before an AI reads it.
            var flagged = 0;
            var screenedRows = UntrustedText.Screen(limited, ref flagged);
            var result = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["rowCount"] = limited.Count,
                ["truncated"] = truncated,
                ["rows"] = screenedRows,
            };
            if (flagged > 0)
                result["withheld"] = UntrustedText.Note(flagged);
            return result;
        }

        internal static void ValidateReadOnlyCypher(string query)
        {
            var stripped = CypherLiteralOrCommentRegex().Replace(query, " ");
            if (CypherWriteClauseRegex().IsMatch(stripped))
                throw new HealthGraphException("Write/mutation Cypher clauses are refused on the read-only health graph snapshot.");

            var trimmed = stripped.Trim().TrimEnd(';');
            if (trimmed.Contains(';', StringComparison.Ordinal))
                throw new HealthGraphException("Only a single read-only Cypher statement is allowed per call.");
        }

        private Dictionary<string, object?> CallAnamnesisPlan(IReadOnlyDictionary<string, object?> args)
        {
            var lang = NormalizeLang(args.GetNonEmptyText("language"));
            using var store = new HealthStore(paths.SnapshotStorePath, readOnly: true);
            var today = DateTimeOffset.UtcNow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            return Screened(AnamnesisEngine.BuildPlan(store, today, lang));
        }

        private string CallDoctorLetter(IReadOnlyDictionary<string, object?> args)
        {
            var lang = NormalizeLang(args.GetNonEmptyText("language"));
            var variantName = (args.GetNonEmptyText("variant") ?? "gp").ToLowerInvariant();
            var detailName = (args.GetNonEmptyText("detail") ?? "brief").ToLowerInvariant();
            var detail = detailName == "full" ? DoctorLetterDetail.Full : DoctorLetterDetail.Brief;

            DoctorLetterVariant variant;
            if (variantName == "specialist")
            {
                var risk = args.GetNonEmptyText("risk")
                    ?? throw new HealthGraphException("Argument 'risk' is required when variant is 'specialist'.");
                variant = DoctorLetterVariant.Specialist(risk);
            }
            else if (variantName == "gp")
            {
                variant = DoctorLetterVariant.Gp();
            }
            else
            {
                throw new HealthGraphException("Argument 'variant' must be 'gp' or 'specialist'.");
            }

            using var store = new HealthStore(paths.SnapshotStorePath, readOnly: true);
            var flagged = 0;
            var letter = UntrustedText.ScreenMarkdown(
                DoctorLetterEngine.Build(store, variant, detail, lang).ToMarkdown(), ref flagged);
            return flagged > 0 ? letter + "\n\n> " + UntrustedText.Note(flagged) : letter;
        }

        private Dictionary<string, object?> CallAnamnesisProtocols(IReadOnlyDictionary<string, object?> args)
        {
            var lang = NormalizeLang(args.GetNonEmptyText("language"));
            using var store = new HealthStore(paths.SnapshotStorePath, readOnly: true);
            var today = DateTimeOffset.UtcNow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            var p = store.QueryObjects(Cypher.LetterPatient).FirstOrDefault();
            var birthYear = p?.GetLong("birthYear");
            var sex = p?.GetNonEmptyText("sex");

            var plan = Graph3DBuilder.BuildProtocolPlan(store, today, birthYear, sex, lang);
            plan["assessments"] = Assessments.List(store);
            // Stored answers and assessments sit inside the plan: the whole answer is screened. The
            // definitions are Klarbefund's own and never read like an instruction (UntrustedTextTests).
            return Screened(plan);
        }

        private Dictionary<string, object?> CallSaveAnamnesisAnswers(IReadOnlyDictionary<string, object?> args)
        {
            var answers = args.GetObject("answers")
                ?? throw new HealthGraphException("Argument 'answers' is required.");
            var source = args.GetNonEmptyText("source") ?? "claude";
            var queued = AnamnesisInbox.SubmitAnamnesis(paths.InboxDirectory, answers, source);
            return new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["queued"] = true,
                ["kind"] = queued.Kind,
                ["answers"] = queued.ItemCount,
                ["inboxFile"] = Path.GetFileName(queued.FilePath),
            };
        }

        private Dictionary<string, object?> CallSaveProtocolAnswers(IReadOnlyDictionary<string, object?> args)
        {
            var protocol = args.GetNonEmptyText("protocol")
                ?? throw new HealthGraphException("Argument 'protocol' is required.");
            var answers = args.GetObject("answers")
                ?? throw new HealthGraphException("Argument 'answers' is required.");
            var source = args.GetNonEmptyText("source") ?? "claude";
            var queued = AnamnesisInbox.SubmitProtocol(paths.InboxDirectory, protocol, answers, source);
            return new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["queued"] = true,
                ["kind"] = queued.Kind,
                ["protocol"] = protocol,
                ["answers"] = queued.ItemCount,
                ["inboxFile"] = Path.GetFileName(queued.FilePath),
            };
        }

        private Dictionary<string, object?> CallSaveAssessment(IReadOnlyDictionary<string, object?> args)
        {
            using var store = new HealthStore(paths.SnapshotStorePath, readOnly: true);
            var riskIds = Assessments.ReadKnownRiskIds(store);
            var source = args.GetNonEmptyText("source") ?? "claude";
            var queued = AnamnesisInbox.SubmitAssessment(paths.InboxDirectory, args, riskIds, source);
            return new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["queued"] = true,
                ["kind"] = queued.Kind,
                ["findings"] = queued.ItemCount,
                ["inboxFile"] = Path.GetFileName(queued.FilePath),
            };
        }

        /// <summary>A tool's JSON answer, screened (UntrustedText): hidden characters stripped, instruction-like text withheld.</summary>
        private static Dictionary<string, object?> Screened(Dictionary<string, object?> body)
        {
            var flagged = 0;
            var output = UntrustedText.Screen(body, ref flagged) as Dictionary<string, object?>
                ?? new Dictionary<string, object?>(StringComparer.Ordinal);
            if (flagged > 0)
                output["withheld"] = UntrustedText.Note(flagged);
            return output;
        }

        private static string NormalizeLang(string? lang) =>
            string.Equals(lang, "de", StringComparison.OrdinalIgnoreCase) ? "de" : "en";

        private static JsonObject ToolTextResult(string text) => new()
        {
            ["isError"] = false,
            ["content"] = new JsonArray
            {
                new JsonObject
                {
                    ["type"] = "text",
                    ["text"] = text,
                },
            },
        };

        private static JsonObject ToolJsonResult(object? data) =>
            ToolTextResult(JsonHelpers.SerializeJson(data));

        private static JsonObject ToolError(string message) => new()
        {
            ["isError"] = true,
            ["content"] = new JsonArray
            {
                new JsonObject
                {
                    ["type"] = "text",
                    ["text"] = message,
                },
            },
        };

        private static string ErrorResponse(JsonNode? id, int code, string message) =>
            new JsonObject
            {
                ["jsonrpc"] = "2.0",
                ["id"] = id,
                ["error"] = new JsonObject
                {
                    ["code"] = code,
                    ["message"] = message,
                },
            }.ToJsonString();

        private static JsonNode ToJsonNode(object? value) =>
            JsonNode.Parse(JsonHelpers.SerializeJson(value)) ?? JsonValue.Create((string?)null)!;

        private static Dictionary<string, object?> ToPlainDict(JsonObject obj) =>
            JsonHelpers.ParseObject(Encoding.UTF8.GetBytes(obj.ToJsonString()));
    }

    private sealed class RpcException(int code, string message) : Exception(message)
    {
        public int Code { get; } = code;
    }
}
