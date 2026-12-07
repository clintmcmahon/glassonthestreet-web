using GlassOnTheStreet.Web.Models;
using Microsoft.EntityFrameworkCore;

namespace GlassOnTheStreet.Web.Data;

public class GlassOnTheStreetContext(DbContextOptions<GlassOnTheStreetContext> options) : DbContext(options)
{
    public DbSet<Report> Reports => Set<Report>();

    public DbSet<ReportFlag> ReportFlags => Set<ReportFlag>();

    public DbSet<OneTimeTask> OneTimeTasks => Set<OneTimeTask>();

    public DbSet<AdminUser> AdminUsers => Set<AdminUser>();

    public DbSet<SyncStatus> SyncStatuses => Set<SyncStatus>();

    public DbSet<MpdIncident> MpdIncidents => Set<MpdIncident>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Report>(entity =>
        {
            entity.Property(r => r.DisplayLat).HasColumnType("decimal(9,6)");
            entity.Property(r => r.DisplayLng).HasColumnType("decimal(9,6)");
            entity.HasIndex(r => r.ReportedDate);
            entity.HasIndex(r => r.Status);
            entity.HasIndex(r => r.ExternalCaseNumber).IsUnique().HasFilter("`ExternalCaseNumber` IS NOT NULL");
        });

        modelBuilder.Entity<ReportFlag>(entity =>
        {
            entity.HasOne(f => f.Report)
                .WithMany(r => r.Flags)
                .HasForeignKey(f => f.ReportId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<MpdIncident>(entity =>
        {
            entity.Property(i => i.Lat).HasColumnType("decimal(9,6)");
            entity.Property(i => i.Lng).HasColumnType("decimal(9,6)");
            entity.HasIndex(i => i.ExternalKey).IsUnique();
            entity.HasIndex(i => i.OccurredDate);
            entity.HasIndex(i => new { i.City, i.OccurredDate });
        });

        modelBuilder.Entity<AdminUser>(entity =>
        {
            entity.HasIndex(u => u.Username).IsUnique();
        });

        modelBuilder.Entity<OneTimeTask>(entity =>
        {
            entity.HasIndex(t => t.Key).IsUnique();
        });
    }
}
