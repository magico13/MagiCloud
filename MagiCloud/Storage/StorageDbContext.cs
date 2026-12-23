using MagiCommon.Models;
using Microsoft.EntityFrameworkCore;
using System;

namespace MagiCloud.Storage;

public class StorageDbContext(DbContextOptions<StorageDbContext> options) : DbContext(options)
{
    public DbSet<ElasticFileInfo> Files => Set<ElasticFileInfo>();
    public DbSet<ElasticFolder> Folders => Set<ElasticFolder>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<ElasticFileInfo>(entity =>
        {
            entity.ToTable("Files");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).HasMaxLength(64).IsUnicode(false);
            entity.Property(e => e.ParentId).HasMaxLength(64).IsUnicode(false);
            entity.Property(e => e.Name).HasMaxLength(512).IsUnicode(false);
            entity.Property(e => e.UserId).HasMaxLength(64).IsUnicode(false);
            entity.Property(e => e.MimeType).HasMaxLength(255).IsUnicode(false);
            entity.Property(e => e.Extension).HasMaxLength(64).IsUnicode(false);
            entity.Property(e => e.Hash).HasMaxLength(128).IsUnicode(false);
            // SQLite cannot order by DateTimeOffset; store as UTC DateTime.
            entity.Property(e => e.LastUpdated).HasConversion(
                v => v.UtcDateTime,
                v => new DateTimeOffset(v, TimeSpan.Zero));
            entity.Property(e => e.LastModified).HasConversion(
                v => v.UtcDateTime,
                v => new DateTimeOffset(v, TimeSpan.Zero));
            entity.HasIndex(e => new { e.UserId, e.IsDeleted });
            entity.HasIndex(e => new { e.ParentId, e.IsDeleted });
        });

        modelBuilder.Entity<ElasticFolder>(entity =>
        {
            entity.ToTable("Folders");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).HasMaxLength(64).IsUnicode(false);
            entity.Property(e => e.ParentId).HasMaxLength(64).IsUnicode(false);
            entity.Property(e => e.Name).HasMaxLength(512).IsUnicode(false);
            entity.Property(e => e.UserId).HasMaxLength(64).IsUnicode(false);
            entity.Property(e => e.LastUpdated).HasConversion(
                v => v.UtcDateTime,
                v => new DateTimeOffset(v, TimeSpan.Zero));
            entity.HasIndex(e => new { e.UserId, e.IsDeleted });
            entity.HasIndex(e => new { e.ParentId, e.IsDeleted });
        });
    }
}