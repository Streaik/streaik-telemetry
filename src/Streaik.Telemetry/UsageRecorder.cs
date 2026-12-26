using System.Security.Claims;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace Streaik.Telemetry;

/// <summary>Records explicitly selected AI usage. Storage failures do not fail the AI operation.</summary>
public sealed class UsageRecorder(IUsageWriter writer, IUsageUserIdResolver users, ILogger<UsageRecorder> logger)
{
    public Task RecordAsync(ClaimsPrincipal? principal, string endpoint, string provider, string model,
        JsonElement usage, decimal? cost = null, string? clientName = null)
        => RecordCoreAsync(principal, endpoint, provider, model, usage, cost, clientName, nativeGoogle: false);

    /// <summary>Records the upstream Google usage object, even when it has no recognized measurements.</summary>
    public Task RecordNativeGoogleAsync(ClaimsPrincipal? principal, string endpoint, string provider, string model,
        JsonElement usage, decimal? cost = null, string? clientName = null)
        => RecordCoreAsync(principal, endpoint, provider, model, usage, cost, clientName, nativeGoogle: true);

    private async Task RecordCoreAsync(ClaimsPrincipal? principal, string endpoint, string provider, string model,
        JsonElement usage, decimal? cost, string? clientName, bool nativeGoogle)
    {
        try
        {
            if (usage.ValueKind != JsonValueKind.Object || !nativeGoogle && !UsagePayload.HasMeasurements(usage)
                && !(cost is not null && !usage.EnumerateObject().Any())) return;
            if (users.Resolve(principal) is not { } userId || string.IsNullOrWhiteSpace(userId)) return;
            var (input, output) = nativeGoogle ? UsagePayload.GoogleTokenCounts(usage) : UsagePayload.TokenCounts(usage);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            await writer.WriteAsync(new UsageRecord
            {
                UserId = userId, Endpoint = endpoint, Provider = provider, Model = model, Usage = usage.Clone(), Cost = cost,
                ClientName = clientName is { Length: <= UsageRecord.MaxClientNameLength }
                    && !string.IsNullOrWhiteSpace(clientName) && !clientName.Any(char.IsControl) ? clientName : null,
                InputTokens = input, OutputTokens = output
            }, timeout.Token);
        }
        catch (Exception error)
        {
            // Do not log exceptions, parameters or claims that may carry connection or usage data.
            logger.LogWarning("Could not persist AI usage ({ErrorType}).", error.GetType().Name);
        }
    }
}
