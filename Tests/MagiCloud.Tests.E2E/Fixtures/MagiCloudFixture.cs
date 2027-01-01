using MagiCloud.Tests.E2E.Pages;
using Microsoft.Playwright;
using Xunit;

namespace MagiCloud.Tests.E2E.Fixtures;

/// <summary>
/// One app instance and one browser for the whole end-to-end suite. Starting
/// the app costs seconds and the tests only read what they create, so sharing
/// it keeps the suite fast; tests inside a collection run one at a time, so
/// nothing races over the database.
/// </summary>
public sealed class MagiCloudFixture : IAsyncLifetime
{
    private const string Password = "Passw0rd!23";

    /// <summary>
    /// Set to watch a run: the browser window stays on screen and each test
    /// pauses briefly before closing, which is the quickest way to see what the
    /// suite is actually clicking.
    /// </summary>
    private static bool Watched => Environment.GetEnvironmentVariable("MAGICLOUD_E2E_WATCH") == "1";

    public MagiCloudServer Server { get; } = new();

    public IPlaywright Driver { get; private set; } = null!;
    public IBrowser Browser { get; private set; } = null!;

    /// <summary>The first account registered, which the app treats as admin.</summary>
    public E2EUser Admin { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        await Server.StartAsync();

        Driver = await Playwright.CreateAsync();
        Browser = await Driver.Chromium.LaunchAsync(new()
        {
            Headless = !Watched,
            // Every action is paced, so a watched run is legible rather than a
            // blur of clicks.
            SlowMo = Watched ? 350 : null,
        });

        Admin = await Server.RegisterUserAsync($"admin-{Guid.NewGuid():N}@example.com", Password);

        // Encryption has to be on before anything is uploaded: an unencrypted
        // upload takes a different code path, and the truncation bug only
        // showed up on the encrypted one.
        await using var adminContext = await NewSignedInContextAsync(Admin);
        var adminPage = await adminContext.NewPageAsync();
        await new AdminPage(adminPage).EnableEncryptionAsync();
    }

    public async Task DisposeAsync()
    {
        await Browser.DisposeAsync();
        Driver.Dispose();
        await Server.DisposeAsync();
    }

    /// <summary>Registers a fresh account without signing it in; used for diagnostics.</summary>
    public async Task<(E2EUser User, IBrowserContext Context)> NewRawUserAsync(string prefix)
    {
        var user = await Server.RegisterUserAsync($"{prefix}-{Guid.NewGuid():N}@example.com", Password);
        return (user, await NewContextAsync());
    }

    /// <summary>Registers a fresh account and returns a browser context signed in as it.</summary>
    public async Task<(E2EUser User, IBrowserContext Context)> NewUserAsync(string prefix)
    {
        var user = await Server.RegisterUserAsync($"{prefix}-{Guid.NewGuid():N}@example.com", Password);
        return (user, await NewSignedInContextAsync(user));
    }

    /// <summary>
    /// Signs in through the real login form and waits for the file listing, so
    /// a broken sign-in fails here rather than as a confusing later timeout.
    /// </summary>
    public async Task<IBrowserContext> NewSignedInContextAsync(E2EUser user)
    {
        var context = await NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync("/Identity/Account/Login");

        await page.Locator("#Input_Email").FillAsync(user.Email);
        await page.Locator("#Input_Password").FillAsync(user.Password);
        await page.Locator("#login-submit").ClickAsync();

        await page.GetByRole(AriaRole.Heading, new() { Name = "Files" }).First
            .WaitForAsync(new() { Timeout = 30_000 });
        await page.CloseAsync();
        return context;
    }

    /// <summary>
    /// A context that has never signed in, for checking what an anonymous
    /// visitor is allowed to reach.
    /// </summary>
    public Task<IBrowserContext> NewSignedOutContextAsync() => NewContextAsync();

    /// <summary>
    /// A fresh context anchored at the app's address, so page objects can
    /// navigate with relative paths. The port changes every run, which is why
    /// the base URL is set on the context rather than hard-coded anywhere.
    /// </summary>
    private async Task<IBrowserContext> NewContextAsync()
        => await Browser.NewContextAsync(new() { BaseURL = Server.BaseUrl });
}

[CollectionDefinition("MagiCloud E2E")]
public sealed class MagiCloudCollection : ICollectionFixture<MagiCloudFixture>;