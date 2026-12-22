#nullable enable

using System.Globalization;

namespace Klarbefund.Windows.AppCore;

public enum AppLanguageChoice
{
    Auto,
    English,
    German
}

/// <summary>
/// Localized English/German UI copy aligned with <c>apps/mac/Klarbefund/de.lproj/Localizable.strings</c>
/// and adapted accurately for Windows (TPM/DPAPI, Windows Hello, Android &amp; iPhone QR pairing).
/// </summary>
public static class Strings
{
    public static string ResolveLanguageCode(AppLanguageChoice choice = AppLanguageChoice.Auto) => choice switch
    {
        AppLanguageChoice.German => "de",
        AppLanguageChoice.English => "en",
        _ => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName.Equals("de", StringComparison.OrdinalIgnoreCase)
            ? "de"
            : "en",
    };

    private static readonly Dictionary<string, string> German = new(StringComparer.Ordinal)
    {
        ["Klarbefund for Windows"] = "Klarbefund für Windows",
        ["Your lab reports and wearable data in one health graph, on this PC. Encrypted, local, no cloud."] =
            "Ihre Laborbefunde und Wearable-Daten in einem Gesundheitsgraphen, auf diesem PC. Verschlüsselt, lokal, ohne Cloud.",
        ["Pair your phone"] = "Telefon koppeln",
        ["Your health graph"] = "Ihr Gesundheitsgraph",
        ["Ask your AI"] = "Ihre KI fragen",
        ["Pairing QR code"] = "QR-Code zum Koppeln",
        ["On your Android phone or iPhone, open **Klarbefund**."] =
            "Öffnen Sie **Klarbefund** auf Ihrem Android-Telefon oder iPhone.",
        ["More (…) → **Export to my PC (Relate)**."] =
            "Mehr (…) → **An meinen PC exportieren (Relate)**.",
        ["Scan this code, then tap **Send everything now**."] =
            "Scannen Sie diesen Code und tippen Sie dann auf **Jetzt alles senden**.",
        ["Phone and PC need the same Wi-Fi. The connection is TLS-encrypted and pinned to this PC ({0})."] =
            "Telefon und PC müssen im selben WLAN sein. Die Verbindung ist TLS-verschlüsselt und fest an diesen PC gebunden ({0}).",
        ["Key exchange with the new NIST standard (ML-KEM)."] = "Schlüsselaustausch mit dem neuen NIST-Standard (ML-KEM).",
        ["Key exchange without the new NIST standard (ML-KEM). Windows 11 24H2 or later can do it once you turn it on: run in PowerShell as administrator: {0}"] =
            "Schlüsselaustausch noch ohne den neuen NIST-Standard (ML-KEM). Windows 11 ab 24H2 kann es, wenn Sie es einschalten: in PowerShell als Administrator ausführen: {0}",
        ["Key exchange without the new NIST standard (ML-KEM). A Windows policy sets this on your PC: whoever manages it can put {0} first."] =
            "Schlüsselaustausch noch ohne den neuen NIST-Standard (ML-KEM). Auf diesem PC legt das eine Windows-Richtlinie fest: Wer den PC verwaltet, kann {0} an die erste Stelle setzen.",
        ["This pairing uses a certificate from an older version, on a 256-bit curve. For the stronger one (384 bits), make a new pairing code and scan it with your phone."] =
            "Diese Kopplung nutzt ein Zertifikat aus einer älteren Version, auf einer Kurve mit 256 Bit. Für das stärkere mit 384 Bit erstellen Sie einen neuen Code zum Koppeln und scannen ihn mit Ihrem Telefon.",
        ["Copy pairing link"] = "Kopplungslink kopieren",
        ["Pairing link copied"] = "Kopplungslink kopiert",
        ["Private Wi-Fi firewall rule active (TCP {0})"] = "Firewall-Regel nur für privates Netzwerk aktiv (TCP {0})",
        ["Private Wi-Fi firewall rule could not be added ({0})"] =
            "Firewall-Regel für privates Netzwerk konnte nicht angelegt werden ({0})",
        ["No firewall rule yet: your phone may not reach this PC (TCP {0})"] =
            "Noch keine Firewall-Regel: Ihr Telefon erreicht diesen PC vielleicht nicht (TCP {0})",
        ["Allow on private networks…"] = "In privaten Netzwerken zulassen …",
        ["No firewall rule added: Windows asked for permission and it was declined."] =
            "Keine Firewall-Regel angelegt: Windows hat um Erlaubnis gefragt, und sie wurde abgelehnt.",
        ["This network is Public"] = "Dieses Netzwerk ist öffentlich",
        ["Windows treats this Wi-Fi as a public network, and Klarbefund opens its port only on private networks. If you trust this Wi-Fi, set it to Private in Settings → Network & internet; otherwise pair at home."] =
            "Windows behandelt dieses WLAN als öffentliches Netzwerk, und Klarbefund öffnet seinen Port nur in privaten Netzwerken. Wenn Sie diesem WLAN vertrauen, stellen Sie es unter Einstellungen → Netzwerk und Internet auf „Privat“; sonst koppeln Sie zu Hause.",
        ["Waiting for your phone…"] = "Warte auf Ihr Telefon …",
        ["Data received {0}"] = "Daten empfangen: {0}",
        ["New pairing code…"] = "Neuer Code zum Koppeln …",
        ["Make a new pairing code?"] = "Einen neuen Code zum Koppeln erstellen?",
        ["The code shown now stops working, and so does any phone paired with it. Scan the new code on your phone, then switch on again what it should send. Your health graph stays as it is."] =
            "Der jetzt angezeigte Code funktioniert dann nicht mehr, und jedes damit gekoppelte Telefon auch nicht. Scannen Sie den neuen Code auf Ihrem Telefon und schalten Sie dort wieder ein, was gesendet werden soll. Ihr Gesundheitsgraph bleibt, wie er ist.",
        ["New pairing code"] = "Neuer Code zum Koppeln",
        ["Cancel"] = "Abbrechen",
        ["New pairing code: scan it with your phone."] = "Neuer Code zum Koppeln: Scannen Sie ihn mit Ihrem Telefon.",
        ["lab reports"] = "Laborbefunde",
        ["lab values"] = "Laborwerte",
        ["wearable weeks"] = "Wearable-Wochen",
        ["LOINC codes"] = "LOINC-Codes",
        ["reference ranges"] = "Referenzbereiche",
        ["Guideline questions for you"] = "Leitlinienfragen für Sie",
        ["Guideline questions for you: {0}"] = "Leitlinienfragen für Sie: {0}",
        ["concerns you"] = "betrifft Sie",
        ["not you"] = "nicht Sie",
        ["already measured"] = "schon gemessen",
        ["not known yet"] = "noch nicht bekannt",
        ["age about {0}"] = "Alter etwa {0}",
        ["your answer: {0}"] = "Ihre Antwort: {0}",
        ["measured on {0}"] = "gemessen am {0}",
        ["German guideline first; another country's answer only for a reason. Open 3D view, Evidence, for the answers. Which fits you is a question for your doctor."] =
            "Zuerst die deutsche Leitlinie; die Antwort eines anderen Landes nur mit Grund. Die Antworten zeigt die 3D-Ansicht unter Evidenz. Welche zu Ihnen passt, klären Sie mit Ihrer Ärztin oder Ihrem Arzt.",
        ["Sealed with AES-256-GCM while Klarbefund is locked or closed; key protection: {0}."] =
            "Mit AES-256-GCM versiegelt, solange Klarbefund gesperrt oder geschlossen ist; Schlüsselschutz: {0}.",
        ["Neo4j Relate, one file, inside this PC's local storage. Nothing is uploaded."] =
            "Neo4j Relate, eine Datei, im lokalen Speicher dieses PCs. Nichts wird hochgeladen.",
        ["Open 3D view"] = "3D-Ansicht öffnen",
        ["Doctor's letter"] = "Arztbrief",
        ["Anamnesis"] = "Anamnese",
        ["Doctor's letter · General practice"] = "Arztbrief · Allgemeinmedizin",
        ["General practice"] = "Allgemeinmedizin",
        ["Short"] = "Kurzfassung",
        ["Full"] = "Vollständig",
        ["Save as PDF…"] = "Als PDF sichern …",
        ["Print…"] = "Drucken …",
        ["Copy Markdown"] = "Markdown kopieren",
        ["Markdown copied"] = "Markdown kopiert",
        ["PDF saved"] = "PDF gespeichert",
        ["From your values"] = "Aus Ihren Werten",
        ["Protocols"] = "Protokolle",
        ["Values that stand out"] = "Auffällige Werte",
        ["Already answered from your data"] = "Bereits aus Ihren Daten beantwortet",
        ["Questions left"] = "Offene Fragen",
        ["No open questions for these findings right now."] = "Derzeit keine offenen Fragen zu diesen Befunden.",
        ["Add your own words (optional)"] = "Eigene Worte hinzufügen (optional)",
        ["Save answers"] = "Antworten speichern",
        ["Saved to your health graph"] = "In Ihrem Gesundheitsgraphen gespeichert",
        ["Month (YYYY-MM)"] = "Monat (JJJJ-MM)",
        ["Prefilled from your graph: {0}"] = "Aus Ihrem Graphen vorbelegt: {0}",
        ["Stored answers are coded with SNOMED CT where a code exists."] = "Gespeicherte Antworten werden, sofern ein Code existiert, mit SNOMED CT codiert.",
        ["Connect Claude Desktop"] = "Claude Desktop verbinden",
        ["Save .mcpb extension…"] = ".mcpb-Erweiterung speichern …",
        ["Write Claude config"] = "Claude-Konfiguration schreiben",
        ["Claude Desktop configured (backup saved). Restart Claude Desktop."] = "Claude Desktop eingerichtet (Sicherung gespeichert). Bitte Claude Desktop neu starten.",
        ["Add Klarbefund skill…"] = "Klarbefund-Skill speichern …",
        ["Klarbefund skill saved"] = "Klarbefund-Skill gespeichert",
        ["Copy setup command"] = "Einrichtungsbefehl kopieren",
        ["Setup command copied"] = "Einrichtungsbefehl kopiert",
        ["Copy MCP JSON"] = "MCP-JSON kopieren",
        ["MCP JSON copied"] = "MCP-JSON kopiert",
        ["Open in LM Studio"] = "In LM Studio öffnen",
        ["What AI can do here"] = "Was die KI hier kann",
        ["Ask questions like these"] = "Beispiel-Fragen an Ihren Graphen",
        ["Activity"] = "Aktivität",
        ["Lock & seal graph"] = "Graphen sperren & versiegeln",
        ["Unlock with Windows Hello"] = "Mit Windows Hello entsperren",
        ["Your health graph is sealed"] = "Ihr Gesundheitsgraph ist versiegelt",
        ["Encrypted with AES-256-GCM while locked. Unlock with Windows Hello to start the receiver and explore your graph."] =
            "Im gesperrten Zustand mit AES-256-GCM verschlüsselt. Entsperren Sie mit Windows Hello, um den Empfänger zu starten und Ihren Graphen anzuzeigen.",
        ["Health graph in 3D"] = "Gesundheitsgraph in 3D",
        ["Stored in your health graph: {0} answers{1}, coded with SNOMED CT."] =
            "In Ihrem Gesundheitsgraphen gespeichert: {0} Antworten{1}, codiert mit SNOMED CT.",
        ["{0}: {1} answers stored from {2}{3}"] = "{0}: {1} Antworten aus {2} gespeichert{3}",
        ["the 3D view"] = "der 3D-Ansicht",
        ["Your health graph is not open yet. Send your reports from your phone first."] =
            "Ihr Gesundheitsgraph ist noch nicht geöffnet. Senden Sie zuerst Ihre Befunde vom Telefon.",
        ["Claude, ChatGPT, Gemini or a local model (LM Studio / Ollama) connect locally via read-only stdio MCP."] =
            "Claude, ChatGPT, Gemini oder ein lokales Modell (LM Studio / Ollama) verbinden sich lokal per Nur-Lese-MCP über stdio.",
        ["What you ask is sent with the query results to that cloud provider over TLS. Choose LM Studio / Ollama for 100% offline local inference."] =
            "Was Sie fragen, wird mit den abgefragten Zeilen per TLS an diesen Anbieter gesendet. Wählen Sie LM Studio / Ollama für 100 % lokale KI ohne Cloud.",
        ["100% local on this PC: query rows never leave your machine when paired with a local model in LM Studio or Ollama."] =
            "100 % lokal auf diesem PC: Abgefragte Zeilen verlassen Ihren Rechner mit einem lokalen Modell in LM Studio oder Ollama nicht.",
        ["Not a medical device: help to understand your data and prepare questions for your doctor."] =
            "Kein Medizinprodukt: Hilfe, Ihre Daten zu verstehen und Fragen für Ihre Ärztin oder Ihren Arzt vorzubereiten.",
        ["How it works"] = "So funktioniert es",
        ["MSIX Package"] = "MSIX-Paket",
        ["Language"] = "Sprache",
        ["Tools"] = "Werkzeuge",
        ["Prompts"] = "Prompts",
        ["Guides"] = "Leitfäden",
        ["Security"] = "Sicherheit",
    };

    public static string T(string key, string lang) =>
        lang == "de" && German.TryGetValue(key, out var translated) ? translated : key;

    public static string Format(string key, string lang, params object[] args) =>
        string.Format(CultureInfo.CurrentCulture, T(key, lang), args);
}
