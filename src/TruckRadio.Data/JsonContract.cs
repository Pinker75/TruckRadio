using System.Text.Json;
using System.Text.RegularExpressions;

namespace TruckRadio.Data;

// Deliberately limited vocabulary of the existing repository schemas; not general JSON Schema.
internal static class JsonContract
{
    public static void UniqueProperties(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Object) {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var p in value.EnumerateObject()) { Require(names.Add(p.Name)); UniqueProperties(p.Value); }
        } else if (value.ValueKind == JsonValueKind.Array) foreach (var v in value.EnumerateArray()) UniqueProperties(v);
    }
    public static void Validate(JsonElement value, JsonElement schema, JsonElement root)
    {
        if (schema.TryGetProperty("$ref", out var reference)) {
            var path = reference.GetString()!;
            Require(path.StartsWith("#/$defs/", StringComparison.Ordinal));
            Validate(value, root.GetProperty("$defs").GetProperty(path[8..]), root); return;
        }
        if (schema.TryGetProperty("const", out var constant)) Require(Equal(value, constant));
        if (schema.TryGetProperty("enum", out var choices)) Require(choices.EnumerateArray().Any(c => Equal(value, c)));
        if (schema.TryGetProperty("type", out var type)) {
            var types = type.ValueKind == JsonValueKind.Array ? type.EnumerateArray().Select(t => t.GetString()) : [type.GetString()];
            Require(types.Any(t => t switch {
                "object" => value.ValueKind == JsonValueKind.Object, "array" => value.ValueKind == JsonValueKind.Array,
                "string" => value.ValueKind == JsonValueKind.String, "null" => value.ValueKind == JsonValueKind.Null,
                "boolean" => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
                "number" => value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var d) && double.IsFinite(d),
                "integer" => value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var d) && double.IsFinite(d) && d == Math.Truncate(d),
                _ => false }));
        }
        if (value.ValueKind == JsonValueKind.Object) {
            if (schema.TryGetProperty("required", out var required)) foreach (var p in required.EnumerateArray()) Require(value.TryGetProperty(p.GetString()!, out _));
            schema.TryGetProperty("properties", out var properties);
            schema.TryGetProperty("additionalProperties", out var additional);
            foreach (var p in value.EnumerateObject()) {
                if (properties.ValueKind == JsonValueKind.Object && properties.TryGetProperty(p.Name, out var child)) Validate(p.Value, child, root);
                else if (additional.ValueKind == JsonValueKind.Object) Validate(p.Value, additional, root);
                else Require(additional.ValueKind != JsonValueKind.False);
            }
        } else if (value.ValueKind == JsonValueKind.Array) {
            if (schema.TryGetProperty("minItems", out var count)) Require(value.GetArrayLength() >= count.GetInt32());
            if (schema.TryGetProperty("items", out var items)) foreach (var v in value.EnumerateArray()) Validate(v, items, root);
        } else if (value.ValueKind == JsonValueKind.String) {
            var s = value.GetString()!;
            if (schema.TryGetProperty("minLength", out var min)) Require(s.Length >= min.GetInt32());
            if (schema.TryGetProperty("pattern", out var pattern)) Require(Regex.IsMatch(s, pattern.GetString()!, RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)));
        } else if (value.ValueKind == JsonValueKind.Number) {
            Require(value.TryGetDouble(out var n) && double.IsFinite(n));
            if (schema.TryGetProperty("minimum", out var min)) Require(n >= min.GetDouble());
            if (schema.TryGetProperty("exclusiveMinimum", out var exclusive)) Require(n > exclusive.GetDouble());
        }
    }
    public static bool Equal(JsonElement a, JsonElement b) => JsonElement.DeepEquals(a, b);
    public static void Require(bool condition) { if (!condition) throw new InvalidDataException("Catalog contract rejected"); }
}
