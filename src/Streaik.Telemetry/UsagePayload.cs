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

    internal static (long? Input, long? Output) TokenCounts(JsonElement usage)
    {
        var input = ReadCount(usage, "input_tokens", "inputTokens", "prompt_tokens", "promptTokens", "total_input_tokens");
        // The Messages usage shape counts uncached input separately, regardless of
        // provider. Responses and Chat totals already include their nested cache details.
        var creation = ReadCount(usage, "cache_creation_input_tokens");
        var cacheRead = ReadCount(usage, "cache_read_input_tokens");
        if ((creation.HasValue || cacheRead.HasValue) && ReadCount(usage, "input_tokens") is { } uncached)
        {
            var written = creation ?? 0;
            var read = cacheRead ?? 0;
            input = uncached <= long.MaxValue - written && uncached + written <= long.MaxValue - read
                ? uncached + written + read : null;
        }
        return (input, ReadCount(usage, "output_tokens", "outputTokens", "completion_tokens", "completionTokens", "total_output_tokens"));
    }

    internal static (long? Input, long? Output) GoogleTokenCounts(JsonElement usage)
    {
        // Interactions already includes cache reads in input; tool prompts and thoughts are separate.
        var input = ReadCount(usage, "total_input_tokens");
        var output = ReadCount(usage, "total_output_tokens");
        var (fallbackInput, fallbackOutput) = TokenCounts(usage);
        return (input is { } i ? Add(i, ReadCount(usage, "total_tool_use_tokens") ?? 0)
                : ReadCount(usage, "promptTokenCount") ?? fallbackInput,
            output is { } o ? Add(o, ReadCount(usage, "total_thought_tokens") ?? 0)
                : ReadCount(usage, "candidatesTokenCount") ?? fallbackOutput);

        static long? Add(long count, long extra) => count <= long.MaxValue - extra ? count + extra : null;
    }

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
