using System.Buffers.Text;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace Streaik.Telemetry.SqlServer;

internal sealed class SqlUsageReader(IDbContextFactory<UsageDbContext> factory) : IUsageReader
{
    public Task<UsagePage<UsageUser>> ListUsersAsync(UsagePageRequest page, CancellationToken cancellationToken) =>
        ListDimensionAsync("users", page, (db, after) => db.Set<UsageSubject>().AsNoTracking()
            .Where(row => row.Id > after).OrderBy(row => row.Id).Select(row => new Dimension<UsageUser>(row.Id,
                new(row.Subject, (
                    from evt in db.Set<UsageEventRow>()
                    join client in db.Set<UsageClient>() on evt.ClientId equals (int?)client.Id
                    where evt.SubjectId == row.Id
                    orderby evt.Timestamp descending, evt.Id descending
                    select client.ClientName).FirstOrDefault()))), cancellationToken);

    public Task<UsagePage<UsageEndpointInfo>> ListEndpointsAsync(UsagePageRequest page, CancellationToken cancellationToken) =>
        ListDimensionAsync("endpoints", page, (db, after) => db.Set<UsageEndpoint>().AsNoTracking()
            .Where(row => row.Id > after).OrderBy(row => row.Id).Select(row => new Dimension<UsageEndpointInfo>(row.Id, new(row.Endpoint))), cancellationToken);

    public Task<UsagePage<UsageTargetInfo>> ListTargetsAsync(UsagePageRequest page, CancellationToken cancellationToken) =>
        ListDimensionAsync("targets", page, (db, after) => db.Set<UsageTarget>().AsNoTracking()
            .Where(row => row.Id > after).OrderBy(row => row.Id).Select(row => new Dimension<UsageTargetInfo>(row.Id, new(row.Provider, row.Model))), cancellationToken);

    private async Task<UsagePage<T>> ListDimensionAsync<T>(string kind, UsagePageRequest page,
        Func<UsageDbContext, int, IQueryable<Dimension<T>>> query, CancellationToken ct)
    {
        var size = page.GetSize();
        var after = 0;
        if (page.Cursor is { } cursor && (!int.TryParse(Decode(cursor, kind), NumberStyles.None, CultureInfo.InvariantCulture, out after) || after <= 0))
            throw InvalidCursor();

        await using var db = await factory.CreateDbContextAsync(ct);
        var rows = await query(db, after).Take(size + 1).ToListAsync(ct);
        return new(rows.Take(size).Select(row => row.Item).ToArray(),
            rows.Count > size ? Encode(kind, rows[size - 1].Id.ToString(CultureInfo.InvariantCulture)) : null);
    }

    public async Task<UsagePage<UsageEvent>> ListEventsAsync(UsagePageRequest page, UsageEventFilter filter, CancellationToken cancellationToken)
    {
        var size = page.GetSize();
        if (filter.UserId is { Length: > 400 }) throw new UsageQueryException("The user ID exceeds 400 characters.");
        if (filter.From is { } start && filter.To is { } end && start >= end)
            throw new UsageQueryException("The start time must be earlier than the end time.");

        var from = filter.From?.ToUniversalTime();
        var to = filter.To?.ToUniversalTime();
        var kind = "events:" + Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new UsageEventFilter(filter.UserId, from, to))));
        (DateTimeOffset Timestamp, Guid Id)? after = null;
        if (page.Cursor is { } cursor)
        {
            var value = Decode(cursor, kind).Split(':');
            if (value.Length != 2 || !long.TryParse(value[0], NumberStyles.None, CultureInfo.InvariantCulture, out var ticks)
                || ticks > DateTimeOffset.MaxValue.Ticks || !Guid.TryParseExact(value[1], "N", out var id))
                throw InvalidCursor();
            after = (new DateTimeOffset(ticks, TimeSpan.Zero), id);
        }

        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        var records = db.UsageRecords.AsNoTracking();
        if (filter.UserId is { } userId)
        {
            // The dimension digest matches the writer's exact UTF-16 label semantics, independent of SQL collation.
            var digest = SHA256.HashData(Encoding.Unicode.GetBytes(userId));
            var subject = await db.Set<UsageSubject>().AsNoTracking().SingleOrDefaultAsync(row => row.Digest == digest, cancellationToken);
            if (subject?.Subject != userId) return new([], null);
            var ids = db.Set<UsageEventRow>().Where(row => row.SubjectId == subject!.Id).Select(row => row.Id);
            records = records.Where(row => ids.Contains(row.Id));
        }
        if (from is { } lower) records = records.Where(row => row.Timestamp >= lower);
        if (to is { } upper) records = records.Where(row => row.Timestamp < upper);
        var rows = await EventPage(records, after, size).ToListAsync(cancellationToken);
        return new(rows.Take(size).Select(row => new UsageEvent(row.Id, row.Timestamp, row.UserId, row.Endpoint, row.Provider, row.Model,
                row.InputTokens, row.OutputTokens, row.Cost, row.Usage, row.ClientName)).ToArray(),
            rows.Count > size ? Encode(kind, FormattableString.Invariant($"{rows[size - 1].Timestamp.UtcTicks}:{rows[size - 1].Id:N}")) : null);
    }

    internal static IQueryable<UsageRecord> EventPage(IQueryable<UsageRecord> records, (DateTimeOffset Timestamp, Guid Id)? after, int size)
    {
        if (after is { } key)
        {
            var (timestamp, id) = key;
            records = records.Where(row => row.Timestamp < timestamp || (row.Timestamp == timestamp && row.Id.CompareTo(id) < 0));
        }
        return records.OrderByDescending(row => row.Timestamp).ThenByDescending(row => row.Id).Take(size + 1);
    }

    private static string Encode(string kind, string value) => Base64Url.EncodeToString(Encoding.ASCII.GetBytes($"1:{kind}:{value}"));

    private static string Decode(string cursor, string kind)
    {
        if (cursor.Length is 0 or > 256) throw InvalidCursor();
        string value;
        try { value = Encoding.ASCII.GetString(Base64Url.DecodeFromChars(cursor)); }
        catch (FormatException) { throw InvalidCursor(); }
        var prefix = $"1:{kind}:";
        return value.StartsWith(prefix, StringComparison.Ordinal) ? value[prefix.Length..] : throw InvalidCursor();
    }

    private static UsageQueryException InvalidCursor() => new("Invalid cursor. Reuse the next cursor from this tool with the same filters.");

    private sealed record Dimension<T>(int Id, T Item);
}
