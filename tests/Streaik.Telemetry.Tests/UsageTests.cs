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
    [InlineData("""{"input_tokens":2,"cache_creation_input_tokens":12962,"cache_read_input_tokens":115202,"output_tokens":1465}""", 128166L, 1465L)]
    [InlineData("""{"input_tokens":4,"cache_creation_input_tokens":44150,"cache_read_input_tokens":null,"output_tokens":1688}""", 44154L, 1688L)]
    [InlineData("""{"input_tokens":1437,"input_tokens_details":{"cache_write_tokens":1082,"cached_tokens":12},"output_tokens":2}""", 1437L, 2L)]
    [InlineData("""{"promptTokens":1437,"completionTokens":2,"totalTokens":1439}""", 1437L, 2L)]
    [InlineData("""{"input_tokens":9223372036854775807,"cache_read_input_tokens":1,"output_tokens":2}""", null, 2L)]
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
        Assert.Null(services.GetService<IUsageReader>());
    }

    [Fact]
    public async Task SqlReaderRejectsInvalidPageArgumentsBeforeConnecting()
    {
        using var services = new ServiceCollection().AddStreaikSqlUsageTelemetry<EntraUsageUserIdResolver>(
            "Server=localhost;Database=StreaikTelemetry;Integrated Security=true").BuildServiceProvider();
        var reader = services.GetRequiredService<IUsageReader>();
        Assert.Equal(50, new UsagePageRequest().GetSize());
        await Assert.ThrowsAsync<UsageQueryException>(() => reader.ListUsersAsync(new(101), CancellationToken.None));
        await Assert.ThrowsAsync<UsageQueryException>(() => reader.ListEndpointsAsync(new(Cursor: "invalid!"), CancellationToken.None));
        var now = DateTimeOffset.UtcNow;
        await Assert.ThrowsAsync<UsageQueryException>(() => reader.ListEventsAsync(new(), new(From: now, To: now), CancellationToken.None));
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
        var upgrade = db.GetService<IMigrator>().GenerateScript(fromMigration: "InitialUsage", toMigration: "AddUsageTokenCounts");
        Assert.Contains("ALTER TABLE [dbo].[UsageRecords] ADD [InputTokens] bigint NULL;", upgrade);
        Assert.Contains("ALTER TABLE [dbo].[UsageRecords] ADD [OutputTokens] bigint NULL;", upgrade);
        Assert.DoesNotContain("[TotalTokens]", upgrade);
        Assert.DoesNotContain("UPDATE [dbo].[UsageRecords]", upgrade);
        Assert.False(db.Database.HasPendingModelChanges());
    }

    [Fact]
    public void NormalizationScriptsBackfillBeforeRemovingEitherRepresentation()
    {
        using var db = new UsageDbContext(new DbContextOptionsBuilder<UsageDbContext>()
            .UseSqlServer("Server=localhost;Database=StreaikTelemetry;Integrated Security=true").Options);
        var migrator = db.GetService<IMigrator>();
        var projection = db.Model.FindEntityType(typeof(UsageRecord))!;
        Assert.Null(projection.FindPrimaryKey());
        Assert.Equal("UsageRecordsExpanded", projection.GetViewName());

        var upgrade = migrator.GenerateScript("AddUsageTokenCounts", "NormalizeUsageDimensions", MigrationsSqlGenerationOptions.Idempotent);
        Assert.Contains("CREATE UNIQUE INDEX [IX_UsageSubjects_Digest]", upgrade);
        Assert.Contains("CREATE UNIQUE INDEX [IX_UsageEndpoints_Digest]", upgrade);
        Assert.Contains("CREATE UNIQUE INDEX [IX_UsageTargets_Digest]", upgrade);
        Assert.Contains("[Model] nvarchar(max) NOT NULL", upgrade);
        Assert.Contains("CREATE INDEX [IX_UsageRecords_SubjectId_Timestamp]", upgrade);
        Assert.Contains("FOREIGN KEY ([SubjectId])", upgrade);
        Assert.Contains("FOREIGN KEY ([EndpointId])", upgrade);
        Assert.Contains("FOREIGN KEY ([TargetId])", upgrade);
        Assert.Contains("CREATE VIEW [dbo].[UsageRecordsExpanded]", upgrade);
        AssertOrdered(upgrade, "BEGIN TRANSACTION", "UPDATE r SET [SubjectId]", "THROW 51001",
            "ALTER COLUMN [SubjectId] int NOT NULL", "DROP COLUMN [UserId]", "COMMIT");

        var downgrade = migrator.GenerateScript("NormalizeUsageDimensions", "AddUsageTokenCounts");
        AssertOrdered(downgrade, "BEGIN TRANSACTION", "ADD [UserId] nvarchar(400) NULL", "UPDATE r SET [UserId]",
            "THROW 51002", "ALTER COLUMN [UserId] nvarchar(400) NOT NULL", "DROP COLUMN [SubjectId]", "COMMIT");
        Assert.DoesNotContain("DROP TABLE [dbo].[UsageRecords]", upgrade);
        Assert.DoesNotContain("DROP TABLE [dbo].[UsageRecords]", downgrade);
    }

    [Fact]
    public void ClientNormalizationScriptsBackfillBeforeRemovingEitherRepresentation()
    {
        using var db = new UsageDbContext(new DbContextOptionsBuilder<UsageDbContext>()
            .UseSqlServer("Server=localhost;Database=StreaikTelemetry;Integrated Security=true").Options);
        var migrator = db.GetService<IMigrator>();

        var upgrade = migrator.GenerateScript("AddUsageClientName", "NormalizeUsageClients", MigrationsSqlGenerationOptions.Idempotent);
        Assert.Contains("[ClientName] nvarchar(2048) NOT NULL", upgrade);
        Assert.Contains("CREATE UNIQUE INDEX [IX_UsageClients_Digest]", upgrade);
        Assert.Contains("FOREIGN KEY ([ClientId]) REFERENCES [dbo].[UsageClients] ([Id])", upgrade);
        AssertOrdered(upgrade, "BEGIN TRANSACTION", "ADD [ClientId] int NULL", "INSERT INTO [dbo].[UsageClients]",
            "UPDATE r SET [ClientId]", "THROW 51003", "ALTER VIEW [dbo].[UsageRecordsExpanded]",
            "LEFT JOIN [dbo].[UsageClients]", "DROP COLUMN [ClientName]", "COMMIT");

        var downgrade = migrator.GenerateScript("NormalizeUsageClients", "AddUsageClientName");
        AssertOrdered(downgrade, "BEGIN TRANSACTION", "ADD [ClientName] nvarchar(2048) NULL", "UPDATE r SET [ClientName]",
            "ALTER VIEW [dbo].[UsageRecordsExpanded]", "DROP TABLE [dbo].[UsageClients]", "DROP COLUMN [ClientId]", "COMMIT");
    }

    private static void AssertOrdered(string sql, params string[] statements)
    {
        var offset = 0;
        foreach (var statement in statements)
        {
            var index = sql.IndexOf(statement, offset, StringComparison.Ordinal);
            Assert.True(index >= 0, $"Expected SQL after offset {offset}: {statement}");
            offset = index + statement.Length;
        }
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
