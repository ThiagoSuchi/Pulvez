using Pulvez.Api.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace Pulvez.Api.Data;

public sealed class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    public DbSet<Operation> Operations => Set<Operation>();
    public DbSet<Zone> Zones => Set<Zone>();
    public DbSet<Lot> Lots => Set<Lot>();
    public DbSet<Image> Images => Set<Image>();
    public DbSet<LotImageSelection> LotImageSelections => Set<LotImageSelection>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Operation>(entity =>
        {
            entity.ToTable("Operations");
            entity.HasKey(operation => operation.Id);
            entity.Property(operation => operation.Name).HasMaxLength(200).IsRequired();
            entity.Property(operation => operation.Description).HasMaxLength(2000);
            entity.Property(operation => operation.CreatedAt).IsRequired();
            entity.Property(operation => operation.UpdatedAt).IsRequired();
        });

        modelBuilder.Entity<Zone>(entity =>
        {
            entity.ToTable("Zones");
            entity.HasKey(zone => zone.Id);
            entity.HasAlternateKey(zone => new { zone.Id, zone.OperationId });
            entity.Property(zone => zone.Name).HasMaxLength(200).IsRequired();
            entity.Property(zone => zone.CreatedAt).IsRequired();

            entity.HasOne(zone => zone.Operation)
                .WithMany(operation => operation.Zones)
                .HasForeignKey(zone => zone.OperationId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<Lot>(entity =>
        {
            entity.ToTable("Lots");
            entity.HasKey(lot => lot.Id);
            entity.HasAlternateKey(lot => new { lot.Id, lot.OperationId });
            entity.Property(lot => lot.Name).HasMaxLength(200).IsRequired();
            entity.Property(lot => lot.Description).HasMaxLength(2000);
            entity.Property(lot => lot.CreatedAt).IsRequired();
            entity.Property(lot => lot.BoundaryGeoJson);
            entity.Property(lot => lot.IsDeleted).HasDefaultValue(false).IsRequired();
            entity.Property(lot => lot.DeletedAt);
            entity.HasIndex(lot => new { lot.OperationId, lot.IsDeleted });

            entity.HasOne(lot => lot.Operation)
                .WithMany(operation => operation.Lots)
                .HasForeignKey(lot => lot.OperationId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne(lot => lot.Zone)
                .WithMany(zone => zone.Lots)
                .HasForeignKey(lot => new { lot.ZoneId, lot.OperationId })
                .HasPrincipalKey(zone => new { zone.Id, zone.OperationId })
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<Image>(entity =>
        {
            entity.ToTable("Images", table =>
            {
                table.HasCheckConstraint("CK_Images_FileSize_NonNegative", "\"FileSize\" >= 0");
                table.HasCheckConstraint(
                    "CK_Images_Latitude_Range",
                    "\"Latitude\" IS NULL OR (\"Latitude\" >= -90 AND \"Latitude\" <= 90)");
                table.HasCheckConstraint(
                    "CK_Images_Longitude_Range",
                    "\"Longitude\" IS NULL OR (\"Longitude\" >= -180 AND \"Longitude\" <= 180)");
            });
            entity.HasKey(image => image.Id);
            entity.HasAlternateKey(image => new { image.Id, image.OperationId });
            entity.Property(image => image.LegacyLotId).HasColumnName("LotId");
            entity.Property(image => image.FileName).HasMaxLength(255).IsRequired();
            entity.Property(image => image.FilePath).HasMaxLength(2048).IsRequired();
            entity.Property(image => image.FileSize).IsRequired();
            entity.Property(image => image.CapturedAt);
            entity.Property(image => image.Latitude).HasColumnType("REAL");
            entity.Property(image => image.Longitude).HasColumnType("REAL");
            entity.Property(image => image.ImportedAt).IsRequired();
            entity.Property(image => image.MetadataStatus)
                .HasConversion<string>()
                .HasMaxLength(32)
                .IsRequired();

            entity.HasOne(image => image.Operation)
                .WithMany(operation => operation.Images)
                .HasForeignKey(image => image.OperationId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne(image => image.Zone)
                .WithMany(zone => zone.Images)
                .HasForeignKey(image => new { image.ZoneId, image.OperationId })
                .HasPrincipalKey(zone => new { zone.Id, zone.OperationId })
                .OnDelete(DeleteBehavior.Restrict);

            entity.HasOne(image => image.LegacyLot)
                .WithMany(lot => lot.LegacyImages)
                .HasForeignKey(image => new { image.LegacyLotId, image.OperationId })
                .HasPrincipalKey(lot => new { lot.Id, lot.OperationId })
                .OnDelete(DeleteBehavior.Restrict);

            entity.HasIndex(image => new { image.OperationId, image.ImportedAt });
            entity.HasIndex(image => new { image.OperationId, image.CapturedAt });
        });

        modelBuilder.Entity<LotImageSelection>(entity =>
        {
            entity.ToTable("LotImageSelections");
            entity.HasKey(selection => new { selection.LotId, selection.ImageId });
            entity.Property(selection => selection.State)
                .HasConversion<string>()
                .HasMaxLength(32)
                .IsRequired();
            entity.Property(selection => selection.UpdatedAt).IsRequired();

            entity.HasOne(selection => selection.Lot)
                .WithMany(lot => lot.ImageSelections)
                .HasForeignKey(selection => new { selection.LotId, selection.OperationId })
                .HasPrincipalKey(lot => new { lot.Id, lot.OperationId })
                .OnDelete(DeleteBehavior.Restrict);

            entity.HasOne(selection => selection.Image)
                .WithMany(image => image.LotSelections)
                .HasForeignKey(selection => new { selection.ImageId, selection.OperationId })
                .HasPrincipalKey(image => new { image.Id, image.OperationId })
                .OnDelete(DeleteBehavior.Restrict);

            entity.HasOne(selection => selection.Zone)
                .WithMany()
                .HasForeignKey(selection => new { selection.ZoneId, selection.OperationId })
                .HasPrincipalKey(zone => new { zone.Id, zone.OperationId })
                .OnDelete(DeleteBehavior.Restrict);

            entity.HasIndex(selection => new
            {
                selection.LotId,
                selection.State,
                selection.ImageId,
            });
            entity.HasIndex(selection => new
            {
                selection.ImageId,
                selection.State,
                selection.LotId,
            });
        });
    }

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        UpdateOperationTimestamps();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(
        bool acceptAllChangesOnSuccess,
        CancellationToken cancellationToken = default)
    {
        UpdateOperationTimestamps();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    private void UpdateOperationTimestamps()
    {
        var now = DateTime.UtcNow;
        foreach (var entry in ChangeTracker.Entries<Operation>())
        {
            if (entry.State == EntityState.Modified)
            {
                entry.Entity.UpdatedAt = now;
            }
        }
    }
}
