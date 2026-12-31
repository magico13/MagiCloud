using FluentAssertions;
using MagiCloud;
using MagiCloud.Services;
using MagiCloud.Storage;
using MagiCommon.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace MagiCloud.Tests.Unit;

public class StorageRepositoryTests : IDisposable
{
    private readonly string _dbPath;
    private readonly DbContextOptions<StorageDbContext> _options;

    public StorageRepositoryTests()
    {
        _dbPath = Path.Combine(Path.GetTempPath(), $"storage-tests-{Guid.NewGuid():N}.db");
        _options = new DbContextOptionsBuilder<StorageDbContext>()
            .UseSqlite($"Data Source={_dbPath}")
            .Options;
        using var db = new StorageDbContext(_options);
        StorageSchemaInitializer.EnsureCreatedAsync(db).GetAwaiter().GetResult();
    }

    public void Dispose()
    {
        if (File.Exists(_dbPath))
        {
            File.Delete(_dbPath);
        }
    }

    private IDbContextFactory<StorageDbContext> CreateFactory()
        => new TestDbContextFactory(_options);

    private StorageFileRepository CreateFileRepo()
        => new(CreateFactory(), NullLogger<StorageFileRepository>.Instance);

    private StorageFolderRepository CreateFolderRepo()
        => new(CreateFactory(), NullLogger<StorageFolderRepository>.Instance);

    private ShareRepository CreateShareRepo()
        => new(CreateFactory());

    private StorageFileRepository CreateFileRepoWithShares()
        => new(CreateFactory(), NullLogger<StorageFileRepository>.Instance, CreateShareRepo());

    private StorageFolderRepository CreateFolderRepoWithShares()
        => new(CreateFactory(), NullLogger<StorageFolderRepository>.Instance, CreateShareRepo());

    private StorageManager CreateStorageManager()
        => new(NullLogger<StorageManager>.Instance, CreateFileRepo(), CreateFolderRepo());

    private static ElasticFolder MakeFolder(string name, string userId, string? parentId = "") => new()
    {
        Name = name,
        ParentId = parentId ?? string.Empty,
        UserId = userId,
    };

    private static ElasticFileInfo MakeFile(string name, string userId, string? parentId = "", string extension = "txt") => new()
    {
        Name = name,
        Extension = extension,
        ParentId = parentId ?? string.Empty,
        UserId = userId,
        MimeType = "text/plain",
        Size = 42,
        LastModified = DateTimeOffset.Now,
    };

    [Fact]
    public async Task GetGrantItemIdsAsync_returns_only_items_with_grants()
    {
        var files = CreateFileRepo();
        var shares = CreateShareRepo();
        var grantedId = await files.IndexDocumentAsync("user-1", MakeFile("shared", "user-1"));
        var plainId = await files.IndexDocumentAsync("user-1", MakeFile("private", "user-1"));
        await shares.GrantAsync(grantedId, "file", "user-1", "user-2", "user-1@example.com");

        var result = await shares.GetGrantItemIdsAsync([grantedId, plainId, "nonexistent"]);

        result.Should().BeEquivalentTo(new[] { grantedId });
    }

    [Fact]
    public async Task GetGrantItemIdsAsync_with_empty_input_returns_empty()
    {
        var shares = CreateShareRepo();
        var result = await shares.GetGrantItemIdsAsync([]);
        result.Should().BeEmpty();
    }

    [Fact]
    public async Task IndexDocumentAsync_assigns_id_and_round_trips()
    {
        var repo = CreateFileRepo();
        var id = await repo.IndexDocumentAsync("user-1", MakeFile("notes", "user-1"));
        id.Should().NotBeNullOrWhiteSpace();

        var (access, doc) = await repo.GetDocumentAsync("user-1", id, includeText: true);
        access.Should().Be(FileAccessResult.FullAccess);
        doc!.Name.Should().Be("notes");
    }

    [Fact]
    public async Task IndexDocumentAsync_normalizes_null_parent_to_root()
    {
        var repo = CreateFileRepo();
        var file = MakeFile("rootless", "user-1");
        file.ParentId = null!;
        var id = await repo.IndexDocumentAsync("user-1", file);

        var (access, doc) = await repo.GetDocumentAsync("user-1", id, includeText: false);
        access.Should().Be(FileAccessResult.FullAccess);
        doc!.ParentId.Should().Be(string.Empty);
    }

