using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata.Conventions;

namespace Streaik.Telemetry.SqlServer;

public sealed class UsageDbContext(DbContextOptions<UsageDbContext> options) : DbContext(options)
{
    /// <summary>Read-only event projection. Write through <see cref="IUsageWriter"/>.</summary>
    public DbSet<UsageRecord> UsageRecords => Set<UsageRecord>();

    // Only index demonstrated fact-table access patterns, not every foreign key.
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
        => configurationBuilder.Conventions.Remove(typeof(ForeignKeyIndexConvention));

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        var client = modelBuilder.Entity<UsageClient>();
        client.ToTable("UsageClients", "dbo");
        client.Property(row => row.ClientName).HasMaxLength(UsageRecord.MaxClientNameLength);
        client.Property(row => row.Digest).HasColumnType("binary(32)");
        client.HasIndex(row => row.Digest).IsUnique();

        var subject = modelBuilder.Entity<UsageSubject>();
        subject.ToTable("UsageSubjects", "dbo");
        subject.Property(row => row.Subject).HasMaxLength(400);
        subject.Property(row => row.Digest).HasColumnType("binary(32)");
        subject.HasIndex(row => row.Digest).IsUnique();

        var endpoint = modelBuilder.Entity<UsageEndpoint>();
        endpoint.ToTable("UsageEndpoints", "dbo");
        endpoint.Property(row => row.Endpoint).HasMaxLength(512);
        endpoint.Property(row => row.Digest).HasColumnType("binary(32)");
        endpoint.HasIndex(row => row.Digest).IsUnique();

        var target = modelBuilder.Entity<UsageTarget>();
        target.ToTable("UsageTargets", "dbo");
        target.Property(row => row.Provider).HasMaxLength(128);
        target.Property(row => row.Digest).HasColumnType("binary(32)");
        target.HasIndex(row => row.Digest).IsUnique();

        var fact = modelBuilder.Entity<UsageEventRow>();
        fact.ToTable("UsageRecords", "dbo");
        fact.Property(row => row.Id).ValueGeneratedNever();
        fact.Property(row => row.Cost).HasPrecision(28, 12);
        fact.Property(row => row.Usage).HasColumnType("nvarchar(max)");
        fact.HasOne<UsageSubject>().WithMany().HasForeignKey(row => row.SubjectId).OnDelete(DeleteBehavior.NoAction);
        fact.HasOne<UsageEndpoint>().WithMany().HasForeignKey(row => row.EndpointId).OnDelete(DeleteBehavior.NoAction);
        fact.HasOne<UsageTarget>().WithMany().HasForeignKey(row => row.TargetId).OnDelete(DeleteBehavior.NoAction);
        fact.HasOne<UsageClient>().WithMany().HasForeignKey(row => row.ClientId).OnDelete(DeleteBehavior.NoAction);
        fact.HasIndex(row => new { row.SubjectId, row.Timestamp });

        var usage = modelBuilder.Entity<UsageRecord>();
        usage.HasNoKey().ToView("UsageRecordsExpanded", "dbo");
        usage.Property(row => row.UserId).HasMaxLength(400);
        usage.Property(row => row.ClientName).HasMaxLength(UsageRecord.MaxClientNameLength);
        usage.Property(row => row.Endpoint).HasMaxLength(512);
        usage.Property(row => row.Provider).HasMaxLength(128);
        usage.Property(row => row.Cost).HasPrecision(28, 12);
        usage.Property(row => row.Usage).HasColumnType("nvarchar(max)").HasConversion(
            json => json.GetRawText(), text => ReadUsage(text),
            new ValueComparer<JsonElement>((a, b) => a.GetRawText() == b.GetRawText(),
                json => json.GetRawText().GetHashCode(), json => json.Clone()));
    }

    private static JsonElement ReadUsage(string text)
    {
        using var document = JsonDocument.Parse(text);
        return document.RootElement.Clone();
    }
}
