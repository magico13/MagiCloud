using Microsoft.EntityFrameworkCore;
using System.Threading.Tasks;

namespace MagiCloud.Storage;

/// <summary>
/// Ensures the SQLite schema exists and creates the FTS5 full-text index
/// over file names and extracted text. EF Core does not model FTS5 tables,
/// so the index and its sync triggers are created with raw SQL and kept
/// idempotent: running this on every startup is a no-op once the tables
/// exist.
/// </summary>
public static class StorageSchemaInitializer
{
    public static async Task EnsureCreatedAsync(StorageDbContext db)
    {
        await db.Database.EnsureCreatedAsync();
        // EnsureCreatedAsync only creates the database when it does not
        // exist, so tables added later must be created idempotently here.
        await db.Database.ExecuteSqlRawAsync(
            """
            CREATE TABLE IF NOT EXISTS "AppSettings" (
                "Key" TEXT NOT NULL CONSTRAINT "PK_AppSettings" PRIMARY KEY,
                "Value" TEXT NOT NULL
            );
            """);
        await db.Database.ExecuteSqlRawAsync(
            """
            CREATE TABLE IF NOT EXISTS "Shares" (
                "ItemId" TEXT NOT NULL,
                "ItemType" TEXT NOT NULL,
                "OwnerUserId" TEXT NOT NULL,
                "GranteeUserId" TEXT NOT NULL,
                "SharedByEmail" TEXT NOT NULL,
                CONSTRAINT "PK_Shares" PRIMARY KEY ("ItemId", "GranteeUserId")
            );
            """);
        await db.Database.ExecuteSqlRawAsync(
            """
            CREATE VIRTUAL TABLE IF NOT EXISTS FilesFts USING fts5(
                Name, Text,
                content='Files', content_rowid='rowid',
                tokenize='unicode61 remove_diacritics 2'
            );
            """);
        await db.Database.ExecuteSqlRawAsync(
            """
            CREATE TRIGGER IF NOT EXISTS FilesFts_ai AFTER INSERT ON Files BEGIN
                INSERT INTO FilesFts(rowid, Name, Text) VALUES (NEW.rowid, NEW.Name, NEW.Text);
            END;
            """);
        await db.Database.ExecuteSqlRawAsync(
            """
            CREATE TRIGGER IF NOT EXISTS FilesFts_ad AFTER DELETE ON Files BEGIN
                INSERT INTO FilesFts(FilesFts, rowid, Name, Text)
                    VALUES('delete', OLD.rowid, OLD.Name, OLD.Text);
            END;
            """);
        await db.Database.ExecuteSqlRawAsync(
            """
            CREATE TRIGGER IF NOT EXISTS FilesFts_au AFTER UPDATE ON Files BEGIN
                INSERT INTO FilesFts(FilesFts, rowid, Name, Text)
                    VALUES('delete', OLD.rowid, OLD.Name, OLD.Text);
                INSERT INTO FilesFts(rowid, Name, Text) VALUES (NEW.rowid, NEW.Name, NEW.Text);
            END;
            """);
    }
}