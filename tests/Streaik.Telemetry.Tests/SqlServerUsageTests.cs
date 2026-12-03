using System.Data;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Streaik.Telemetry.SqlServer;

namespace Streaik.Telemetry.Tests;

public sealed class SqlServerUsageTests
{
    [SqlServerFact]
    public async Task UpAndDownPreserveEveryFieldAndDistinctLabelsIncludingNewEvents()
    {
        await WithDatabase(async (db, writer) =>
        {
            var longModel = new string('m', 4500) + "🎯";
            var original = new[]
            {
                Event(model: longModel),
                Event(model: longModel),
                Event(model: longModel + " "),
                Event(model: longModel + "\0"),
                Event(model: longModel, subject: "Subject", cost: 0m, input: 0, output: null),
                Event(model: longModel, subject: "subject ", cost: null, input: null, output: null),
                Event(model: longModel, endpoint: "/USAGE"),
                Event(model: longModel, provider: "provider "),
                Event(provider: "p:a", model: "b"),
                Event(provider: "p", model: "a:b")
            };

            await db.Database.MigrateAsync("AddUsageTokenCounts");
            foreach (var row in original)
                await InsertLegacyAsync(db, row);
            await AssertRows(db, original, normalized: false);

            await db.Database.MigrateAsync();
            await AssertRows(db, original, normalized: true);
            Assert.Equal(3, await CountAsync(db, "UsageSubjects"));
            Assert.Equal(2, await CountAsync(db, "UsageEndpoints"));
            Assert.Equal(6, await CountAsync(db, "UsageTargets"));

            var existingLabels = Event(model: longModel);
            var newLabels = Event(subject: "new subject", endpoint: "/v1/decisions", provider: "other", model: longModel + "new");
            await writer.WriteAsync(existingLabels, CancellationToken.None);
            await writer.WriteAsync(newLabels, CancellationToken.None);

            UsageRecord[] all = [.. original, existingLabels, newLabels];
            await AssertRows(db, all, normalized: true);
            Assert.Equal(4, await CountAsync(db, "UsageSubjects"));
            Assert.Equal(3, await CountAsync(db, "UsageEndpoints"));
            Assert.Equal(7, await CountAsync(db, "UsageTargets"));

            await db.Database.MigrateAsync("AddUsageTokenCounts");
            await AssertRows(db, all, normalized: false);
            await db.Database.MigrateAsync();
            await AssertRows(db, all, normalized: true);
        });
    }

    [SqlServerFact]
    public async Task FreshInstallReusesLookupsForParallelWritesAndRollsBackFailedEvents()
    {
        await WithDatabase(async (db, writer) =>
        {
            await db.Database.MigrateAsync();
            var rows = Enumerable.Range(0, 12).Select(_ => Event()).ToArray();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            await Task.WhenAll(rows.Select(row => writer.WriteAsync(row, timeout.Token)));

            Assert.Equal(1, await CountAsync(db, "UsageSubjects"));
            Assert.Equal(1, await CountAsync(db, "UsageEndpoints"));
            Assert.Equal(1, await CountAsync(db, "UsageTargets"));

            var duplicateId = Event(id: rows[0].Id, subject: "other subject", endpoint: "/other", model: "other model");
            await Assert.ThrowsAsync<SqlException>(() => writer.WriteAsync(duplicateId, CancellationToken.None));
            Assert.Equal(1, await CountAsync(db, "UsageSubjects"));
            Assert.Equal(1, await CountAsync(db, "UsageEndpoints"));
            Assert.Equal(1, await CountAsync(db, "UsageTargets"));
            await AssertRows(db, rows, normalized: true);
        });
    }

    private static async Task WithDatabase(Func<UsageDbContext, IUsageWriter, Task> run)
    {
        var connection = new SqlConnectionStringBuilder(Environment.GetEnvironmentVariable(SqlServerFactAttribute.Variable))
        {
            InitialCatalog = $"StreaikTelemetryTest_{Guid.NewGuid():N}",
            Pooling = true
        };
        await using var services = new ServiceCollection().AddStreaikSqlUsageTelemetry<EntraUsageUserIdResolver>(connection.ConnectionString)
            .BuildServiceProvider();
        await using var db = await services.GetRequiredService<IDbContextFactory<UsageDbContext>>().CreateDbContextAsync();
        try
        {
            await run(db, services.GetRequiredService<IUsageWriter>());
        }
        finally
        {
            await db.Database.EnsureDeletedAsync();
        }
    }

