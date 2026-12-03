#nullable enable

using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Klarbefund.Windows.HealthGraph;

public sealed class HealthGraphException(string message) : Exception(message);

public static class JsonHelpers
{
    public static Dictionary<string, object?> ParseObject(ReadOnlySpan<byte> utf8)
    {
        using var doc = JsonDocument.Parse(utf8.ToArray());
        if (doc.RootElement.ValueKind != JsonValueKind.Object)
            throw new HealthGraphException("not a JSON object");
        return ToClrObject(doc.RootElement);
    }

    public static Dictionary<string, object?> ParseObject(string json) =>
        ParseObject(Encoding.UTF8.GetBytes(json));

    public static Dictionary<string, object?> ToClrObject(JsonElement el)
    {
        var map = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var prop in el.EnumerateObject())
            map[prop.Name] = ToClrValue(prop.Value);
        return map;
    }

    public static List<object?> ToClrList(JsonElement el)
    {
        var list = new List<object?>();
        foreach (var item in el.EnumerateArray())
            list.Add(ToClrValue(item));
        return list;
    }

    public static object? ToClrValue(JsonElement el) => el.ValueKind switch
    {
        JsonValueKind.Null or JsonValueKind.Undefined => null,
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        JsonValueKind.String => el.GetString(),
        JsonValueKind.Number => el.TryGetInt64(out var i) && !el.GetRawText().Contains('.') && !el.GetRawText().Contains('e', StringComparison.OrdinalIgnoreCase)
            ? (object)i
            : el.GetDouble(),
        JsonValueKind.Array => ToClrList(el),
        JsonValueKind.Object => ToClrObject(el),
        _ => null
    };

    public static Dictionary<string, object?>? GetObject(this IReadOnlyDictionary<string, object?> map, string key) =>
        map.TryGetValue(key, out var val) && val is Dictionary<string, object?> d ? d : null;

    public static List<Dictionary<string, object?>> GetObjects(this IReadOnlyDictionary<string, object?> map, string key)
    {
        if (!map.TryGetValue(key, out var val) || val is not IEnumerable<object?> items)
            return [];
        var list = new List<Dictionary<string, object?>>();
        foreach (var item in items)
        {
            if (item is Dictionary<string, object?> dict)
                list.Add(dict);
        }
        return list;
    }

    public static string? GetString(this IReadOnlyDictionary<string, object?> map, string key) =>
        map.TryGetValue(key, out var val) && val is string s ? s : null;

    /// <summary>Python's <c>x.get(key) or None</c> for strings: empty counts as null.</summary>
    public static string? GetNonEmptyText(this IReadOnlyDictionary<string, object?> map, string key) =>
        map.TryGetValue(key, out var val) && val is string s && !string.IsNullOrEmpty(s) ? s : null;

    public static bool? GetBool(this IReadOnlyDictionary<string, object?> map, string key) =>
        map.TryGetValue(key, out var val) && val is bool b ? b : null;

    public static long? GetLong(this IReadOnlyDictionary<string, object?> map, string key)
    {
        if (!map.TryGetValue(key, out var val) || val is null || val is bool) return null;
        return val switch
        {
            long l => l,
            int i => i,
            double d => (long)d,
            float f => (long)f,
            _ => null
        };
    }

    public static List<object?> GetList(this IReadOnlyDictionary<string, object?> map, string key)
    {
        if (!map.TryGetValue(key, out var val) || val is not IEnumerable<object?> items || val is string)
            return [];
        return items as List<object?> ?? items.ToList();
    }

    public static List<string> GetStringList(this IReadOnlyDictionary<string, object?> map, string key)
    {
        if (!map.TryGetValue(key, out var val) || val is not IEnumerable<object?> items || val is string)
            return [];
        var list = new List<string>();
        foreach (var item in items)
        {
            if (item is string s)
                list.Add(s);
        }
        return list;
    }

    public static object? NormalizeValue(object? value) => value switch
    {
        null or DBNull => null,
        IReadOnlyDictionary<string, object?> map => map.ToDictionary(
            kv => kv.Key,
            kv => NormalizeValue(kv.Value),
            StringComparer.Ordinal),
        IEnumerable<object?> seq when value is not string => seq.Select(NormalizeValue).ToList(),
        _ => value
    };

    public static string SerializeJson(object? value) =>
        JsonSerializer.Serialize(NormalizeValue(value));

    public static double? TryGetNumber(object? value) => value switch
    {
        byte b => b,
        sbyte sb => sb,
        short s => s,
        ushort us => us,
        int i => i,
        uint ui => ui,
        long l => l,
        ulong ul => ul,
        float f => f,
        double d => d,
        decimal m => (double)m,
        _ => null
    };

    /// <summary>
    /// Byte-for-byte equivalent of Python's <c>json.dumps(value, sort_keys=True)</c>
    /// for stable deterministic fallback report IDs across Python, Swift, and C#.
    /// </summary>
    public static string PythonDumps(object? value)
    {
        var sb = new StringBuilder();
        AppendPythonJson(sb, value);
        return sb.ToString();
    }

    private static void AppendPythonJson(StringBuilder sb, object? value)
    {
        switch (value)
        {
            case null:
                sb.Append("null");
                break;
            case bool b:
                sb.Append(b ? "true" : "false");
                break;
            case int i:
                sb.Append(i.ToString(CultureInfo.InvariantCulture));
                break;
            case long l:
                sb.Append(l.ToString(CultureInfo.InvariantCulture));
                break;
            case float f:
                sb.Append(f.ToString("R", CultureInfo.InvariantCulture));
                break;
            case double d:
                sb.Append(FormatPythonFloat(d));
                break;
            case decimal dec:
                sb.Append(FormatPythonFloat((double)dec));
                break;
            case string s:
                AppendPythonString(sb, s);
                break;
            case IEnumerable<object?> list when value is not string && value is not IDictionary<string, object?>:
                sb.Append('[');
                var first = true;
                foreach (var item in list)
                {
                    if (!first) sb.Append(", ");
                    first = false;
                    AppendPythonJson(sb, item);
                }
                sb.Append(']');
                break;
            case IReadOnlyDictionary<string, object?> roMap:
                AppendPythonMap(sb, roMap);
                break;
            case IDictionary<string, object?> map:
                AppendPythonMap(sb, map);
                break;
            default:
                sb.Append("null");
                break;
        }
    }

    private static void AppendPythonMap(StringBuilder sb, IEnumerable<KeyValuePair<string, object?>> map)
    {
        sb.Append('{');
        var first = true;
        foreach (var kv in map.OrderBy(k => k.Key, StringComparer.Ordinal))
        {
            if (!first) sb.Append(", ");
            first = false;
            AppendPythonString(sb, kv.Key);
            sb.Append(": ");
            AppendPythonJson(sb, kv.Value);
        }
        sb.Append('}');
    }

    private static string FormatPythonFloat(double d)
    {
        var str = d.ToString("G17", CultureInfo.InvariantCulture);
        if (!str.Contains('.') && !str.Contains('E') && !str.Contains('e') && double.IsFinite(d))
            return str + ".0";
        return str.Replace('E', 'e');
    }

    private static void AppendPythonString(StringBuilder sb, string s)
    {
        sb.Append('"');
        foreach (var unit in s)
        {
            switch (unit)
            {
                case '"': sb.Append("\\\""); break;
                case '\\': sb.Append("\\\\"); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                case '\b': sb.Append("\\b"); break;
                case '\f': sb.Append("\\f"); break;
                case >= '\x20' and < '\x7f': sb.Append(unit); break;
                default: sb.Append($"\\u{(int)unit:x4}"); break;
            }
        }
        sb.Append('"');
    }

    public static string ToPlainString(object? value) => value switch
    {
        null => string.Empty,
        bool b => b ? "true" : "false",
        string s => s,
        byte or sbyte or short or ushort or int or uint or long or ulong =>
            Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty,
        float f => f.ToString("G9", CultureInfo.InvariantCulture),
        double d => d.ToString("G15", CultureInfo.InvariantCulture),
        decimal m => m.ToString(CultureInfo.InvariantCulture),
        IReadOnlyList<object?> list => "[" + string.Join(", ", list.Select(ToPlainString)) + "]",
        IEnumerable<object?> seq => "[" + string.Join(", ", seq.Select(ToPlainString)) + "]",
        _ => Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty
    };
}
