using System.Text.Json;

namespace Streaik.Telemetry;

public static class UsagePayload
{
    public static JsonElement Serialize(object usage, JsonSerializerOptions options)
    {
        try { return usage is JsonElement json ? json : JsonSerializer.SerializeToElement(usage, usage.GetType(), options); }
        catch (Exception error) when (error is JsonException or NotSupportedException or InvalidOperationException) { return default; }
    }

    /// <summary>Tests for observed units rather than a protocol's synthetic, zero-filled defaults.</summary>
    public static bool HasMeasurements(JsonElement usage) => usage.ValueKind == JsonValueKind.Object && HasMeasure(usage);

    internal static (long? Input, long? Output) TokenCounts(JsonElement usage) => (
        ReadCount(usage, "input_tokens", "inputTokens", "prompt_tokens", "promptTokens", "total_input_tokens"),
        ReadCount(usage, "output_tokens", "outputTokens", "completion_tokens", "completionTokens", "total_output_tokens"));

    private static long? ReadCount(JsonElement usage, params ReadOnlySpan<string> names)
    {
        foreach (var name in names)
            if (usage.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number
                && value.TryGetInt64(out var count) && count >= 0)
                return count;
        return null;
    }

    private static bool HasMeasure(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Number => value.TryGetDouble(out var number) && double.IsFinite(number) && number > 0,
        JsonValueKind.Array => value.EnumerateArray().Any(HasMeasure),
        JsonValueKind.Object => value.EnumerateObject().Any(field => !field.NameEquals("cost") && HasMeasure(field.Value)),
        _ => false
    };
}
