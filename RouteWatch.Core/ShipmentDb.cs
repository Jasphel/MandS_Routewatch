using Microsoft.EntityFrameworkCore;

namespace RouteWatch.Core;

public sealed class ShipmentDb(DbContextOptions<ShipmentDb> options) : DbContext(options)
{
    public DbSet<Shipment> Shipments => Set<Shipment>();
    protected override void OnModelCreating(ModelBuilder builder)
    {
        // A shipment is identified within its branch by its tracking number.
        builder.Entity<Shipment>().HasIndex(s => new { s.BranchCode, s.TrackingNumber })
            .IsUnique().HasDatabaseName("UX_Shipments_Branch_Tracking");
        builder.Entity<Shipment>().Property(s => s.BranchCode).IsRequired();
        builder.Entity<Shipment>().Property(s => s.TrackingNumber).IsRequired();
    }
}
