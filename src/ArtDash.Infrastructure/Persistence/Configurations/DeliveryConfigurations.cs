using System.Text.Json;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace ArtDash.Infrastructure.Persistence.Configurations;

internal sealed class VehicleConfiguration : IEntityTypeConfiguration<Vehicle>
{
    public void Configure(EntityTypeBuilder<Vehicle> builder)
    {
        builder.ToTable("Vehicles");
        builder.Property(v => v.Plate).HasMaxLength(10).IsRequired();
        builder.Property(v => v.Model).HasMaxLength(100);
        builder.Property(v => v.Notes).HasMaxLength(500);
        builder.Property(v => v.TrackerId).HasMaxLength(50);
        builder.Property(v => v.Name).HasMaxLength(100);
        builder.Property(v => v.Color).HasMaxLength(7);
        builder.Property(v => v.OutOfServiceReason).HasMaxLength(300);
        builder.Property(v => v.CreatedBy).HasMaxLength(150);
        builder.Property(v => v.UpdatedBy).HasMaxLength(150);
        builder.Property(v => v.DeletedBy).HasMaxLength(150);
        builder.Ignore(v => v.IsDeleted);
        builder.Ignore(v => v.IsInService);
        builder.Ignore(v => v.HasCoverage);

        // Coverage: JSON text columns ([[lat,lng],...] and ["name",...]); read whole, never queried inside.
        builder.Property(v => v.CoverageArea)
            .HasConversion(GeoPointListConverter.Instance, GeoPointListConverter.Comparer)
            .HasColumnType("nvarchar(max)");
        builder.PrimitiveCollection(v => v.CoverageDistricts);
        builder.PrimitiveCollection(v => v.CoverageZipRanges);

        // Not unique on purpose: swapping two drivers updates both rows in one save.
        builder.HasOne(v => v.Driver).WithMany().HasForeignKey(v => v.DriverId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(v => new { v.TenantId, v.Plate });
    }
}

/// <summary>Stores a polygon as compact JSON: [[-23.5,-46.6],...].</summary>
internal static class GeoPointListConverter
{
    public static readonly ValueConverter<List<GeoPoint>, string> Instance = new(
        points => Serialize(points),
        json => Deserialize(json));

    public static readonly ValueComparer<List<GeoPoint>> Comparer = new(
        (a, b) => (a ?? new List<GeoPoint>()).SequenceEqual(b ?? new List<GeoPoint>()),
        points => points.Aggregate(0, (hash, p) => HashCode.Combine(hash, p.GetHashCode())),
        points => points.ToList());

    private static string Serialize(List<GeoPoint> points) =>
        JsonSerializer.Serialize(points.Select(p => new[] { p.Latitude, p.Longitude }));

    private static List<GeoPoint> Deserialize(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return [];
        }

        var raw = JsonSerializer.Deserialize<double[][]>(json) ?? [];
        return raw.Where(p => p is { Length: 2 }).Select(p => new GeoPoint(p[0], p[1])).ToList();
    }
}

internal sealed class DriverConfiguration : IEntityTypeConfiguration<Driver>
{
    public void Configure(EntityTypeBuilder<Driver> builder)
    {
        builder.ToTable("Drivers");
        builder.Property(d => d.Name).HasMaxLength(150).IsRequired();
        builder.Property(d => d.Phone).HasMaxLength(20);
        builder.Property(d => d.LicenseNumber).HasMaxLength(20);
        builder.Property(d => d.LicenseCategory).HasMaxLength(5);
        builder.Property(d => d.CreatedBy).HasMaxLength(150);
        builder.Property(d => d.UpdatedBy).HasMaxLength(150);
        builder.Property(d => d.DeletedBy).HasMaxLength(150);
        builder.Ignore(d => d.IsDeleted);
        builder.HasOne<ApplicationUser>().WithMany().HasForeignKey(d => d.UserId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(d => new { d.TenantId, d.UserId });
    }
}

internal sealed class DeliveryConfiguration : IEntityTypeConfiguration<Delivery>
{
    public void Configure(EntityTypeBuilder<Delivery> builder)
    {
        builder.ToTable("Deliveries");
        builder.Property(d => d.Number).HasMaxLength(20).IsRequired();
        builder.Property(d => d.Notes).HasMaxLength(500);
        builder.Property(d => d.CancellationReason).HasMaxLength(500);
        builder.Property(d => d.VehicleChangeReason).HasMaxLength(300);
        builder.Property(d => d.CreatedBy).HasMaxLength(150);
        builder.Property(d => d.UpdatedBy).HasMaxLength(150);
        builder.Ignore(d => d.HasPendingStops);
        builder.Ignore(d => d.IsOpen);

        builder.HasOne(d => d.Driver).WithMany().HasForeignKey(d => d.DriverId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(d => d.Vehicle).WithMany().HasForeignKey(d => d.VehicleId).OnDelete(DeleteBehavior.Restrict);

        builder.HasMany(d => d.Stops).WithOne().HasForeignKey(s => s.DeliveryId).OnDelete(DeleteBehavior.Cascade);
        builder.Navigation(d => d.Stops).UsePropertyAccessMode(PropertyAccessMode.Field);

        builder.HasIndex(d => new { d.TenantId, d.Number }).IsUnique();
        builder.HasIndex(d => new { d.TenantId, d.Status });
        builder.HasIndex(d => d.DriverId);
        builder.HasIndex(d => d.VehicleId);
    }
}

internal sealed class DeliveryStopConfiguration : IEntityTypeConfiguration<DeliveryStop>
{
    public void Configure(EntityTypeBuilder<DeliveryStop> builder)
    {
        builder.ToTable("DeliveryStops");
        builder.Property(s => s.RecipientName).HasMaxLength(150);
        builder.Property(s => s.Notes).HasMaxLength(500);
        builder.Property(s => s.FailureReason).HasMaxLength(500);
        builder.HasOne<Order>().WithMany().HasForeignKey(s => s.OrderId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(s => new { s.DeliveryId, s.Sequence });
        builder.HasIndex(s => s.OrderId);
    }
}

internal sealed class VehiclePositionConfiguration : IEntityTypeConfiguration<VehiclePosition>
{
    public void Configure(EntityTypeBuilder<VehiclePosition> builder)
    {
        builder.ToTable("VehiclePositions");
        builder.HasOne<Delivery>().WithMany().HasForeignKey(p => p.DeliveryId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(p => new { p.DeliveryId, p.RecordedAt });
    }
}
