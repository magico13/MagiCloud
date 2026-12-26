using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace MagiCloud.Db;

public class ApplicationDbContext : IdentityDbContext
{
    public ApplicationDbContext(DbContextOptions<ApplicationDbContext> options) : base(options)
    {
    }

    public DbSet<EncryptionKeyRecord> EncryptionKeys => Set<EncryptionKeyRecord>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);
        builder.Entity<EncryptionKeyRecord>(entity =>
        {
            entity.ToTable("EncryptionKeys");
            entity.HasKey(e => e.Version);
            entity.Property(e => e.Key).HasMaxLength(64).IsUnicode(false);
        });
    }
}

/// <summary>
/// Provides a design-time <see cref="ApplicationDbContext"/> so that tools such as
/// <c>dotnet-ef</c> can create the context without a running application or a real
/// connection string.
/// </summary>
public class ApplicationDbContextFactory : IDesignTimeDbContextFactory<ApplicationDbContext>
{
    public ApplicationDbContext CreateDbContext(string[] args)
    {
        var optionsBuilder = new DbContextOptionsBuilder<ApplicationDbContext>();
        optionsBuilder.UseSqlite("DataSource=magicloud-design.db");
        return new ApplicationDbContext(optionsBuilder.Options);
    }
}