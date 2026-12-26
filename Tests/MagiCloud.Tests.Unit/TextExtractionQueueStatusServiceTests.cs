using FluentAssertions;
using MagiCloud.Services;
using MagiCloud.Storage;
using MagiCommon.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace MagiCloud.Tests.Unit;

public class TextExtractionQueueStatusServiceTests : IDisposable
{
    private readonly string _dbPath;
    private readonly DbContextOptions<StorageDbContext> _options;

    public TextExtractionQueueStatusServiceTests()
    {
        _dbPath = Path.Combine(Path.GetTempPath(), $"queue-status-tests-{Guid.NewGuid():N}.db");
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

    private TextExtractionQueueStatusService CreateService(out TextExtractionQueueWrapper wrapper)
    {
        var queueService = new InMemoryMessageQueueService<string>();
        wrapper = new TextExtractionQueueWrapper(queueService);
        var factory = new TestDbContextFactory(_options);
        return new TextExtractionQueueStatusService(wrapper, factory);
    }

    private async Task SeedFileAsync(string id, string name, string userId)
    {
        await using var db = new StorageDbContext(_options);
        db.Files.Add(new ElasticFileInfo
        {
            Id = id,
            Name = name,
            Extension = "txt",
            MimeType = "text/plain",
            UserId = userId
        });
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task GetSnapshotAsync_ResolvesWaitingNamesInDequeueOrder()
    {
        await SeedFileAsync("mine", "mine", "user-1");
        await SeedFileAsync("other", "other", "user-2");
        var service = CreateService(out var wrapper);
        wrapper.AddFileToQueue("mine");
        wrapper.AddFileToQueue("other", priority: true);

        var snapshot = await service.GetSnapshotAsync();

        snapshot.CurrentlyProcessing.Should().BeNull();
        snapshot.Waiting.Select(e => e.FileId).Should().Equal("other", "mine");
        snapshot.Waiting[0].Should().Be(new QueueEntry("other", "other.txt", "text/plain", "user-2"));
        snapshot.Waiting[1].Should().Be(new QueueEntry("mine", "mine.txt", "text/plain", "user-1"));
    }

    [Fact]
    public async Task GetSnapshotAsync_ReportsCurrentFileAndUnknownIds()
    {
        await SeedFileAsync("current", "current", "user-1");
        var service = CreateService(out var wrapper);
        wrapper.AddFileToQueue("missing");
        wrapper.SetCurrentFileId("current");

        var snapshot = await service.GetSnapshotAsync();

        snapshot.CurrentlyProcessing.Should().Be(new QueueEntry("current", "current.txt", "text/plain", "user-1"));
        snapshot.Waiting.Should().ContainSingle().Which.Should().Be(new QueueEntry("missing", null, null, null));
    }

    [Fact]
    public async Task GetSnapshotAsync_EmptyQueue_ReturnsEmptySnapshot()
    {
        var service = CreateService(out _);

        var snapshot = await service.GetSnapshotAsync();

        snapshot.CurrentlyProcessing.Should().BeNull();
        snapshot.Waiting.Should().BeEmpty();
    }

    private sealed class TestDbContextFactory(DbContextOptions<StorageDbContext> options) : IDbContextFactory<StorageDbContext>
    {
        public StorageDbContext CreateDbContext() => new(options);
        public Task<StorageDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(new StorageDbContext(options));
    }
}
