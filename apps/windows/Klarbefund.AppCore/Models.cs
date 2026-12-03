#nullable enable

using Klarbefund.Windows.HealthGraph;

namespace Klarbefund.Windows.AppCore;

public sealed record QuestionForMeItem(
    string Id,
    string Topic,
    string Status,
    string Why,
    string Note)
{
    public static QuestionForMeItem FromRow(IReadOnlyDictionary<string, string> row, string lang)
    {
        var id = row.GetValueOrDefault("question") ?? string.Empty;
        var status = row.GetValueOrDefault("status") ?? "unknown";
        string? NonEmpty(string key) =>
            row.TryGetValue(key, out var v) && !string.IsNullOrEmpty(v) ? v : null;

        List<string> ParseList(string key) =>
            (row.GetValueOrDefault(key) ?? string.Empty)
                .Trim('[', ']')
                .Split(", ", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .ToList();

        var de = lang == "de";
        var topic = (de ? GermanTexts.ClinicalQuestion(id, "topic") : null) ?? NonEmpty("topic") ?? id;
        var note = (de ? GermanTexts.ClinicalQuestion(id, "note") : null) ?? row.GetValueOrDefault("note") ?? string.Empty;

        var labels = ParseList("answer");
        if (de && NonEmpty("answerLink") is { } link)
        {
            if (GermanTexts.Labels(link, null, ParseList("answerCodes"), labels) is { } germanLabels)
                labels = germanLabels;
        }

        var answerText = string.Join(", ", labels);
        var whyParts = new List<string>();
        if (NonEmpty("age") is { } age)
            whyParts.Add(Strings.Format("age about {0}", lang, age));
        if (!string.IsNullOrEmpty(answerText))
            whyParts.Add(Strings.Format("your answer: {0}", lang, answerText));
        if (NonEmpty("measured") is { } measured)
        {
            var dateStr = de ? GermanTexts.Date(measured) : (measured.Length >= 10 ? measured[..10] : measured);
            whyParts.Add(Strings.Format("measured on {0}", lang, dateStr));
        }

        return new QuestionForMeItem(id, topic, status, string.Join("; ", whyParts), note);
    }
}

public sealed record GraphCountsSummary(
    int Reports,
    int Values,
    int Weeks,
    int Codes,
    int Ranges,
    IReadOnlyList<QuestionForMeItem> Questions)
{
    public static GraphCountsSummary Empty { get; } = new(0, 0, 0, 0, 0, []);
    public bool HasData => Values > 0 || Weeks > 0;
}