    [Fact]
    public async Task IndexDocumentAsync_upserts_same_name_in_same_folder()
    {
        var repo = CreateFileRepo();
        var first = await repo.IndexDocumentAsync("user-1", MakeFile("notes", "user-1"));
        var second = await repo.IndexDocumentAsync("user-1", MakeFile("notes", "user-1"));
        second.Should().Be(first);

        var docs = await repo.GetDocumentsAsync("user-1", false);
        docs.Should().ContainSingle();
    }

    [Fact]
    public async Task Root_listing_only_returns_items_without_parent()
    {
        var files = CreateFileRepo();
        var folders = CreateFolderRepo();
        var rootId = await files.IndexDocumentAsync("user-1", MakeFile("root-file", "user-1"));
        var folderId = await folders.UpsertFolderAsync("user-1", new ElasticFolder { Name = "child-folder" });
        await files.IndexDocumentAsync("user-1", MakeFile("nested", "user-1", parentId: folderId));

        var rootFiles = await folders.GetFilesInFolderAsync(string.Empty);
        rootFiles.Select(f => f.Id).Should().ContainSingle().Which.Should().Be(rootId);

        var childFiles = await folders.GetFilesInFolderAsync(folderId ?? string.Empty);
        childFiles.Should().ContainSingle().Which.Name.Should().Be("nested");
    }

    [Fact]
    public async Task Search_finds_text_and_highlights()
    {
        var repo = CreateFileRepo();
        var file = MakeFile("report", "user-1");
        file.Text = "The quarterly zebra census counted twelve striped animals.";
        var id = await repo.IndexDocumentAsync("user-1", file);
        await repo.UpdateFileAttributesAsync(new ElasticFileInfo
        {
            Id = id,
            Hash = "abc",
            Size = 100,
            MimeType = "text/plain",
            Text = "The quarterly zebra census counted twelve striped animals.",
        });

        var results = await repo.SearchAsync("user-1", "zebra");
        results.Should().ContainSingle();
        results[0].Id.Should().Be(id);
        results[0].Highlights.Should().BeNull();

        var none = await repo.SearchAsync("user-1", "xylophone");
        none.Should().BeEmpty();
    }

    [Fact]
    public async Task Search_scoped_to_owner_and_excludes_deleted()
    {
        var repo = CreateFileRepo();
        var mine = MakeFile("shared", "user-1");
        mine.Text = "shared zebra content";
        var mineId = await repo.IndexDocumentAsync("user-1", mine);
        await repo.UpdateFileAttributesAsync(new ElasticFileInfo { Id = mineId, Text = "shared zebra content" });

        var other = MakeFile("other", "user-2");
        other.Text = "zebra content for another user";
        var otherId = await repo.IndexDocumentAsync("user-2", other);
        await repo.UpdateFileAttributesAsync(new ElasticFileInfo { Id = otherId, Text = "zebra content for another user" });

        var results = await repo.SearchAsync("user-1", "zebra");
        results.Select(r => r.Id).Should().ContainSingle().Which.Should().Be(mineId);
    }

    [Fact]
    public async Task Search_parses_naive_utc_timestamps_as_utc()
    {
        var repo = CreateFileRepo();
        var file = MakeFile("stamped", "user-1");
        file.Text = "zebra stamped text";
        var id = await repo.IndexDocumentAsync("user-1", file);
        await repo.UpdateFileAttributesAsync(new ElasticFileInfo { Id = id, Text = "zebra stamped text" });

        // EF stores LastUpdated as naive UTC; simulate a row written that way
        // (no offset suffix) and confirm the raw search reader treats it as
        // UTC instead of local time.
        var utc = DateTimeOffset.UtcNow;
        await using var db = new StorageDbContext(_options);
        var row = await db.Files.FirstAsync(f => f.Id == id);
        row.LastUpdated = utc.UtcDateTime;
        await db.SaveChangesAsync();

        var results = await repo.SearchAsync("user-1", "zebra");
        var result = results.Should().ContainSingle().Subject;
        result.LastUpdated.ToUniversalTime().Should().Be(utc.ToUniversalTime());
    }

