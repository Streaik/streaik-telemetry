using System.ComponentModel;
using System.Text.Json;

namespace Streaik.Telemetry;

/// <summary>Reads all usage in the configured store. Hosts are responsible for authorization.</summary>
public interface IUsageReader
{
    Task<UsagePage<UsageUser>> ListUsersAsync(UsagePageRequest page, CancellationToken cancellationToken);
    Task<UsagePage<UsageEndpointInfo>> ListEndpointsAsync(UsagePageRequest page, CancellationToken cancellationToken);
    Task<UsagePage<UsageTargetInfo>> ListTargetsAsync(UsagePageRequest page, CancellationToken cancellationToken);
    Task<UsagePage<UsageEvent>> ListEventsAsync(UsagePageRequest page, UsageEventFilter filter, CancellationToken cancellationToken);
}

public sealed record UsagePageRequest(int? PageSize = null, string? Cursor = null)
{
    public const int DefaultSize = 50;
    public const int MaxSize = 100;

    public int GetSize() => PageSize switch
    {
        null => DefaultSize,
        >= 1 and <= MaxSize => PageSize.Value,
        _ => throw new UsageQueryException($"Page size must be between 1 and {MaxSize}.")
    };
}

/// <summary>Exact recorded user ID and a half-open time window, compared as UTC instants.</summary>
public sealed record UsageEventFilter(string? UserId = null, DateTimeOffset? From = null, DateTimeOffset? To = null);

public sealed class UsageQueryException(string message) : ArgumentException(message);

public sealed record UsagePage<T>(
    [property: Description("The items on this page.")] T[] Items,
    [property: Description("Pass this opaque cursor to the same tool with the same filters, or stop if null.")] string? NextCursor);

public sealed record UsageUser(
    [property: Description("The recorded user identifier; not a directory profile.")] string UserId,
    [property: Description("The client name from the user's most recent event that supplied one.")] string? ClientName = null);

public sealed record UsageEndpointInfo(string Endpoint);

public sealed record UsageTargetInfo(string Provider, string Model);

public sealed record UsageEvent(Guid Id, DateTimeOffset Timestamp, string UserId, string Endpoint, string Provider, string Model,
    long? InputTokens, long? OutputTokens, decimal? Cost,
    [property: Description("Provider-specific usage measurements recorded for the event.")] JsonElement Usage,
    [property: Description("The client name supplied for this event, if any.")] string? ClientName = null);
