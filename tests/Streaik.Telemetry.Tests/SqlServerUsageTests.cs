using System.Data;
using System.Data.SqlTypes;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Streaik.Telemetry.SqlServer;

namespace Streaik.Telemetry.Tests;

public sealed class SqlServerUsageTests
{
    [Fact]
    public void Event_cursor_comparison_and_sort_translate_to_sql_server()
    {
        using var db = new UsageDbContext(new DbContextOptionsBuilder<UsageDbContext>()
            .UseSqlServer("Server=localhost;Database=StreaikTelemetry;Integrated Security=true").Options);
        var sql = SqlUsageReader.EventPage(db.UsageRecords, (DateTimeOffset.UtcNow, Guid.NewGuid()), 1).ToQueryString();
        Assert.Contains("SELECT TOP(", sql);
        Assert.Contains(".[Timestamp] < ", sql);
        Assert.Contains(".[Id] < ", sql);
        Assert.Matches(@"ORDER BY \[\w+\]\.\[Timestamp\] DESC, \[\w+\]\.\[Id\] DESC", sql);
    }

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
    public async Task ClientNormalizationPreservesExactNamesOnUpgradeAndRollback()
    {
        await WithDatabase(async (db, writer) =>
        {
            var longName = new string('x', UsageRecord.MaxClientNameLength - 2) + "🎯";
            UsageRecord[] original =
            [
                Event(),
                Event(clientName: ""),
                Event(clientName: "Chat"),
                Event(clientName: "Chat"),
                Event(clientName: "chat"),
                Event(clientName: "Chat "),
                Event(clientName: longName)
            ];

            await db.Database.MigrateAsync("AddUsageTokenCounts");
            foreach (var row in original)
                await InsertLegacyAsync(db, row);
            await db.Database.MigrateAsync("AddUsageClientName");
            foreach (var row in original)
            {
                if (row.ClientName is { } name)
                    await db.Database.ExecuteSqlAsync($"UPDATE [dbo].[UsageRecords] SET [ClientName] = {name} WHERE [Id] = {row.Id}");
            }

            await db.Database.MigrateAsync();
            await AssertRows(db, original, normalized: true);
            Assert.Equal(5, await CountAsync(db, "UsageClients"));

            UsageRecord[] added = [Event(clientName: longName), Event(clientName: "Agents"), Event()];
            foreach (var row in added)
                await writer.WriteAsync(row, CancellationToken.None);
            Assert.Equal(6, await CountAsync(db, "UsageClients"));

            UsageRecord[] all = [.. original, .. added];
            await AssertRows(db, all, normalized: true);
            await db.Database.MigrateAsync("AddUsageClientName");
            await AssertRows(db, all, normalized: true);
        });
    }

    [SqlServerFact]
    public async Task FreshInstallReusesLookupsForParallelWritesAndRollsBackFailedEvents()
    {
        await WithDatabase(async (db, writer) =>
        {
            await db.Database.MigrateAsync();
            var rows = Enumerable.Range(0, 12).Select(_ => Event(clientName: "Chat")).ToArray();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            await Task.WhenAll(rows.Select(row => writer.WriteAsync(row, timeout.Token)));

            Assert.Equal(1, await CountAsync(db, "UsageSubjects"));
            Assert.Equal(1, await CountAsync(db, "UsageEndpoints"));
            Assert.Equal(1, await CountAsync(db, "UsageTargets"));
            Assert.Equal(1, await CountAsync(db, "UsageClients"));

            var duplicateId = Event(id: rows[0].Id, subject: "other subject", endpoint: "/other", model: "other model", clientName: "Other client");
            await Assert.ThrowsAsync<SqlException>(() => writer.WriteAsync(duplicateId, CancellationToken.None));
            Assert.Equal(1, await CountAsync(db, "UsageSubjects"));
            Assert.Equal(1, await CountAsync(db, "UsageEndpoints"));
            Assert.Equal(1, await CountAsync(db, "UsageTargets"));
            Assert.Equal(1, await CountAsync(db, "UsageClients"));
            await AssertRows(db, rows, normalized: true);
        });
    }

