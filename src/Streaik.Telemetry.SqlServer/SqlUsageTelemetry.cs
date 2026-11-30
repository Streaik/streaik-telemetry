using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Streaik.Telemetry.SqlServer;

public static class SqlUsageTelemetry
{
    public const string ConnectionStringName = "StreaikTelemetry";

    public static IServiceCollection AddStreaikSqlUsageTelemetry<TUserIdResolver>(this IServiceCollection services,
        string? connectionString) where TUserIdResolver : class, IUsageUserIdResolver
    {
        if (string.IsNullOrWhiteSpace(connectionString)) return services;
        services.AddLogging();
        services.AddDbContextFactory<UsageDbContext>(options => options.UseSqlServer(connectionString));
        services.TryAddSingleton<IUsageUserIdResolver, TUserIdResolver>();
        services.TryAddSingleton<IUsageWriter, SqlUsageWriter>();
        services.TryAddSingleton<UsageRecorder>();
        return services;
    }
}

internal sealed class SqlUsageWriter(IDbContextFactory<UsageDbContext> factory) : IUsageWriter
{
    public async Task WriteAsync(UsageRecord record, CancellationToken cancellationToken)
    {
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        db.UsageRecords.Add(record);
        await db.SaveChangesAsync(cancellationToken);
    }
}

internal sealed class UsageDbContextDesignFactory : IDesignTimeDbContextFactory<UsageDbContext>
{
    public UsageDbContext CreateDbContext(string[] args)
    {
        // The local default allows migration scripts to be generated without credentials or a running database.
        var connection = Environment.GetEnvironmentVariable("ConnectionStrings__StreaikTelemetry")
            ?? "Server=localhost;Database=StreaikTelemetry;Integrated Security=true";
        return new(new DbContextOptionsBuilder<UsageDbContext>().UseSqlServer(connection).Options);
    }
}
