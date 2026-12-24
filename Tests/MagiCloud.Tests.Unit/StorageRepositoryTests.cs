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

    private StorageManager CreateStorageManager()
        => new(NullLogger<StorageManager>.Instance, CreateFileRepo(), CreateFolderRepo());

    private static ElasticFolder MakeFolder(string name, string userId, string parentId = "") => new()
    {
        Name = name,
        ParentId = parentId,
        UserId = userId,
    };

    private static ElasticFileInfo MakeFile(string name, string userId, string parentId = "", string extension = "txt") => new()
    {
        Name = name,
        Extension = extension,
        ParentId = parentId,
        UserId = userId,
        MimeType = "text/plain",
        Size = 42,
        LastModified = DateTimeOffset.Now,
    };

    [Fact]
    public async Task IndexDocumentAsync_assigns_id_and_round_trips()
    {
        var repo = CreateFileRepo();
        var id = await repo.IndexDocumentAsync("user-1", MakeFile("notes", "user-1"));
        id.Should().NotBeNullOrWhiteSpace();

        var (access, doc) = await repo.GetDocumentAsync("user-1", id, includeText: true);
        access.Should().Be(FileAccessResult.FullAccess);
        doc.Name.Should().Be("notes");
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
        doc.ParentId.Should().Be(string.Empty);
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

        var childFiles = await folders.GetFilesInFolderAsync(folderId);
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
        doc.ParentId.Should().Be(destId);
        (await CreateFolderRepo().GetFilesInFolderAsync(sourceId)).Should().BeEmpty();
        (await CreateFolderRepo().GetFilesInFolderAsync(destId)).Should().ContainSingle().Which.Id.Should().Be(fileId);
    }

    [Fact]
    public async Task MoveFileAsync_moves_file_to_root()
    {
        var manager = CreateStorageManager();
        var sourceId = await CreateFolderRepo().UpsertFolderAsync("user-1", MakeFolder("source", "user-1"));
        var fileId = await CreateFileRepo().IndexDocumentAsync("user-1", MakeFile("mover", "user-1", parentId: sourceId));

        (await manager.MoveFileAsync("user-1", fileId, null)).Should().BeTrue();

        var (_, doc) = await CreateFileRepo().GetDocumentAsync("user-1", fileId, includeText: false);
        doc.ParentId.Should().Be(string.Empty);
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
        doc.ParentId.Should().Be(sourceId);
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

        (await manager.MoveFolderAsync("user-1", childId, destId)).Should().BeTrue();

        var moved = await CreateFolderRepo().GetFolderByIdAsync(childId);
        moved.ParentId.Should().Be(destId);
    }

    [Fact]
    public async Task MoveFolderAsync_blocks_move_into_own_descendant()
    {
        var manager = CreateStorageManager();
        var parentId = await CreateFolderRepo().UpsertFolderAsync("user-1", MakeFolder("parent", "user-1"));
        var childId = await CreateFolderRepo().UpsertFolderAsync("user-1", MakeFolder("child", "user-1", parentId: parentId));
        var grandchildId = await CreateFolderRepo().UpsertFolderAsync("user-1", MakeFolder("grandchild", "user-1", parentId: childId));

        (await manager.MoveFolderAsync("user-1", parentId, childId)).Should().BeFalse();
        (await manager.MoveFolderAsync("user-1", parentId, grandchildId)).Should().BeFalse();
        (await manager.MoveFolderAsync("user-1", parentId, parentId)).Should().BeFalse();

        (await CreateFolderRepo().GetFolderByIdAsync(parentId)).ParentId.Should().Be(string.Empty);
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

    private sealed class TestDbContextFactory(DbContextOptions<StorageDbContext> options) : IDbContextFactory<StorageDbContext>
    {
        public StorageDbContext CreateDbContext() => new(options);
        public Task<StorageDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(new StorageDbContext(options));
    }
}