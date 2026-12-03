#nullable enable

using System.Globalization;

namespace Klarbefund.Windows.HealthGraph;

/// <summary>
/// German localization helper for the anamnesis, protocols, and clinical questions
/// (<c>health_graph/german.py</c>, matching <c>swift/Sources/HealthGraph/German.swift</c>).
/// Stored answers retain their <c>linkId</c>, codes, and English labels; this maps what a German UI shows.
/// </summary>
public static class GermanTexts
{
    public static Dictionary<string, object?> AnamnesisDe =>
        AnamnesisEngine.Data.GetObject("de") ?? [];

    public static Dictionary<string, object?> ProtocolsDe =>
        ProtocolEngine.Data.GetObject("de") ?? [];

    /// <summary>Formats YYYY-MM-DD (or longer ISO prefix) as DD.MM.YYYY.</summary>
    public static string Date(string iso)
    {
        var day = iso.Length >= 10 ? iso[..10] : iso;
        var parts = day.Split('-');
        return parts.Length == 3 ? $"{parts[2]}.{parts[1]}.{parts[0]}" : day;
    }

    private static Dictionary<string, object?>? ProtocolTexts(string id) =>
        ProtocolsDe.GetObject("protocols")?.GetObject(id);

    private static Dictionary<string, object?>? Item(string linkId, string? protocolId)
    {
        if (protocolId is not null && ProtocolTexts(protocolId)?.GetObject("items")?.GetObject(linkId) is { } pItem)
            return pItem;
        if (AnamnesisDe.GetObject("items")?.GetObject(linkId) is { } aItem)
            return aItem;
        foreach (var id in ProtocolEngine.Ids)
        {
            if (ProtocolTexts(id)?.GetObject("items")?.GetObject(linkId) is { } fallbackItem)
                return fallbackItem;
        }
        return null;
    }

    private static List<(string? ProtocolId, List<(string Code, string Label)> Options)> Definitions(
        string linkId, string? protocolId)
    {
        static List<(string Code, string Label)>? ProtocolOptions(string id, string targetLinkId)
        {
            var p = ProtocolEngine.Definition(id);
            if (p is null) return null;
            var it = ProtocolEngine.Items(p).FirstOrDefault(i => i.GetString("linkId") == targetLinkId);
            if (it is null) return null;
            var opts = new List<(string Code, string Label)>();
            foreach (var o in ProtocolEngine.Options(it))
            {
                if (o.GetString("code") is { } c)
                    opts.Add((c, o.GetString("label") ?? c));
            }
            return opts;
        }

        if (protocolId is not null)
            return ProtocolOptions(protocolId, linkId) is { } single ? [(protocolId, single)] : [];

        var output = new List<(string? ProtocolId, List<(string Code, string Label)> Options)>();
        if (AnamnesisEngine.Item(linkId) is { } anamItem)
        {
            var opts = new List<(string Code, string Label)>();
            foreach (var raw in anamItem.GetList("options"))
            {
                if (raw is IReadOnlyList<object?> pair && pair.Count == 3
                    && pair[0] is string c && pair[1] is string l)
                {
                    opts.Add((c, l));
                }
            }
            output.Add((null, opts));
        }

        foreach (var id in ProtocolEngine.Ids)
        {
            if (ProtocolOptions(id, linkId) is { } pOpts)
                output.Add((id, pOpts));
        }

        return output;
    }

    public static string? Question(string linkId, string? protocolId = null, string? context = null)
    {
        var text = Item(linkId, protocolId)?.GetNonEmptyText("text");
        if (text is null) return null;
        var fallback = AnamnesisDe.GetString("dateFallback") ?? "an dem Tag";
        return text.Replace("{date}", context is not null ? Date(context) : fallback, StringComparison.Ordinal);
    }

    public static string? Label(string linkId, string? protocolId, string code) =>
        Item(linkId, protocolId)?.GetObject("options")?.GetNonEmptyText(code);

