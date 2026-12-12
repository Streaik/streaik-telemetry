using System.ComponentModel;
using System.Reflection;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Streaik.Mcp.Hosting;

namespace Streaik.Telemetry.Mcp;

public static class TelemetryMcp
{
    public const string Id = "ai-telemetry";
    public const string Path = "/" + Id;
    private const string Title = "AI Telemetry";
    private const string Description = "Read recorded AI usage, users, endpoints, and provider/model targets.";
    private const string Version = "1.0.0";
    private const string PageSizeHelp = "Items per page, from 1 to 100. Defaults to 50.";
    private const string CursorHelp = "Next cursor returned by the same tool. Omit to start from the first page.";
    private const string PageResult = " Returns items and a nextCursor; pass the cursor back with the same filters to read the next page.";

    /// <summary>Maps the protected transport if a telemetry reader is registered. Register shared MCP transport once per host.</summary>
    public static void MapStreaikTelemetryMcp(this WebApplication app, string authorizationPolicy, string? corsPolicy = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(authorizationPolicy);
        if (!app.Services.GetRequiredService<IServiceProviderIsService>().IsService(typeof(IUsageReader))) return;

        var tools = new McpServerPrimitiveCollection<McpServerTool>();
        foreach (var name in new[] { nameof(ListUsers), nameof(ListEndpoints), nameof(ListTargets), nameof(ListEvents) })
            tools.Add(McpServerTool.Create(typeof(TelemetryMcp).GetMethod(name, BindingFlags.Static | BindingFlags.NonPublic)!));

        var server = JsonSerializer.SerializeToElement(new Dictionary<string, object>
        {
            ["$schema"] = McpDiscovery.ServerSchema,
            ["name"] = Id,
            ["title"] = Title,
            ["description"] = Description,
            ["version"] = Version,
            ["remotes"] = new[] { new { type = "streamable-http" } },
        });
        app.MapStreaikMcpTransport(Path, server, session =>
        {
            session.ServerInfo = new Implementation { Name = Id, Title = Title, Description = Description, Version = Version };
            session.ToolCollection = tools;
        }, authorizationPolicy, corsPolicy);
    }

    [Description("List distinct recorded user identifiers and their last known client names. This is not a directory lookup." + PageResult)]
    [McpServerTool(Name = "ai_telemetry_list_users", Title = "List telemetry users", ReadOnly = true, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(UsagePage<UsageUser>))]
    private static Task<UsagePage<UsageUser>> ListUsers(IServiceProvider services, CancellationToken ct,
        [Description(PageSizeHelp)] int? pageSize = null, [Description(CursorHelp)] string? cursor = null) =>
        ReadAsync(() => services.GetRequiredService<IUsageReader>().ListUsersAsync(new(pageSize, cursor), ct));

    [Description("List distinct endpoints that recorded AI usage." + PageResult)]
    [McpServerTool(Name = "ai_telemetry_list_endpoints", Title = "List telemetry endpoints", ReadOnly = true, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(UsagePage<UsageEndpointInfo>))]
    private static Task<UsagePage<UsageEndpointInfo>> ListEndpoints(IServiceProvider services, CancellationToken ct,
        [Description(PageSizeHelp)] int? pageSize = null, [Description(CursorHelp)] string? cursor = null) =>
        ReadAsync(() => services.GetRequiredService<IUsageReader>().ListEndpointsAsync(new(pageSize, cursor), ct));

    [Description("List distinct provider and model pairs in AI telemetry." + PageResult)]
    [McpServerTool(Name = "ai_telemetry_list_targets", Title = "List telemetry targets", ReadOnly = true, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(UsagePage<UsageTargetInfo>))]
    private static Task<UsagePage<UsageTargetInfo>> ListTargets(IServiceProvider services, CancellationToken ct,
        [Description(PageSizeHelp)] int? pageSize = null, [Description(CursorHelp)] string? cursor = null) =>
        ReadAsync(() => services.GetRequiredService<IUsageReader>().ListTargetsAsync(new(pageSize, cursor), ct));

    [Description("List AI usage events with client names, token counts, cost, and provider measurements when available, newest first."
        + " Optional filters narrow the results to a user and time window." + PageResult)]
    [McpServerTool(Name = "ai_telemetry_list_events", Title = "List telemetry events", ReadOnly = true, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(UsagePage<UsageEvent>))]
    private static Task<UsagePage<UsageEvent>> ListEvents(IServiceProvider services, CancellationToken ct,
        [Description(PageSizeHelp)] int? pageSize = null, [Description(CursorHelp)] string? cursor = null,
        [Description("Only show this exact recorded user identifier.")] string? userId = null,
        [Description("Inclusive start time, as an ISO 8601 timestamp with an offset.")] DateTimeOffset? from = null,
        [Description("Exclusive end time, as an ISO 8601 timestamp with an offset.")] DateTimeOffset? to = null) =>
        ReadAsync(() => services.GetRequiredService<IUsageReader>().ListEventsAsync(new(pageSize, cursor), new(userId, from, to), ct));

    private static async Task<T> ReadAsync<T>(Func<Task<T>> read)
    {
        try { return await read(); }
        catch (UsageQueryException error) { throw new McpException(error.Message); }
    }
}