    private static UsageRecord Event(Guid? id = null, string subject = "subject", string endpoint = "/usage",
        string provider = "provider", string model = "model", decimal? cost = 0.012345678901m,
        long? input = 3_000_000_000, long? output = 0) => new()
    {
        Id = id ?? Guid.NewGuid(),
        Timestamp = new DateTimeOffset(2026, 12, 2, 5, 6, 7, TimeSpan.FromMinutes(90)).AddTicks(1234567),
        UserId = subject,
        Endpoint = endpoint,
        Provider = provider,
        Model = model,
        Cost = cost,
        InputTokens = input,
        OutputTokens = output,
        Usage = JsonSerializer.Deserialize<JsonElement>("""{ "input_tokens":3000000000, "details":{"cached_tokens":1} }""")
    };

    private static Task InsertLegacyAsync(UsageDbContext db, UsageRecord row) => db.Database.ExecuteSqlRawAsync(
        """
        INSERT INTO [dbo].[UsageRecords]
            ([Id], [Timestamp], [UserId], [Endpoint], [Provider], [Model], [Usage], [Cost], [InputTokens], [OutputTokens])
        VALUES (@id, @timestamp, @subject, @endpoint, @provider, @model, @usage, @cost, @input, @output);
        """, new object[]
        {
            new SqlParameter("@id", SqlDbType.UniqueIdentifier) { Value = row.Id },
            new SqlParameter("@timestamp", SqlDbType.DateTimeOffset) { Scale = 7, Value = row.Timestamp },
            new SqlParameter("@subject", SqlDbType.NVarChar, 400) { Value = row.UserId },
            new SqlParameter("@endpoint", SqlDbType.NVarChar, 512) { Value = row.Endpoint },
            new SqlParameter("@provider", SqlDbType.NVarChar, 128) { Value = row.Provider },
            new SqlParameter("@model", SqlDbType.NVarChar, -1) { Value = row.Model },
            new SqlParameter("@usage", SqlDbType.NVarChar, -1) { Value = row.Usage.GetRawText() },
            new SqlParameter("@cost", SqlDbType.Decimal) { Precision = 28, Scale = 12, Value = (object?)row.Cost ?? DBNull.Value },
            new SqlParameter("@input", SqlDbType.BigInt) { Value = (object?)row.InputTokens ?? DBNull.Value },
            new SqlParameter("@output", SqlDbType.BigInt) { Value = (object?)row.OutputTokens ?? DBNull.Value }
        });

    private static async Task AssertRows(UsageDbContext db, UsageRecord[] expected, bool normalized)
    {
        var query = normalized ? db.UsageRecords : db.UsageRecords.FromSqlRaw("SELECT * FROM [dbo].[UsageRecords]");
        var actual = await query.ToDictionaryAsync(row => row.Id);
        Assert.Equal(expected.Length, actual.Count);
        foreach (var row in expected)
        {
            var stored = actual[row.Id];
            Assert.True(row.Timestamp.EqualsExact(stored.Timestamp));
            Assert.Equal(row.UserId, stored.UserId);
            Assert.Equal(row.Endpoint, stored.Endpoint);
            Assert.Equal(row.Provider, stored.Provider);
            Assert.Equal(row.Model, stored.Model);
            Assert.Equal(row.Usage.GetRawText(), stored.Usage.GetRawText());
            Assert.Equal(row.Cost, stored.Cost);
            Assert.Equal(row.InputTokens, stored.InputTokens);
            Assert.Equal(row.OutputTokens, stored.OutputTokens);
        }
    }

    private static Task<int> CountAsync(UsageDbContext db, string table) => db.Database.SqlQueryRaw<int>(table switch
    {
        "UsageSubjects" => "SELECT COUNT(*) AS [Value] FROM [dbo].[UsageSubjects]",
        "UsageEndpoints" => "SELECT COUNT(*) AS [Value] FROM [dbo].[UsageEndpoints]",
        "UsageTargets" => "SELECT COUNT(*) AS [Value] FROM [dbo].[UsageTargets]",
        _ => throw new ArgumentOutOfRangeException(nameof(table))
    }).SingleAsync();
}

public sealed class SqlServerFactAttribute : FactAttribute
{
    internal const string Variable = "STREAIK_TELEMETRY_TEST_SQLSERVER";

    public SqlServerFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(Variable)))
            Skip = $"Set {Variable} to use a disposable SQL Server for integration tests.";
    }
}