    public static List<string>? Labels(
        string linkId, string? protocolId, IReadOnlyList<string> codes, IReadOnlyList<string> english)
    {
        if (codes.Count > 0)
        {
            var resolved = new List<string>(codes.Count);
            foreach (var code in codes)
            {
                if (Label(linkId, protocolId, code) is not { } de)
                    return null;
                resolved.Add(de);
            }
            return resolved;
        }

        foreach (var def in Definitions(linkId, protocolId))
        {
            var resolved = new List<string>(english.Count);
            var allMatched = true;
            foreach (var e in english)
            {
                var match = def.Options.FirstOrDefault(o => o.Label == e);
                if (string.IsNullOrEmpty(match.Code) || Label(linkId, def.ProtocolId, match.Code) is not { } de)
                {
                    allMatched = false;
                    break;
                }
                resolved.Add(de);
            }
            if (allMatched)
                return resolved;
        }
        return null;
    }

    public static string? ClinicalQuestion(string id, string key) =>
        AnamnesisDe.GetObject("questions")?.GetObject(id)?.GetNonEmptyText(key);

    public static string? ProtocolName(string id) => ProtocolTexts(id)?.GetNonEmptyText("name");
    public static string? ProtocolTitle(string id) => ProtocolTexts(id)?.GetNonEmptyText("title");
    public static string? ProtocolWhy(string id) => ProtocolTexts(id)?.GetNonEmptyText("why");

    public static List<string>? ProtocolCritical(string id)
    {
        var pt = ProtocolTexts(id);
        if (pt is null || !pt.ContainsKey("critical")) return null;
        return pt.GetStringList("critical");
    }

    public static string? Band(string protocolId, string english)
    {
        if (ProtocolEngine.Definition(protocolId) is { } p)
        {
            var bands = p.GetList("bands");
            for (var i = 0; i < bands.Count; i++)
            {
                if (bands[i] is IReadOnlyList<object?> b && b.Count == 3 && b[1] as string == english)
                {
                    var deBands = ProtocolTexts(protocolId)?.GetList("bands");
                    if (deBands is not null && i < deBands.Count
                        && deBands[i] is IReadOnlyList<object?> deRow && deRow.Count > 0
                        && deRow[0] is string label && !string.IsNullOrEmpty(label))
                    {
                        return label;
                    }
                    break;
                }
            }
        }
        return ProtocolsDe.GetObject("summaryBands")?.GetNonEmptyText(english);
    }

    public static string? BandMeaning(string protocolId, string english)
    {
        if (ProtocolEngine.Definition(protocolId) is not { } p)
            return null;
        var bands = p.GetList("bands");
        for (var i = 0; i < bands.Count; i++)
        {
            if (bands[i] is IReadOnlyList<object?> b && b.Count == 3 && b[1] as string == english)
            {
                var deBands = ProtocolTexts(protocolId)?.GetList("bands");
                if (deBands is not null && i < deBands.Count
                    && deBands[i] is IReadOnlyList<object?> deRow && deRow.Count > 1
                    && deRow[1] is string meaning && !string.IsNullOrEmpty(meaning))
                {
                    return meaning;
                }
                return null;
            }
        }
        return null;
    }

    public static string? Prefill(string key) =>
        ProtocolsDe.GetObject("prefill")?.GetNonEmptyText(key);

    public static string? Rule(string id, string key) =>
        AnamnesisDe.GetObject("rules")?.GetObject(id)?.GetNonEmptyText(key);

    public static string? Group(string id) =>
        AnamnesisDe.GetObject("groups")?.GetNonEmptyText(id);

    public static string? Test(string english)
    {
        foreach (var rule in AnamnesisEngine.Rules)
        {
            var id = rule.GetString("id");
            if (id is null) continue;
            var deRule = AnamnesisDe.GetObject("rules")?.GetObject(id);
            if (deRule is null) continue;

            var tests = rule.GetStringList("tests");
            var idx = tests.IndexOf(english);
            if (idx >= 0)
            {
                var deTests = deRule.GetStringList("tests");
                if (idx < deTests.Count && !string.IsNullOrEmpty(deTests[idx]))
                    return deTests[idx];
            }

            if (rule.GetObject("ifMissing") is { } missing)
            {
                foreach (var kv in missing)
                {
                    if (kv.Value as string == english)
                        return deRule.GetObject("ifMissing")?.GetNonEmptyText(kv.Key);
                }
            }
        }
        return null;
    }
}
