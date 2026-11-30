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

    private static bool HasMeasure(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Number => value.TryGetDouble(out var number) && double.IsFinite(number) && number > 0,
        JsonValueKind.Array => value.EnumerateArray().Any(HasMeasure),
        JsonValueKind.Object => value.EnumerateObject().Any(field => !field.NameEquals("cost") && HasMeasure(field.Value)),
        _ => false
    };
}
