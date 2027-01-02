using FluentAssertions;
using MagiCloud.Tests.E2E.Fixtures;
using MagiCloud.Tests.E2E.Pages;
using Microsoft.Playwright;
using System.Text;
using Xunit;

namespace MagiCloud.Tests.E2E;

/// <summary>
/// End-to-end coverage of the flows that broke silently in production: an
/// upload that reported success while storing a truncated file, and sharing
/// that only looked like it worked.
/// </summary>
[Collection("MagiCloud E2E")]
[HoldOnScreen]
public sealed class UploadAndShareTests(MagiCloudFixture app)
{
    [Fact]
    public async Task UploadStoresTheWholeFileEvenWhenEncryptionIsOn()
    {
        var (_, context) = await app.NewUserAsync("owner");
        await using var _ = context;
        var page = await context.NewPageAsync();
        var files = new FilesPage(page);
        await files.GotoAsync();

        // Spans several 64 KiB plaintext blocks, which is the shape that
        // truncated: a short read ended one block and the old code stopped.
        var payload = BuildPayload(300 * 1024);
        var uploadPath = WriteTempFile("e2e-payload.bin", payload);

        await files.UploadAsync(uploadPath);

        var stored = await DownloadStoredFileAsync(page, context, "e2e-payload");
        stored.Should().BeEquivalentTo(payload,
            "an encrypted upload must not be cut short at a block boundary");
    }

    [Fact]
    public async Task UploadedFileSurvivesAReloadAndIsStillListed()
    {
        var (_, context) = await app.NewUserAsync("viewer");
        await using var _ = context;
        var page = await context.NewPageAsync();
        var files = new FilesPage(page);
        await files.GotoAsync();

        var payload = Encoding.UTF8.GetBytes("MagiCloud e2e viewer payload.\n");
        var uploadPath = WriteTempFile("e2e-viewer.txt", payload);
        await files.UploadAsync(uploadPath);

        // A reload re-reads the listing from the database, so a row that only
        // lived in the grid's in-memory state would vanish here.
        await page.ReloadAsync();
        await files.ExpectRowAsync("e2e-viewer");

        var stored = await DownloadStoredFileAsync(page, context, "e2e-viewer");
        stored.Should().BeEquivalentTo(payload);
    }

    [Fact]
    public async Task FilesUploadedIntoANewFolderStayInThatFolder()
    {
        var (_, context) = await app.NewUserAsync("folders");
        await using var _ = context;
        var page = await context.NewPageAsync();
        var files = new FilesPage(page);
        await files.GotoAsync();

        await files.CreateFolderAsync("e2e-folder");
        await files.OpenFolderAsync("e2e-folder");

        var payload = BuildPayload(150 * 1024);
        var uploadPath = WriteTempFile("e2e-in-folder.bin", payload);
        await files.UploadAsync(uploadPath);

        var stored = await DownloadStoredFileAsync(page, context, "e2e-in-folder");
        stored.Should().BeEquivalentTo(payload);

        // And the file is still in the folder after navigating away and back,
        // which is what proves the upload recorded the right parent.
        await page.GotoAsync("/");
        await files.ExpectRowAsync("e2e-folder");
        await files.OpenFolderAsync("e2e-folder");
        await files.ExpectRowAsync("e2e-in-folder");
    }

    [Fact]
    public async Task GrantingAccessLetsAnotherUserFetchTheSharedFile()
    {
        var (_, ownerContext) = await app.NewUserAsync("giver");
        await using var _ = ownerContext;
        var (grantee, granteeContext) = await app.NewUserAsync("taker");
        await using var __ = granteeContext;

        var ownerPage = await ownerContext.NewPageAsync();
        var files = new FilesPage(ownerPage);
        await files.GotoAsync();

        var payload = BuildPayload(120 * 1024);
        var uploadPath = WriteTempFile("e2e-shared.bin", payload);
        await files.UploadAsync(uploadPath);

        var dialog = await files.OpenShareAsync("e2e-shared");
        await dialog.QueueShareWithAsync(grantee.Email);
        await dialog.ApplyAsync();

        (await dialog.GranteeEmailsAsync()).Should().Contain(grantee.Email,
            "the dialog must list the grantee as shared, not merely queued");

        // The grantee's own listing stays empty: the file is not theirs, they
        // reach it through the grant alone.
        var granteePage = await granteeContext.NewPageAsync();
        await granteePage.GotoAsync("/");
        await granteePage.GetByText("No files found").First.WaitForAsync();

        // The id only appears in the owner's listing, so the lookup runs on the
        // owner's page while the fetch carries the grantee's session: a 200 here
        // is the grant working, not the file being the grantee's own.
        var stored = await DownloadStoredFileAsync(ownerPage, granteeContext, "e2e-shared");
        stored.Should().BeEquivalentTo(payload,
            "a granted user must get the same bytes the owner uploaded");
    }

