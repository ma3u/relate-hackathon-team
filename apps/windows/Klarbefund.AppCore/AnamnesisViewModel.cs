#nullable enable

using Klarbefund.Windows.HealthGraph;

namespace Klarbefund.Windows.AppCore;

public sealed record AnamnesisOptionItem(string Code, string Label, bool IsRiskFactor);

public sealed record AnamnesisQuestionState(
    string Key,
    string LinkId,
    string Text,
    bool IsMultiple,
    bool IsMonthInput,
    IReadOnlyList<AnamnesisOptionItem> Options,
    IReadOnlyList<string> ContextItems,
    string? PrefillHint,
    IReadOnlyDictionary<string, object?>? EnableWhen)
{
    public bool IsEnabled(IReadOnlyDictionary<string, List<string>> selectedCodes)
    {
        if (EnableWhen is null || EnableWhen.Count == 0)
            return true;

        foreach (var kv in EnableWhen)
        {
            var wants = kv.Value switch
            {
                string s => [s],
                IEnumerable<string> sl => sl.ToList(),
                IEnumerable<object?> ol when kv.Value is not string => ol.OfType<string>().ToList(),
                _ => new List<string>(),
            };
            var given = selectedCodes.GetValueOrDefault(kv.Key) ?? [];
            if (!given.Any(g => wants.Contains(g, StringComparer.Ordinal)))
                return false;
        }
        return true;
    }
}

public sealed record AnamnesisProtocolItem(
    string Id,
    string Name,
    string Title,
    string Why,
    string Source,
    string? LastAnsweredText,
    IReadOnlyList<string> Critical,
    IReadOnlyList<AnamnesisQuestionState> Items);

public sealed record AnamnesisDataFinding(string Id, string Title, string Kind, string Why);
public sealed record AnamnesisKnownFact(string Fact, string Detail);

/// <summary>
/// Testable state backing the two-pane Anamnesis window:
/// data-driven findings/knowns/questions on top, validated clinical protocols alongside.
/// </summary>
public sealed class AnamnesisWorkspaceState
{
    public IReadOnlyList<AnamnesisDataFinding> Findings { get; private set; } = [];
    public IReadOnlyList<AnamnesisKnownFact> KnownFacts { get; private set; } = [];
    public IReadOnlyList<AnamnesisQuestionState> DataQuestions { get; private set; } = [];
    public IReadOnlyList<AnamnesisQuestionState> SkippedDataQuestions { get; private set; } = [];
    public IReadOnlyList<AnamnesisProtocolItem> Protocols { get; private set; } = [];

    // Editable selection maps keyed by (scope + ":" + questionKey) where scope is "data" or protocolId.
    private readonly Dictionary<string, List<string>> _selectedCodes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _freeText = new(StringComparer.Ordinal);

    public static AnamnesisWorkspaceState Load(AppController controller, string? languageOverride = null)
    {
        var state = new AnamnesisWorkspaceState();
        var lang = languageOverride ?? controller.LanguageCode;
        var de = lang == "de";

        var plan = controller.GetAnamnesisPlan(lang) ?? [];
        state.Findings = plan.GetObjects("findings")
            .Select(f => new AnamnesisDataFinding(
                f.GetString("id") ?? string.Empty,
                f.GetString("title") ?? string.Empty,
                f.GetString("kind") ?? "finding",
                f.GetString("why") ?? string.Empty))
            .ToList();

        state.KnownFacts = plan.GetObjects("known")
            .Select(k => new AnamnesisKnownFact(
                k.GetString("fact") ?? string.Empty,
                k.GetString("detail") ?? string.Empty))
            .ToList();

        state.DataQuestions = plan.GetObjects("questions")
            .Select(q => new AnamnesisQuestionState(
                Key: q.GetString("key") ?? q.GetString("linkId") ?? string.Empty,
                LinkId: q.GetString("linkId") ?? string.Empty,
                Text: q.GetString("text") ?? string.Empty,
                IsMultiple: q.GetBool("multiple") == true,
                IsMonthInput: false,
                Options: q.GetObjects("options")
                    .Select(o => new AnamnesisOptionItem(
                        o.GetString("code") ?? string.Empty,
                        o.GetString("label") ?? string.Empty,
                        o.GetBool("riskFactor") == true))
                    .ToList(),
                ContextItems: q.GetStringList("basedOn"),
                PrefillHint: null,
                EnableWhen: null))
            .ToList();

        state.SkippedDataQuestions = plan.GetObjects("skipped")
            .Select(s => new AnamnesisQuestionState(
                Key: s.GetString("key") ?? string.Empty,
                LinkId: s.GetString("linkId") ?? string.Empty,
                Text: s.GetString("reason") ?? string.Empty,
                IsMultiple: false,
                IsMonthInput: false,
                Options: [],
                ContextItems: [],
                PrefillHint: null,
                EnableWhen: null))
            .ToList();

        var protoPlan = controller.GetProtocolWorkspaceData(lang) ?? [];
        var protoList = new List<AnamnesisProtocolItem>();
        foreach (var p in protoPlan.GetObjects("protocols"))
        {
            var pid = p.GetString("id") ?? string.Empty;
            var last = p.GetObject("lastAnswered");
            string? lastText = null;
            if (last is not null)
            {
                var dateRaw = last.GetString("authored") ?? string.Empty;
                var day = dateRaw.Length >= 10 ? dateRaw[..10] : dateRaw;
                if (de) day = GermanTexts.Date(day);
                var rawBand = last.GetNonEmptyText("band");
                var band = rawBand is null ? string.Empty : " · " + ((de ? GermanTexts.Band(pid, rawBand) : null) ?? rawBand);
                lastText = $"{day}{band}";
            }

            var qItems = new List<AnamnesisQuestionState>();
            foreach (var it in p.GetObjects("items"))
            {
                var linkId = it.GetString("linkId") ?? string.Empty;
                var isMonth = string.Equals(it.GetString("type"), "month", StringComparison.Ordinal);
                var pre = it.GetObject("prefilled");
                var preHint = pre?.GetNonEmptyText("text") ?? it.GetNonEmptyText("prefillFrom");

                if (pre?.GetNonEmptyText("code") is { } preCode)
                    state._selectedCodes[$"{pid}:{linkId}"] = [preCode];
                else if (isMonth && pre?.GetNonEmptyText("value") is { } preMonth)
                    state._freeText[$"{pid}:{linkId}"] = preMonth;

                var opts = it.GetObjects("options")
                    .Select(o => new AnamnesisOptionItem(
                        o.GetString("code") ?? string.Empty,
                        o.GetString("label") ?? string.Empty,
                        o.GetBool("riskFactor") == true))
                    .ToList();

                qItems.Add(new AnamnesisQuestionState(
                    Key: linkId,
                    LinkId: linkId,
                    Text: it.GetString("text") ?? string.Empty,
                    IsMultiple: it.GetBool("multiple") == true,
                    IsMonthInput: isMonth,
                    Options: opts,
                    ContextItems: [],
                    PrefillHint: preHint,
                    EnableWhen: it.GetObject("enableWhen")));
            }

            protoList.Add(new AnamnesisProtocolItem(
                pid,
                p.GetString("name") ?? pid,
                p.GetString("title") ?? string.Empty,
                p.GetString("why") ?? string.Empty,
                p.GetString("source") ?? string.Empty,
                lastText,
                p.GetStringList("critical"),
                qItems));
        }

        state.Protocols = protoList;
        return state;
    }