    [SqlServerFact]
    public async Task Reader_pages_all_four_sets_and_filters_events_exactly()
    {
        await WithDatabase(async (db, writer, reader) =>
        {
            await db.Database.MigrateAsync();
            var instant = new DateTimeOffset(2026, 12, 4, 10, 0, 0, TimeSpan.Zero);
            UsageRecord[] rows = [
                Event(subject: "subject", timestamp: instant),
                Event(subject: "subject", timestamp: instant.ToOffset(TimeSpan.FromHours(2)), clientName: "Chat (Windows)"),
                Event(subject: "Subject", endpoint: "/USAGE", model: "model ", timestamp: instant, clientName: "ReviewAgent"),
                Event(subject: "subject ", endpoint: "/USAGE", model: "model ", timestamp: instant.AddSeconds(1)),
                Event(subject: "subject", endpoint: "/older", model: "older", timestamp: instant.AddSeconds(-1), clientName: "Chat (web)"),
                Event(subject: "subject", timestamp: instant.AddSeconds(2)),
            ];
            var ct = CancellationToken.None;
            foreach (var row in rows) await writer.WriteAsync(row, ct);

            UsageUser[] expectedUsers = [new("subject", "Chat (Windows)"), new("Subject", "ReviewAgent"), new("subject ")];
            Assert.Equal(expectedUsers, await ReadPages(reader.ListUsersAsync));
            Assert.Equal(new[] { "/usage", "/USAGE", "/older" }, (await ReadPages(reader.ListEndpointsAsync)).Select(row => row.Endpoint));
            Assert.Equal(new[] { "model", "model ", "older" }, (await ReadPages(reader.ListTargetsAsync)).Select(row => row.Model));

            var events = await ReadPages((page, token) => reader.ListEventsAsync(page, new(), token));
            var ordered = rows.OrderByDescending(row => row.Timestamp).ThenByDescending(row => new SqlGuid(row.Id));
            Assert.Equal(ordered.Select(row => row.Id), events.Select(row => row.Id));
            Assert.Equal(ordered.Select(row => row.ClientName), events.Select(row => row.ClientName));
            Assert.All(events, row => Assert.Equal(3_000_000_000, row.Usage.GetProperty("input_tokens").GetInt64()));

            var filter = new UsageEventFilter("subject", instant.ToOffset(TimeSpan.FromHours(1)), instant.AddSeconds(1));
            var matches = await ReadPages((page, token) => reader.ListEventsAsync(page, filter, token));
            Assert.Equal(ordered.Where(row => row == rows[0] || row == rows[1]).Select(row => row.Id), matches.Select(row => row.Id));
            Assert.Empty((await reader.ListEventsAsync(new(), new("SUBJECT"), ct)).Items);

            var first = await reader.ListEventsAsync(new(1), filter, ct);
            await Assert.ThrowsAsync<UsageQueryException>(() => reader.ListEventsAsync(new(1, first.NextCursor), filter with { UserId = "Subject" }, ct));
            await Assert.ThrowsAsync<UsageQueryException>(() => reader.ListUsersAsync(new(1, first.NextCursor), ct));
            await Assert.ThrowsAsync<UsageQueryException>(() => reader.ListEventsAsync(new(), new(From: instant, To: instant), ct));
        });
    }

    private static async Task<T[]> ReadPages<T>(Func<UsagePageRequest, CancellationToken, Task<UsagePage<T>>> read)
    {
        var items = new List<T>();
        var cursors = new HashSet<string>();
        string? cursor = null;
        do
        {
            var page = await read(new(1, cursor), CancellationToken.None);
            items.Add(Assert.Single(page.Items));
            cursor = page.NextCursor;
            if (cursor is not null) Assert.True(cursors.Add(cursor));
        } while (cursor is not null);
        return items.ToArray();
    }

    private static Task WithDatabase(Func<UsageDbContext, IUsageWriter, Task> run) =>
        WithDatabase((db, writer, _) => run(db, writer));

    private static async Task WithDatabase(Func<UsageDbContext, IUsageWriter, IUsageReader, Task> run)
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
            await run(db, services.GetRequiredService<IUsageWriter>(), services.GetRequiredService<IUsageReader>());
        }
        finally
        {
            await db.Database.EnsureDeletedAsync();
        }
    }

    private static UsageRecord Event(Guid? id = null, string subject = "subject", string endpoint = "/usage",
        string provider = "provider", string model = "model", decimal? cost = 0.012345678901m,
        long? input = 3_000_000_000, long? output = 0, DateTimeOffset? timestamp = null, string? clientName = null) => new()
    {
        Id = id ?? Guid.NewGuid(),
        Timestamp = timestamp ?? new DateTimeOffset(2026, 12, 2, 5, 6, 7, TimeSpan.FromMinutes(90)).AddTicks(1234567),
        UserId = subject,
        ClientName = clientName,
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
        var query = normalized ? db.UsageRecords : db.UsageRecords.FromSqlRaw(
            "SELECT *, CAST(NULL AS nvarchar(2048)) AS [ClientName] FROM [dbo].[UsageRecords]");
        var actual = await query.ToDictionaryAsync(row => row.Id);
        Assert.Equal(expected.Length, actual.Count);
        foreach (var row in expected)
        {
            var stored = actual[row.Id];
            Assert.True(row.Timestamp.EqualsExact(stored.Timestamp));
            Assert.Equal(row.UserId, stored.UserId);
            Assert.Equal(row.ClientName, stored.ClientName);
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
        "UsageClients" => "SELECT COUNT(*) AS [Value] FROM [dbo].[UsageClients]",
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
