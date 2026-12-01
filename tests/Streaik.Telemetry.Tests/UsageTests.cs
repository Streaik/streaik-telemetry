using System.Security.Claims;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Streaik.Telemetry.SqlServer;

namespace Streaik.Telemetry.Tests;

public sealed class UsageTests
{
    private const string Tenant = "11111111-1111-4111-8111-111111111111";
    private const string ObjectId = "abcdefab-cdef-4abc-8def-abcdefabcdef";

    [Fact]
    public void RawAndMappedEntraClaimsShareAKeyAndUnauthenticatedClaimsAreIgnored()
    {
        var resolver = new EntraUsageUserIdResolver();
        Assert.Equal($"entra:{Tenant}:{ObjectId}", resolver.Resolve(Principal("tid", "oid", "access")));
        const string prefix = "http://schemas.microsoft.com/identity/claims/";
        Assert.Equal(resolver.Resolve(Principal("tid", "oid", "access")),
            resolver.Resolve(Principal(prefix + "tenantid", prefix + "objectidentifier", "Bearer")));
        Assert.Null(resolver.Resolve(Principal("tid", "oid", null)));
        Assert.Null(resolver.Resolve(Principal("tid", "sub", "access")));
    }

    [Fact]
    public async Task RecorderSkipsPlaceholdersAndAllowsAnIndependentIdentityResolver()
    {
        var writer = new MemoryWriter();
        var recorder = new UsageRecorder(writer, new AlternateUser(), NullLogger<UsageRecorder>.Instance);
        foreach (var payload in new[] { "null", "{}", "{\"input_tokens\":0,\"output_tokens\":null}", "{\"cost\":1}" })
            await recorder.RecordAsync(null, "MCP", "openai", "model", JsonSerializer.Deserialize<JsonElement>(payload));

        using (var document = JsonDocument.Parse("{\"input_tokens\":3,\"details\":{\"cached_tokens\":1}}"))
            await recorder.RecordAsync(null, "MCP", "openai", "model", document.RootElement, 0m);

        var record = Assert.Single(writer.Rows);
        Assert.Equal("alternate:123", record.UserId);
        Assert.Equal(0m, record.Cost);
        Assert.Equal(3L, record.InputTokens);
        Assert.Null(record.OutputTokens);
        Assert.Equal(1, record.Usage.GetProperty("details").GetProperty("cached_tokens").GetInt32());
    }

    [Theory]
    [InlineData("""{"input_tokens":5,"output_tokens":2,"total_tokens":99}""", 5L, 2L)]
    [InlineData("""{"inputTokens":0,"outputTokens":2}""", 0L, 2L)]
    [InlineData("""{"prompt_tokens":5,"completion_tokens":0}""", 5L, 0L)]
    [InlineData("""{"promptTokens":5,"completionTokens":2}""", 5L, 2L)]
    [InlineData("""{"total_input_tokens":3000000000,"total_output_tokens":2}""", 3000000000L, 2L)]
    [InlineData("""{"input_tokens":-1,"output_tokens":2.5,"total_tokens":10}""", null, null)]
    [InlineData("""{"input_tokens":"5","output_tokens":9223372036854775808}""", null, null)]
    [InlineData("""{"details":{"input_tokens":5},"total_tokens":5}""", null, null)]
    public async Task RecorderReadsOnlyReportedTopLevelTokenCounts(string json, long? input, long? output)
    {
        var writer = new MemoryWriter();
        var recorder = new UsageRecorder(writer, new AlternateUser(), NullLogger<UsageRecorder>.Instance);
        using var document = JsonDocument.Parse(json);
        await recorder.RecordAsync(null, "/usage", "provider", "model", document.RootElement, 0.125m);
        var record = Assert.Single(writer.Rows);
        Assert.Equal(input, record.InputTokens);
        Assert.Equal(output, record.OutputTokens);
        Assert.Equal(0.125m, record.Cost);
        Assert.True(JsonElement.DeepEquals(document.RootElement, record.Usage));
    }

    [Fact]
    public void SqlTelemetryIsNotRegisteredWithoutAConnectionString()
    {
        using var services = new ServiceCollection().AddStreaikSqlUsageTelemetry<EntraUsageUserIdResolver>(null)
            .BuildServiceProvider();
        Assert.Null(services.GetService<UsageRecorder>());
    }

    [Fact]
    public void SqlModelAndMigrationPreserveJsonAndCostPrecision()
    {
        using var services = new ServiceCollection().AddStreaikSqlUsageTelemetry<EntraUsageUserIdResolver>(
            "Server=localhost;Database=StreaikTelemetry;Integrated Security=true").BuildServiceProvider();
        using var db = services.GetRequiredService<IDbContextFactory<UsageDbContext>>().CreateDbContext();
        var entity = db.Model.FindEntityType(typeof(UsageRecord))!;
        var converter = entity.FindProperty(nameof(UsageRecord.Usage))!.GetValueConverter()!;
        var json = JsonSerializer.Deserialize<JsonElement>("{\"input_tokens\":7,\"details\":{\"cached_tokens\":2}}");
        Assert.Equal(json.GetRawText(), converter.ConvertToProvider(json));
        Assert.True(JsonElement.DeepEquals(json, Assert.IsType<JsonElement>(converter.ConvertFromProvider(json.GetRawText()))));
        var sql = db.GetService<IMigrator>().GenerateScript(options: MigrationsSqlGenerationOptions.Idempotent);
        Assert.Contains("CREATE TABLE [dbo].[UsageRecords]", sql);
        Assert.Contains("[Usage] nvarchar(max) NOT NULL", sql);
        Assert.Contains("[Cost] decimal(28,12) NULL", sql);
        Assert.Contains("IX_UsageRecords_UserId_Timestamp", sql);
        var upgrade = db.GetService<IMigrator>().GenerateScript(fromMigration: "InitialUsage");
        Assert.Contains("ALTER TABLE [dbo].[UsageRecords] ADD [InputTokens] bigint NULL;", upgrade);
        Assert.Contains("ALTER TABLE [dbo].[UsageRecords] ADD [OutputTokens] bigint NULL;", upgrade);
        Assert.DoesNotContain("[TotalTokens]", upgrade);
        Assert.DoesNotContain("UPDATE [dbo].[UsageRecords]", upgrade);
        Assert.False(db.Database.HasPendingModelChanges());
    }

    private static ClaimsPrincipal Principal(string tenant, string user, string? authenticationType)
        => new(new ClaimsIdentity([new(tenant, Tenant), new(user, ObjectId.ToUpperInvariant())], authenticationType));

    private sealed class AlternateUser : IUsageUserIdResolver
    {
        public string Resolve(ClaimsPrincipal? principal) => "alternate:123";
    }

    private sealed class MemoryWriter : IUsageWriter
    {
        public List<UsageRecord> Rows { get; } = [];
        public Task WriteAsync(UsageRecord record, CancellationToken cancellationToken)
        {
            Rows.Add(record);
            return Task.CompletedTask;
        }
    }
}