    public IReadOnlyList<string> GetSelectedCodes(string scope, string key) =>
        _selectedCodes.TryGetValue($"{scope}:{key}", out var list) ? list : [];

    public IReadOnlyDictionary<string, List<string>> GetScopeCodeMap(string scope)
    {
        var prefix = scope + ":";
        var map = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var kv in _selectedCodes)
        {
            if (kv.Key.StartsWith(prefix, StringComparison.Ordinal))
                map[kv.Key[prefix.Length..]] = kv.Value;
        }
        return map;
    }

    public string GetFreeText(string scope, string key) =>
        _freeText.TryGetValue($"{scope}:{key}", out var val) ? val : string.Empty;

    public void SetSingleOption(string scope, string key, string code) =>
        _selectedCodes[$"{scope}:{key}"] = [code];

    public void ToggleMultiOption(string scope, string key, string code, bool selected)
    {
        var fullKey = $"{scope}:{key}";
        if (!_selectedCodes.TryGetValue(fullKey, out var list))
        {
            list = [];
            _selectedCodes[fullKey] = list;
        }
        if (selected)
        {
            if (!list.Contains(code, StringComparer.Ordinal))
                list.Add(code);
        }
        else
        {
            list.RemoveAll(x => string.Equals(x, code, StringComparison.Ordinal));
        }
    }

    public void SetFreeText(string scope, string key, string text) =>
        _freeText[$"{scope}:{key}"] = text;

    public Dictionary<string, object?> BuildDataAnswersPayload()
    {
        var payload = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var q in DataQuestions)
        {
            var codes = GetSelectedCodes("data", q.Key);
            var txt = GetFreeText("data", q.Key).Trim();
            if (codes.Count == 0 && string.IsNullOrEmpty(txt))
                continue;
            payload[q.Key] = string.IsNullOrEmpty(txt)
                ? (q.IsMultiple ? codes.ToList() : codes[0])
                : new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["codes"] = codes.ToList(),
                    ["text"] = txt,
                };
        }
        return payload;
    }

    public Dictionary<string, object?> BuildProtocolAnswersPayload(AnamnesisProtocolItem protocol)
    {
        var scopeMap = GetScopeCodeMap(protocol.Id);
        var payload = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var item in protocol.Items)
        {
            if (!item.IsEnabled(scopeMap))
                continue;

            var txt = GetFreeText(protocol.Id, item.Key).Trim();
            if (item.IsMonthInput)
            {
                if (!string.IsNullOrEmpty(txt))
                    payload[item.Key] = txt;
                continue;
            }

            var codes = GetSelectedCodes(protocol.Id, item.Key);
            if (codes.Count == 0 && string.IsNullOrEmpty(txt))
                continue;

            payload[item.Key] = string.IsNullOrEmpty(txt)
                ? (item.IsMultiple ? codes.ToList() : codes[0])
                : new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["codes"] = codes.ToList(),
                    ["text"] = txt,
                };
        }
        return payload;
    }
}
