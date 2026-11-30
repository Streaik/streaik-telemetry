using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;

namespace Streaik.Telemetry.SqlServer;

public sealed class UsageDbContext(DbContextOptions<UsageDbContext> options) : DbContext(options)
{
    public DbSet<UsageRecord> UsageRecords => Set<UsageRecord>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        var usage = modelBuilder.Entity<UsageRecord>();
        usage.ToTable("UsageRecords", "dbo");
        usage.HasKey(row => row.Id);
        usage.Property(row => row.Id).ValueGeneratedNever();
        usage.Property(row => row.UserId).HasMaxLength(400);
        usage.Property(row => row.Endpoint).HasMaxLength(512);
        usage.Property(row => row.Provider).HasMaxLength(128);
        usage.Property(row => row.Cost).HasPrecision(28, 12);
        usage.Property(row => row.Usage).HasColumnType("nvarchar(max)").HasConversion(
            json => json.GetRawText(), text => ReadUsage(text),
            new ValueComparer<JsonElement>((a, b) => a.GetRawText() == b.GetRawText(),
                json => json.GetRawText().GetHashCode(), json => json.Clone()));
        usage.HasIndex(row => new { row.UserId, row.Timestamp });
    }

    private static JsonElement ReadUsage(string text)
    {
        using var document = JsonDocument.Parse(text);
        return document.RootElement.Clone();
    }
}
