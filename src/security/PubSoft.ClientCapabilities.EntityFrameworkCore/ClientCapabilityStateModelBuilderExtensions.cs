using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace PubSoft.ClientCapabilities.EntityFrameworkCore;

/// <summary>EF mapping for the client capability matrix table.</summary>
public static class ClientCapabilityStateModelBuilderExtensions
{
    private static readonly ValueConverter<DateTimeOffset, long> UtcTicksConverter =
        new(value => value.UtcTicks, ticks => new DateTimeOffset(ticks, TimeSpan.Zero));

    /// <summary>
    /// Maps the client capability grant table. Call from the host DbContext's OnModelCreating; the
    /// host owns the schema and migrations. Timestamps persist as UTC ticks so they translate on
    /// every provider.
    /// </summary>
    public static ModelBuilder ConfigurePubSoftClientCapabilityState(this ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);

        var builder = modelBuilder.Entity<ClientCapabilityGrantRecord>();
        builder.ToTable("PubSoftClientCapabilityGrants");
        builder.HasKey(record => record.Id);
        builder.Property(record => record.Id).ValueGeneratedNever();
        builder.Property(record => record.ClientCode).HasMaxLength(128).IsRequired();
        builder.Property(record => record.ActionsJson).IsRequired();
        builder.Property(record => record.Remark).HasMaxLength(512);
        builder.Property(record => record.CreatedAt).HasConversion(UtcTicksConverter);
        builder.Property(record => record.UpdatedAt).HasConversion(UtcTicksConverter);
        builder.HasIndex(record => record.ClientCode).IsUnique();
        return modelBuilder;
    }
}