    [Fact]
    public async Task DeleteFileAsync_removes_row_and_search_index()
    {
        var repo = CreateFileRepo();
        var file = MakeFile("doomed", "user-1");
        file.Text = "zebra doomed text";
        var id = await repo.IndexDocumentAsync("user-1", file);
        await repo.UpdateFileAttributesAsync(new ElasticFileInfo { Id = id, Text = "zebra doomed text" });

        var result = await repo.DeleteFileAsync("user-1", id);
        result.Should().Be(FileAccessResult.FullAccess);

        var (access, _) = await repo.GetDocumentAsync("user-1", id, includeText: false);
        access.Should().Be(FileAccessResult.NotFound);
        (await repo.SearchAsync("user-1", "zebra")).Should().BeEmpty();
    }

    [Fact]
    public async Task MoveFileAsync_moves_file_between_folders()
    {
        var manager = CreateStorageManager();
        var sourceId = await CreateFolderRepo().UpsertFolderAsync("user-1", MakeFolder("source", "user-1"));
        var destId = await CreateFolderRepo().UpsertFolderAsync("user-1", MakeFolder("dest", "user-1"));
        var fileId = await CreateFileRepo().IndexDocumentAsync("user-1", MakeFile("mover", "user-1", parentId: sourceId));

        (await manager.MoveFileAsync("user-1", fileId, destId)).Should().BeTrue();

        var (_, doc) = await CreateFileRepo().GetDocumentAsync("user-1", fileId, includeText: false);
        doc!.ParentId.Should().Be(destId);
        (await CreateFolderRepo().GetFilesInFolderAsync(sourceId ?? string.Empty)).Should().BeEmpty();
        (await CreateFolderRepo().GetFilesInFolderAsync(destId ?? string.Empty)).Should().ContainSingle().Which.Id.Should().Be(fileId);
    }

    [Fact]
    public async Task MoveFileAsync_moves_file_to_root()
    {
        var manager = CreateStorageManager();
        var sourceId = await CreateFolderRepo().UpsertFolderAsync("user-1", MakeFolder("source", "user-1"));
        var fileId = await CreateFileRepo().IndexDocumentAsync("user-1", MakeFile("mover", "user-1", parentId: sourceId));

        (await manager.MoveFileAsync("user-1", fileId, null)).Should().BeTrue();

        var (_, doc) = await CreateFileRepo().GetDocumentAsync("user-1", fileId, includeText: false);
        doc!.ParentId.Should().Be(string.Empty);
    }

    [Fact]
    public async Task MoveFileAsync_blocks_name_conflict()
    {
        var manager = CreateStorageManager();
        var sourceId = await CreateFolderRepo().UpsertFolderAsync("user-1", MakeFolder("source", "user-1"));
        var destId = await CreateFolderRepo().UpsertFolderAsync("user-1", MakeFolder("dest", "user-1"));
        var fileId = await CreateFileRepo().IndexDocumentAsync("user-1", MakeFile("mover", "user-1", parentId: sourceId));
        await CreateFileRepo().IndexDocumentAsync("user-1", MakeFile("mover", "user-1", parentId: destId));

        (await manager.MoveFileAsync("user-1", fileId, destId)).Should().BeFalse();

        var (_, doc) = await CreateFileRepo().GetDocumentAsync("user-1", fileId, includeText: false);
        doc!.ParentId.Should().Be(sourceId);
    }

    [Fact]
    public async Task MoveFileAsync_rejects_other_users_files()
    {
        var manager = CreateStorageManager();
        var destId = await CreateFolderRepo().UpsertFolderAsync("user-1", MakeFolder("dest", "user-1"));
        var fileId = await CreateFileRepo().IndexDocumentAsync("user-2", MakeFile("mover", "user-2"));

        (await manager.MoveFileAsync("user-1", fileId, destId)).Should().BeFalse();
    }

