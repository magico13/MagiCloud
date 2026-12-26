using MagiCommon.Models;
using Microsoft.EntityFrameworkCore;
using System;

namespace MagiCloud.Storage;

public class StorageDbContext(DbContextOptions<StorageDbContext> options) : DbContext(options)
{
    public DbSet<ElasticFileInfo> Files => Set<ElasticFileInfo>();
    public DbSet<ElasticFolder> Folders => Set<ElasticFolder>();
    public DbSet<AppSetting> AppSettings => Set<AppSetting>();
    public DbSet<ShareGrant> Shares => Set<ShareGrant>();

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

        modelBuilder.Entity<AppSetting>(entity =>
        {
            entity.ToTable("AppSettings");
            entity.HasKey(e => e.Key);
            entity.Property(e => e.Key).HasMaxLength(128).IsUnicode(false);
            entity.Property(e => e.Value).HasMaxLength(1024).IsUnicode(false);
        });

        modelBuilder.Entity<ShareGrant>(entity =>
        {
            entity.ToTable("Shares");
            entity.HasKey(e => new { e.ItemId, e.GranteeUserId });
            entity.Property(e => e.ItemId).HasMaxLength(64).IsUnicode(false);
            entity.Property(e => e.ItemType).HasMaxLength(16).IsUnicode(false);
            entity.Property(e => e.OwnerUserId).HasMaxLength(64).IsUnicode(false);
            entity.Property(e => e.GranteeUserId).HasMaxLength(64).IsUnicode(false);
            entity.Property(e => e.SharedByEmail).HasMaxLength(256).IsUnicode(false);
            entity.HasIndex(e => e.GranteeUserId);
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