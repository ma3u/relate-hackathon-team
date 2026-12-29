# Klarbefund for Windows

Klarbefund for Windows is a native WinUI 3 + Windows App SDK 2.7 desktop application (packaged as MSIX) that receives synthetic or personal health data over a pinned LAN HTTPS connection, stores it in an embedded **Neo4j Relate (`Relate.Net 1.5.0`)** graph database sealed at rest with **AES-256-GCM**, gates unsealing with **Windows Hello** (`KeyCredentialManager`), explores the health graph in an offline **WebView2** 3D view, generates localized German/English GP and Specialist **Doctor's letters** (A4 PDF / Print / Markdown), runs native **Anamnesis** questionnaires, and exposes read-mostly local **stdio MCP** (`klarbefund-mcp.exe`) to AI clients.

**Status:** for testers only, through the Microsoft Store (product ID `9N03BJV0PRJQ`) with a promotional code or a package flight ([issue #83](https://github.com/ma3u/relate-hackathon-team/issues/83)). To build it from source, follow the steps below.

---

## Architecture (`apps/windows/`)

| Project | Target | Role |
| --- | --- | --- |
| `HealthGraph` | `net10.0` | `Relate.Net 1.5.0` graph store (`HealthStore`), FHIR R4 + Apple Health wearable parser (`FhirParser`), data-driven anamnesis (`AnamnesisEngine`), validated clinical protocols (`ProtocolEngine`), Doctor's letter engine (`DoctorLetterEngine` — GP/Specialist, Brief 1-page & Full, exact unit conversion, comparator bound resolution `<` / `>`, DE/EN HTML/SVG + Markdown), structured reading assessments (`Assessments`), atomic MCP hand-off inbox (`AnamnesisInbox`), German clinical texts (`GermanTexts`), 3D payload builder (`Graph3DBuilder`), and Python-generated Cypher & schemas (`Generated/*.g.cs` from `scripts/gen_csharp_cypher.py`). |
| `HealthGraphReceiver` | `net10.0-windows` | `WindowsKeyProtector` (CNG `Microsoft Platform Crypto Provider` TPM RSA-2048 OAEP-SHA256 + AES-256-GCM hybrid inside `CurrentUser` DPAPI `"KBT2"`, falling back to `CurrentUser` DPAPI `"KBD1"`), `"KLBS1"` AES-256-GCM graph sealing (`Seal`), encrypted P-384 X.509 v3 identity & token (`ReceiverIdentity`, `ProtectedIdentityStorage`), `QRCoder` PNG generator (`QrCodeHelper`), pre-TLS Private-IP/connection-limit Kestrel HTTPS receiver (`KestrelReceiverServer`, `ReceiverCore`), Private-profile `netsh` firewall helper (`FirewallHelper`), and `SessionSwitch`/`PowerModeChanged` lock/suspend monitor (`SessionSealMonitor`). |
| `Klarbefund.AppCore` | `net10.0-windows10.0.19041.0` | Shared app controller (`AppController` with 3s heartbeat + `Inbox/` polling), Windows Hello unlock gate (`WindowsHelloUnlockGate`), offline WebView2 3D bundler & URI allowlist (`Graph3DOfflinePage`), `AnamnesisWorkspaceState` & `DoctorLetterViewModel`, MCP catalog (`McpCatalog` — 8 tools, 28 prompts, 8 guides), AI client config / `.mcpb` builder (`AiClientsSetup`), embedded Skill zip exporter (`SkillBundle`), sandboxed storage paths (`AppPaths`), and EN/DE localization (`Strings`). |
| `Klarbefund.Mcp` | `net10.0-windows10.0.19041.0` | Bundled stdio JSON-RPC 2.0 MCP server (`klarbefund-mcp.exe`): protocol negotiation (`2026-07-28`..`2024-11-05`, `-32022` mismatch rejection), `<20s` heartbeat gate (`Snapshot\open`), read-only Relate query engine (write/mutation Cypher clause blocklist + 500-row cap), 8 tools, 28 prompts, 8 `klarbefund://guide/*` resources, and zero-telemetry `RELATE_TELEMETRY=0`. |
| `Klarbefund` | `net10.0-windows10.0.19041.0` (`win-x64`, MSIX) | WinUI 3 3-step desktop shell (`MainWindow`), offline WebView2 3D view (`Graph3DWindow`), Doctor's letter viewer/PDF/Print (`DoctorLetterWindow`), native two-pane Anamnesis workspace (`AnamnesisWindow`), AI capabilities sheet (`McpCapabilitiesWindow`), MSIX manifest (`Package.appxmanifest`), and self-contained Windows App SDK + bundled `klarbefund-mcp.exe` packaging. |
| `HealthGraph.Tests`, `HealthGraphReceiver.Tests`, `Klarbefund.Tests` | xUnit | Automated unit, cryptographic, Kestrel security, live stdio `klarbefund-mcp.exe` / `.mcpb`, ViewModel, cross-platform Android OCR/Health Connect sync (`Step10CrossPlatformMatrixTests`), and Python/CLI parity suites. |

---

## AI Clients, Privacy Disclosures & MCP

Klarbefund exposes `klarbefund-health` strictly over local **OS stdio pipes** (`klarbefund-mcp.exe` inside the app package). Because no HTTP listener or local TCP port is opened for MCP, browser-based OAuth 2.1 redirects do not apply.

| Client | Setup path in Klarbefund | Data destination when asked |
| --- | --- | --- |
| **Claude Desktop** | **Save `.mcpb` extension…** (Windows `win32` Desktop Extension zip) or **Write Claude config** (creates `%APPDATA%\Claude\claude_desktop_config.json.bak` before merging), plus **Add Klarbefund skill…** (`klarbefund-anamnesis.zip`). | Query rows returned by tools travel over TLS to Anthropic's API unless you choose a local client. |
| **ChatGPT / Codex CLI** | Copy PowerShell `codex mcp add klarbefund-health -- "<path>"` or `%USERPROFILE%\.codex\config.toml`. | Query rows travel to OpenAI's API. |
| **Gemini CLI** | Copy PowerShell `gemini mcp add -s user klarbefund-health "<path>"` or `%USERPROFILE%\.gemini\settings.json`. | Query rows travel to Google's API. |
| **LM Studio / Ollama** | One-click `lmstudio://add_mcp?…` link or `mcpServers` JSON. | **100% local on this PC** when paired with a local model — nothing leaves your computer. |

---

## BSI TR-03161 Technical Security & Privacy Self-Audit (Windows, Steps 3–5)

This is an engineering control review aligned with **BSI TR-03161-1** (desktop/client health applications) — not a formal third-party conformity certification.

| Control area | Windows implementation & verification |
| --- | --- |
| **Data minimization & consent** | Health store contains synthetic/user-imported reports and explicit anamnesis answers only; MCP prompts & tool descriptions enforce user confirmation before `save_anamnesis_answers`, `save_protocol_answers`, or `save_assessment`; Relate telemetry disabled (`RELATE_TELEMETRY=0`, `DO_NOT_TRACK=1`). |
| **Encryption at rest & key protection** | Plaintext `health.rl` is sealed into `health.rl.sealed` (`KLBS1`, AES-256-GCM with fresh per-seal nonce & authenticated header) using a 256-bit key wrapped via CNG TPM RSA-2048 OAEP-SHA256 + AES-GCM inside `CurrentUser` DPAPI (`KBT2`), or DPAPI alone where there is no TPM (`KBD1`). Key files from before the DPAPI layer (`KBT1`, RSA-2048 alone, issue #75) still open; the graph then gets a new key the next time it is sealed, so an old copy of the key file opens nothing newer. Both layers must open: if an administrator **resets** (not changes) the password of a local Windows account, DPAPI is lost and with it the graph on this PC; reports and wearable data can be sent again from the phone, answers given only on this PC cannot. Receiver TLS keypair (`PKCS#12` P-384) and 256-bit bearer token are likewise protected under `pairing\`. Auto-seals on Lock, Close, Windows `SessionSwitch`, and `PowerModeChanged` sleep, deleting `Snapshot\`, `Inbox\`, and `Graph3D\`. |
| **Access authentication** | Unsealing gates on Windows Hello (`KeyCredentialManager` signed 32-byte challenge when configured) or signed-in Windows session disclosure (`IUserUnlockGate`). |
| **Transport & LAN receiver hardening** | Kestrel TLS 1.2+ with pinned SHA-256 certificate ECDSA P-384 (`fp=` in QR code; pairings made before issue #75 keep P-256 until a new code); accepts RFC 1918 private, loopback, and link-local sources pre-TLS (refusing CGNAT `100.64.0.0/10` and public IPs); takes requests [sealed with the token](../../docs/security/sealed-transfer.md), so a new phone app never sends it; caps connections at 32 total / 8 per IP; validates constant-time bearer token in headers prior to body parsing; 10 s header deadline, 120 s body deadline, 10 MiB body limit; `netsh` rule scoped to `profile=private`. |
| **WebView2 & local script isolation** | Both 3D Graph and Doctor's Letter WebView2 instances disable DevTools in Release, disable host objects, enforce strict CSP (`default-src 'none'`, `connect-src 'none'` on 3D; no external scripts in Letter), block outbound subresource requests (`WebResourceRequested` -> `403`), clear browsing data and staging caches on lock/close, and launch user-clicked `https://` citations via OS browser only. |
| **MCP read-only privilege separation** | `klarbefund-mcp.exe` opens `Snapshot\health.rl` strictly **read-only** only while `Snapshot\open` heartbeat age `< 20 s`, strips string/comment tokens before blocking Cypher mutation clauses (`CREATE`, `MERGE`, `SET`, `DELETE`, `DROP`, `CALL`, `LOAD`, `COPY`, `FOREACH`, `APOC`, `ADMIN`, `IMPORT`), rejects multi-statement Cypher, caps rows at `500`, and passes confirmed writes only as schema-validated envelopes through `Inbox\`. |
| **Medical logic honesty** | Incompatible biomarker units return `null` rather than guessed conversions; comparator bounds (`<`, `>`) are flagged only when the interval settles them; output texts preserve the non-medical-device / non-diagnostic disclaimer and trace numbers to original printed lines and LOINC codes. |

---

## Build, Package & Test

Run from `apps/windows/` (with `.NET 10 SDK`, local `Relate.Net 1.5.0`, and Windows App SDK NuGet packages restored):

```powershell
# Run all automated tests (HealthGraph, HealthGraphReceiver, AppCore + live stdio MCP)
dotnet test Klarbefund.Windows.sln -c Release

# Build the fully self-contained (.NET 10 + Windows App SDK + klarbefund-mcp.exe) MSIX package
dotnet restore Klarbefund\Klarbefund.csproj -p:Platform=x64
dotnet restore Klarbefund.Mcp\Klarbefund.Mcp.csproj -r win-x64 -p:SelfContained=true
dotnet build Klarbefund\Klarbefund.csproj -c Release -p:Platform=x64 --no-restore

# Verify generated C# Cypher and seed data match Python sources
python ..\..\scripts\gen_csharp_cypher.py --check
```

### Beta Distribution via Microsoft Partner Center Package Flights (or Direct Sideloading)

- **Self-contained MSIX:** `Klarbefund.csproj` and bundled `Klarbefund.Mcp` now both target `SelfContained=true` (`win-x64`, `Version="1.2.0.0"`), packaging `coreclr.dll`, `hostfxr.dll`, `klarbefund-mcp.exe`, `Klarbefund.exe`, `relate_ffi.dll`, and `WebView2Loader.dll` so testers need no preinstalled `.NET 10 Runtime` or Windows App SDK.
- **Partner Center private direct-link distribution / Package Flights:** `Klarbefund/Package.appxmanifest` is configured with Store Product Identity `klarbefund.klarbefund` (`CN=96F39436-A8E3-42B4-9FDB-E0102C686C55`, `PublisherDisplayName` = `klarbefund`, Store ID `9N03BJV0PRJQ`). CI builds the Store package (`.msix`, unsigned) on every change (job `app-build` in [`windows.yml`](../../.github/workflows/windows.yml), artifact `klarbefund-windows-store`), and installs and starts it first. The texts and steps for a release are in [`store/release-1.2.0.md`](store/release-1.2.0.md). In Partner Center, declare `runFullTrust` + `privateNetworkClientServer` in the submission notes, and set **Discoverability -> Make this product available but not discoverable in the Store -> Stop acquisition** in Partner Center. New testers get a promotional code or a **Package Flight**; a **Private audience** is not possible for an app that has been public. Microsoft Store handles Store signing.
- **Optional local / direct sideload signing:** Set `KLARBEFUND_WIN_CERT_THUMBPRINT` before `dotnet build` (or sign the `.msix` with `signtool.exe` against a `.pfx` kept outside git) to produce a signed sideload package without Store review.

---

## Hardware & Environment Verification Scope (Through Step 10)

- **Verified live on this Windows host & Android 15 emulator (`emulator-5554`):**
  - Embedded `Relate.Net 1.5.0` & `relate-windows-amd64.exe` CLI store parity (`telemetry off`).
  - Hardware `TPM (Microsoft Platform Crypto Provider)` RSA-2048/AES-256-GCM key wrapping and `DPAPI (CurrentUser)` fallback, `Seal` tamper rejection, and crash recovery.
  - Real `KeyCredentialManager.IsSupportedAsync() == True` OS query + `IUserUnlockGate` rejection/grant logic.
  - Live spawned `klarbefund-mcp.exe` process over stdio (and unpacked `.mcpb` binary execution including UTF-8 BOM tolerance), protocol version `-32022` rejection, `<20s` heartbeat enforcement, Cypher write-clause refusal, `DoctorLetterEngine` DE/EN brief/full output, and atomic `Inbox\` -> `AppController.ApplyInboxNow()` round-trip into `Relate`.
  - Cross-platform live Android 15 emulator (`emulator-5554`, `Step10SyncMatrixInstrumentedTest`) -> Windows `KestrelReceiverServer` (`10.0.2.2` over TLS 1.2+ pinned ECDSA P-256) -> Windows `HealthStore` + `DoctorLetterViewModel` + live `klarbefund-mcp.exe` query parity (`reports=4`, `obs=24`, `wearWeeks=3`), plus differential re-sync skip (`0` resent) and re-seal cleanup.
  - Full WinUI 3 solution build + fully self-contained `.msix` generation (`Klarbefund_1.0.1.0_x64.msix` containing `coreclr.dll`, `hostfxr.dll`, `Klarbefund.exe`, `klarbefund-mcp.exe`, `relate_ffi.dll`, `WebView2Loader.dll`, and bundled offline assets, verified standalone with `DOTNET_MULTILEVEL_LOOKUP=0`), plus signed R8-minified Android beta APK verification (`app-release.apk`, `1.0.0-beta.1`, `versionCode=2`, with 16 KB ELF alignment across all 12 packaged native binaries).
- **Remaining physical-hardware / interactive desktop items outside automated CI:**
  - Interactive GUI click-through inside WinUI 3 dialogs (`FileSavePicker`, `CoreWebView2.PrintToPdfAsync`, live Windows Hello OS prompt UI, `netsh advfirewall` elevation UAC prompt, and external Claude Desktop / LM Studio launch), physical Wi-Fi subnet pairing with a second hardware device, and Health Connect interactive OS permission click-through against live wearable health records (`emulator-5554` reports `SDK_AVAILABLE` via `com.google.android.healthconnect.controller`).