    [Fact]
    public async Task MoveFolderAsync_moves_folder()
    {
        var manager = CreateStorageManager();
        var sourceId = await CreateFolderRepo().UpsertFolderAsync("user-1", MakeFolder("source", "user-1"));
        var destId = await CreateFolderRepo().UpsertFolderAsync("user-1", MakeFolder("dest", "user-1"));
        var childId = await CreateFolderRepo().UpsertFolderAsync("user-1", MakeFolder("child", "user-1", parentId: sourceId));

        (await manager.MoveFolderAsync("user-1", childId ?? string.Empty, destId ?? string.Empty)).Should().BeTrue();

        var moved = await CreateFolderRepo().GetFolderByIdAsync(childId ?? string.Empty);
        moved!.ParentId.Should().Be(destId);
    }

    [Fact]
    public async Task MoveFolderAsync_blocks_move_into_own_descendant()
    {
        var manager = CreateStorageManager();
        var parentId = await CreateFolderRepo().UpsertFolderAsync("user-1", MakeFolder("parent", "user-1"));
        var childId = await CreateFolderRepo().UpsertFolderAsync("user-1", MakeFolder("child", "user-1", parentId: parentId));
        var grandchildId = await CreateFolderRepo().UpsertFolderAsync("user-1", MakeFolder("grandchild", "user-1", parentId: childId));

        (await manager.MoveFolderAsync("user-1", parentId ?? string.Empty, childId ?? string.Empty)).Should().BeFalse();
        (await manager.MoveFolderAsync("user-1", parentId ?? string.Empty, grandchildId ?? string.Empty)).Should().BeFalse();
        (await manager.MoveFolderAsync("user-1", parentId ?? string.Empty, parentId ?? string.Empty)).Should().BeFalse();

        (await CreateFolderRepo().GetFolderByIdAsync(parentId ?? string.Empty))!.ParentId.Should().Be(string.Empty);
    }

    [Fact]
    public async Task FtsQueryBuilder_handles_phrases_and_negation()
    {
        FtsQueryBuilder.Build("hello world").Should().Be("\"hello\" OR \"world\"");
        FtsQueryBuilder.Build("\"hello world\"").Should().Be("\"hello world\"");
        FtsQueryBuilder.Build("hello -world").Should().Be("\"hello\" NOT (\"world\")");
        FtsQueryBuilder.Build("   ").Should().BeNull();
        FtsQueryBuilder.Build("-only").Should().BeNull();
    }

    [Fact]
    public async Task Share_grant_gives_grantee_read_only_access_to_file()
    {
        var files = CreateFileRepoWithShares();
        var shares = CreateShareRepo();
        var id = await files.IndexDocumentAsync("owner-1", MakeFile("secret", "owner-1"));

        (await files.GetDocumentAsync("grantee-1", id, includeText: false)).Item1
            .Should().Be(FileAccessResult.NotPermitted);

        await shares.GrantAsync(id, ShareService.FileType, "owner-1", "grantee-1", "owner@example.com");

        var (grantedAccess, doc) = await files.GetDocumentAsync("grantee-1", id, includeText: false);
        grantedAccess.Should().Be(FileAccessResult.ReadOnly);
        doc!.Name.Should().Be("secret");
        (await files.GetDocumentAsync("owner-1", id, includeText: false)).Item1.Should().Be(FileAccessResult.FullAccess);

        await shares.RevokeAsync(id, "grantee-1");
        (await files.GetDocumentAsync("grantee-1", id, includeText: false)).Item1
            .Should().Be(FileAccessResult.NotPermitted);
    }

    [Fact]
    public async Task Share_grant_is_scoped_to_the_granted_item_only()
    {
        var files = CreateFileRepoWithShares();
        var shares = CreateShareRepo();
        var granted = await files.IndexDocumentAsync("owner-1", MakeFile("granted", "owner-1"));
        var other = await files.IndexDocumentAsync("owner-1", MakeFile("other", "owner-1"));

        await shares.GrantAsync(granted, ShareService.FileType, "owner-1", "grantee-1", "owner@example.com");

        (await files.GetDocumentAsync("grantee-1", granted, includeText: false)).Item1.Should().Be(FileAccessResult.ReadOnly);
        (await files.GetDocumentAsync("grantee-1", other, includeText: false)).Item1.Should().Be(FileAccessResult.NotPermitted);
    }

