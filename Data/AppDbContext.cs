using MassTransit;
using Microsoft.EntityFrameworkCore;
using MinimalWebApiOutbox.Models;

namespace MinimalWebApiOutbox.Data;

public class AppDbContext : DbContext
{
    public AppDbContext(DbContextOptions<AppDbContext> options) : base(options)
    {
    }

    public DbSet<ImageJob> Images { get; set; } = default!;

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        // Configures structural properties for your custom model
        modelBuilder.Entity<ImageJob>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Status).HasMaxLength(50).IsRequired();
            entity.Property(e => e.OriginalS3Key).HasMaxLength(500);
            entity.Property(e => e.ResizedS3Key).HasMaxLength(500);
        });

        modelBuilder.AddTransactionalOutboxEntities();
    }
}