    [Fact]
    public async Task MakingAFilePublicLetsAnAnonymousVisitorFetchIt()
    {
        var (_, ownerContext) = await app.NewUserAsync("publisher");
        await using var _ = ownerContext;
        var page = await ownerContext.NewPageAsync();
        var files = new FilesPage(page);
        await files.GotoAsync();

        var payload = BuildPayload(64 * 1024);
        await files.UploadAsync(WriteTempFile("e2e-public.bin", payload));

        var dialog = await files.OpenShareAsync("e2e-public");
        await dialog.SetPublicAsync(true);
        await dialog.ApplyAsync();

        // A context that has never signed in, so a 200 here can only come from
        // the public flag rather than from a session cookie.
        await using var visitor = await app.NewSignedOutContextAsync();
        var stored = await DownloadStoredFileAsync(page, visitor, "e2e-public");
        stored.Should().BeEquivalentTo(payload,
            "a public file has to be readable without signing in");
    }

    private static byte[] BuildPayload(int size)
    {
        // Deterministic content, so a truncated or reordered stream cannot pass
        // by looking merely different in length.
        var payload = new byte[size];
        new Random(1234).NextBytes(payload);
        return payload;
    }

    private static string WriteTempFile(string name, byte[] content)
    {
        var directory = Path.Combine(Path.GetTempPath(), "magicloud-e2e-uploads");
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, name);
        File.WriteAllBytes(path, content);
        return path;
    }

    /// <summary>
    /// Fetches a stored file through the API with the context's session cookie.
    /// Going through the API rather than the viewer keeps the assertion about
    /// the bytes on disk rather than about a player's rendering.
    /// </summary>
    /// <summary>
    /// Polls until <paramref name="name"/>'s bytes can be fetched with
    /// <paramref name="context"/>'s session. <paramref name="lookupPage"/> is a
    /// signed-in page whose listing supplies the file's id.
    /// </summary>
    /// <remarks>
    /// The row shows up in the grid as soon as the document is indexed, but the
    /// browser streams the bytes back over the Blazor circuit afterwards, so the
    /// file on disk appears some seconds later. Polling for the content is what
    /// keeps the test from racing that: a missing file mid-write must not be
    /// mistaken for a failed upload.
    /// </remarks>
    private static async Task<byte[]> DownloadStoredFileAsync(IPage lookupPage, IBrowserContext context, string name)
    {
        byte[]? content = null;
        var deadline = DateTime.UtcNow.AddSeconds(60);
        do
        {
            content = await TryDownloadAsync(lookupPage, context, name);
            if (content is not null)
            {
                return content;
            }
            await lookupPage.WaitForTimeoutAsync(500);
        }
        while (DateTime.UtcNow < deadline);

        throw new AssertionException(
            $"The bytes for '{name}' never became readable through the API within 60 seconds.");
    }

    /// <summary>
    /// Looks the file up by base name and fetches its stored bytes, or returns
    /// null while the upload is still in flight.
    /// </summary>
    private static async Task<byte[]?> TryDownloadAsync(IPage page, IBrowserContext context, string name)
    {
        // /api/files returns the caller's own files with the base name and id;
        // the id is the only stable handle on the stored bytes.
        var id = await page.EvaluateAsync<string?>(
            """
            async name => {
                const response = await fetch('/api/files');
                if (!response.ok) { return null; }
                const files = await response.json();
                const match = files.find(f => f.name === name);
                return match ? match.id : null;
            }
            """, name);

        if (id is null)
        {
            return null;
        }

        var response = await context.APIRequest.GetAsync($"/api/filecontent/{id}");
        return response.Ok ? await response.BodyAsync() : null;
    }
}