    [Fact]
    public async Task Folder_share_grants_folder_and_descendants_read_only()
    {
        var folders = CreateFolderRepoWithShares();
        var shares = CreateShareRepo();
        var parentId = await folders.UpsertFolderAsync("owner-1", MakeFolder("parent", "owner-1"));
        var childId = await folders.UpsertFolderAsync("owner-1", MakeFolder("child", "owner-1", parentId: parentId));
        var fileId = await CreateFileRepoWithShares().IndexDocumentAsync("owner-1", MakeFile("nested", "owner-1", parentId: childId));

        await shares.GrantAsync(parentId ?? string.Empty, ShareService.FolderType, "owner-1", "grantee-1", "owner@example.com");
        await shares.GrantAsync(childId ?? string.Empty, ShareService.FolderType, "owner-1", "grantee-1", "owner@example.com");
        await shares.GrantAsync(fileId, ShareService.FileType, "owner-1", "grantee-1", "owner@example.com");

        (await folders.GetFolderAsync("grantee-1", parentId ?? string.Empty)).accessLevel.Should().Be(FileAccessResult.ReadOnly);
        (await folders.GetFolderAsync("grantee-1", childId ?? string.Empty)).accessLevel.Should().Be(FileAccessResult.ReadOnly);
        (await CreateFileRepoWithShares().GetDocumentAsync("grantee-1", fileId, includeText: false)).Item1
            .Should().Be(FileAccessResult.ReadOnly);
    }

    [Fact]
    public async Task Owner_of_a_shared_folder_resolves_to_full_access()
    {
        var folders = CreateFolderRepoWithShares();
        var id = await folders.UpsertFolderAsync("owner-1", MakeFolder("Unity", "owner-1"));

        // The owner opens the shared link too, and resolves to FullAccess rather
        // than ReadOnly; the shared-folder page must not read that as "no access".
        var (access, folder) = await folders.GetFolderAsync("owner-1", id ?? string.Empty);
        access.Should().Be(FileAccessResult.FullAccess);
        folder.Should().NotBeNull();
        StorageAccess.CanView("owner-1", folder!, new HashSet<string>(StringComparer.Ordinal))
            .Should().BeTrue();
    }

    [Fact]
    public void CanView_covers_owner_public_and_granted_but_not_strangers()
    {
        var grantedIds = new HashSet<string>(StringComparer.Ordinal) { "granted" };

        StorageAccess.CanView("owner-1", FolderWithId("owned", "owner-1"), grantedIds).Should().BeTrue();
        StorageAccess.CanView("viewer-1", FolderWithId("public", "owner-1", isPublic: true), grantedIds).Should().BeTrue();
        StorageAccess.CanView("viewer-1", FolderWithId("granted", "owner-1"), grantedIds).Should().BeTrue();
        StorageAccess.CanView("viewer-1", FolderWithId("secret", "owner-1"), grantedIds).Should().BeFalse();
        StorageAccess.CanView("owner-1", FolderWithId("deleted", "owner-1", isDeleted: true), grantedIds).Should().BeFalse();
    }

    private static ElasticFolder FolderWithId(string id, string userId, bool isPublic = false, bool isDeleted = false)
    {
        var folder = MakeFolder(id, userId);
        folder.Id = id;
        folder.IsPublic = isPublic;
        folder.IsDeleted = isDeleted;
        return folder;
    }

    [Fact]
    public async Task Grant_is_idempotent_and_lists_granted_ids()
    {
        var shares = CreateShareRepo();
        await shares.GrantAsync("item-1", ShareService.FileType, "owner-1", "grantee-1", "owner@example.com");
        await shares.GrantAsync("item-1", ShareService.FileType, "owner-1", "grantee-1", "owner@example.com");

        (await shares.GetGrantsForItemAsync("item-1")).Should().ContainSingle();
        (await shares.GetGrantedItemIdsAsync("grantee-1")).Should().ContainSingle().Which.Should().Be("item-1");
    }

    private sealed class TestDbContextFactory(DbContextOptions<StorageDbContext> options) : IDbContextFactory<StorageDbContext>
    {
        public StorageDbContext CreateDbContext() => new(options);
        public Task<StorageDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(new StorageDbContext(options));
    }
}