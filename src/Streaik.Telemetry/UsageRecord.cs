using System.Text.Json;

namespace Streaik.Telemetry;

public sealed class UsageRecord
{
    public const int MaxClientNameLength = 2048;

    public Guid Id { get; init; } = Guid.NewGuid();
    public DateTimeOffset Timestamp { get; init; } = DateTimeOffset.UtcNow;
    public required string UserId { get; init; }
    public string? ClientName { get; init; }
    public required string Endpoint { get; init; }
    public required string Provider { get; init; }
    public required string Model { get; init; }
    public required JsonElement Usage { get; init; }
    public decimal? Cost { get; init; }
    public long? InputTokens { get; init; }
    public long? OutputTokens { get; init; }
}

public interface IUsageWriter
{
    Task WriteAsync(UsageRecord record, CancellationToken cancellationToken);
}
