namespace Streaik.Telemetry.SqlServer;

internal sealed class UsageSubject
{
    public int Id { get; set; }
    public required string Subject { get; init; }
    public required byte[] Digest { get; init; }
}

internal sealed class UsageEndpoint
{
    public int Id { get; set; }
    public required string Endpoint { get; init; }
    public required byte[] Digest { get; init; }
}

internal sealed class UsageTarget
{
    public int Id { get; set; }
    public required string Provider { get; init; }
    public required string Model { get; init; }
    public required byte[] Digest { get; init; }
}

internal sealed class UsageEventRow
{
    public string? ClientName { get; init; }
    public Guid Id { get; init; }
    public DateTimeOffset Timestamp { get; init; }
    public int SubjectId { get; init; }
    public int EndpointId { get; init; }
    public int TargetId { get; init; }
    public required string Usage { get; init; }
    public decimal? Cost { get; init; }
    public long? InputTokens { get; init; }
    public long? OutputTokens { get; init; }
}
