using System.Data;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace Streaik.Telemetry.SqlServer;

internal sealed class SqlUsageWriter(IDbContextFactory<UsageDbContext> factory) : IUsageWriter
{
    private static readonly string InsertEvent =
        Resolve("UsageSubjects", "SubjectId", ("Subject", "@subject")) + "\n" +
        Resolve("UsageEndpoints", "EndpointId", ("Endpoint", "@endpoint")) + "\n" +
        Resolve("UsageTargets", "TargetId", ("Provider", "@provider"), ("Model", "@model")) + "\n" +
        Resolve("UsageClients", "ClientId", ("ClientName", "@clientName")) + "\n" +
        """
        INSERT INTO [dbo].[UsageRecords]
            ([Id], [Timestamp], [SubjectId], [EndpointId], [TargetId], [Usage], [Cost], [InputTokens], [OutputTokens], [ClientId])
        VALUES (@id, @timestamp, @SubjectId, @EndpointId, @TargetId, @usage, @cost, @inputTokens, @outputTokens, @ClientId);
        """;

    public async Task WriteAsync(UsageRecord record, CancellationToken cancellationToken)
    {
        // Parameter sizes are explicit to give lookups stable plans. Reject rather than truncate.
        if (record.UserId.Length > 400 || record.Endpoint.Length > 512 || record.Provider.Length > 128
            || record.ClientName is { Length: > UsageRecord.MaxClientNameLength })
            throw new ArgumentException("A usage label exceeds its SQL Server column length.", nameof(record));

        for (var attempt = 0; ; attempt++)
        {
            try
            {
                await using var db = await factory.CreateDbContextAsync(cancellationToken);
                await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);
                await db.Database.ExecuteSqlRawAsync(InsertEvent, new object[]
                {
                    new SqlParameter("@subject", SqlDbType.NVarChar, 400) { Value = record.UserId },
                    new SqlParameter("@clientName", SqlDbType.NVarChar, UsageRecord.MaxClientNameLength) { Value = (object?)record.ClientName ?? DBNull.Value },
                    new SqlParameter("@endpoint", SqlDbType.NVarChar, 512) { Value = record.Endpoint },
                    new SqlParameter("@provider", SqlDbType.NVarChar, 128) { Value = record.Provider },
                    new SqlParameter("@model", SqlDbType.NVarChar, -1) { Value = record.Model },
                    new SqlParameter("@id", SqlDbType.UniqueIdentifier) { Value = record.Id },
                    new SqlParameter("@timestamp", SqlDbType.DateTimeOffset) { Scale = 7, Value = record.Timestamp },
                    new SqlParameter("@usage", SqlDbType.NVarChar, -1) { Value = record.Usage.GetRawText() },
                    new SqlParameter("@cost", SqlDbType.Decimal) { Precision = 28, Scale = 12, Value = (object?)record.Cost ?? DBNull.Value },
                    new SqlParameter("@inputTokens", SqlDbType.BigInt) { Value = (object?)record.InputTokens ?? DBNull.Value },
                    new SqlParameter("@outputTokens", SqlDbType.BigInt) { Value = (object?)record.OutputTokens ?? DBNull.Value }
                }, cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                return;
            }
            catch (SqlException error) when (error.Number == 1205 && attempt == 0 && !cancellationToken.IsCancellationRequested)
            {
                // SQL Server rolled back the deadlock victim. Retry once within the caller's budget.
            }
        }
    }

    // All table/column names and parameter expressions passed to this helper are internal constants.
    private static string Resolve(string table, string id, params (string Column, string Parameter)[] labels)
    {
        var columns = string.Join(", ", labels.Select(label => $"[{label.Column}]"));
        var parameters = string.Join(", ", labels.Select(label => label.Parameter));
        var exact = string.Join(" AND ", labels.Select(label =>
            $"DATALENGTH([{label.Column}]) = DATALENGTH({label.Parameter}) AND " +
            $"CONVERT(varbinary(max), [{label.Column}]) = CONVERT(varbinary(max), {label.Parameter})"));
        var hashes = string.Join(" + ", labels.Select(label => $"HASHBYTES('SHA2_256', {label.Parameter})"));
        // The pair is hashed as two fixed-width digests, so there is no delimiter ambiguity.
        var digest = labels.Length == 1 ? hashes : $"HASHBYTES('SHA2_256', {hashes})";
        return $"""
            DECLARE @{id} int, @{id}Digest binary(32) = {digest};
            SELECT @{id} = [Id] FROM [dbo].[{table}] WHERE [Digest] = @{id}Digest AND {exact};
            IF @{id} IS NULL AND @{id}Digest IS NOT NULL
            BEGIN
                -- Only the miss path takes a range/update lock. Recheck before inserting.
                SELECT @{id} = [Id] FROM [dbo].[{table}] WITH (UPDLOCK, HOLDLOCK)
                WHERE [Digest] = @{id}Digest AND {exact};
                IF @{id} IS NULL
                BEGIN
                    -- A digest collision cannot silently match the wrong label: the unique index rejects it.
                    INSERT INTO [dbo].[{table}] ([Digest], {columns}) VALUES (@{id}Digest, {parameters});
                    SET @{id} = CONVERT(int, SCOPE_IDENTITY());
                END;
            END;
            """;
    }
}
