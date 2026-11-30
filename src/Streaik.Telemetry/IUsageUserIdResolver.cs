using System.Security.Claims;

namespace Streaik.Telemetry;

public interface IUsageUserIdResolver
{
    string? Resolve(ClaimsPrincipal? principal);
}

public sealed class EntraUsageUserIdResolver : IUsageUserIdResolver
{
    private const string MappedPrefix = "http://schemas.microsoft.com/identity/claims/";

    public string? Resolve(ClaimsPrincipal? principal)
    {
        if (principal is null) return null;
        foreach (var identity in principal.Identities)
        {
            if (!identity.IsAuthenticated || identity.FindFirst("idtyp")?.Value == "app") continue;
            var tenantId = identity.FindFirst("tid") ?? identity.FindFirst(MappedPrefix + "tenantid");
            var objectId = identity.FindFirst("oid") ?? identity.FindFirst(MappedPrefix + "objectidentifier");
            if (Guid.TryParse(tenantId?.Value, out var tenant) && tenant != Guid.Empty &&
                Guid.TryParse(objectId?.Value, out var user) && user != Guid.Empty)
                return $"entra:{tenant:D}:{user:D}";
        }
        return null;
    }
}
