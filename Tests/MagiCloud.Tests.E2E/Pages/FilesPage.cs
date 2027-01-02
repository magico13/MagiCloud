using Microsoft.Playwright;

namespace MagiCloud.Tests.E2E.Pages;

/// <summary>Raised when the page does not show what a test expected.</summary>
public sealed class AssertionException(string message) : Exception(message);

/// <summary>
/// The file listing and upload controls on <c>/</c>, driven the way a user
/// would: real clicks on real buttons.
/// </summary>
public sealed class FilesPage(IPage page)
{
    /// <summary>One row of the listing; Blazorise renders the grid as a table.</summary>
    private ILocator Rows => page.Locator("table.b-datagrid tbody tr");

    public async Task GotoAsync()
    {
        await page.GotoAsync("/");
        await ExpectHeadingAsync("Files");
    }

    /// <summary>Waits for one of the page's headings, which is how a test knows the page settled.</summary>
    public async Task ExpectHeadingAsync(string name)
    {
        await page.GetByRole(AriaRole.Heading, new() { Name = name }).First
            .WaitForAsync(new() { Timeout = 30_000 });
    }

    /// <summary>Opens the New Folder dialog and creates <paramref name="name"/>.</summary>
    public async Task CreateFolderAsync(string name)
    {
        var dialog = Modal();
        await OpenNewFolderDialogAsync(dialog);
        await dialog.GetByLabel("Folder Name").FillAsync(name);
        await dialog.GetByRole(AriaRole.Button, new() { Name = "Create" }).ClickAsync();
        await ExpectRowAsync(name);
    }

    /// <summary>
    /// Presses New Folder until the dialog is really open. The page is
    /// prerendered before the Blazor circuit connects and a press raised in
    /// that gap is dropped without any error, so one click is not enough on its
    /// own. The button is only pressed while the dialog is closed, because once
    /// it is open the dialog would swallow the next press.
    /// </summary>
    private async Task OpenNewFolderDialogAsync(ILocator dialog)
    {
        var newFolder = page.GetByRole(AriaRole.Button, new() { Name = "New Folder" });
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (await dialog.GetByLabel("Folder Name").CountAsync() == 0)
        {
            if (DateTime.UtcNow >= deadline)
            {
                throw new AssertionException("The New Folder dialog never opened.");
            }
            await newFolder.First.ClickAsync();
            await page.WaitForTimeoutAsync(250);
        }
    }

    /// <summary>
    /// Uploads <paramref name="files"/> into the current folder and waits until
    /// every one shows up in the grid. The picker only stages files, so its
    /// Upload button has to be pressed as well.
    /// </summary>
    public async Task UploadAsync(params string[] files)
    {
        await StageFilesAsync(files);
        await page.Locator(".b-file-picker-file-upload").First.ClickAsync();
        foreach (var file in files)
        {
            await ExpectRowAsync(Path.GetFileNameWithoutExtension(file));
        }
    }

    /// <summary>
    /// Puts <paramref name="files"/> into the picker and waits for it to list
    /// them. The page is rendered before the Blazor circuit is connected, and a
    /// change event raised in that gap is dropped, so retry until the picker
    /// acknowledges the files rather than sleeping for a fixed guess.
    /// </summary>
    private async Task StageFilesAsync(string[] files)
    {
        var staged = page.Locator(".b-file-picker-file");
        var input = page.Locator("input[type=file]");
        var deadline = DateTime.UtcNow.AddSeconds(60);
        while (true)
        {
            await input.SetInputFilesAsync(files);
            try
            {
                await staged.First.WaitForAsync(new() { Timeout = 5_000 });
                return;
            }
            catch (TimeoutException) when (DateTime.UtcNow < deadline)
            {
                // The circuit was not listening yet. Emptying the input first
                // matters: selecting the very same file again leaves the value
                // unchanged, so no change event is raised and every retry after
                // the first would be a no-op.
                await input.SetInputFilesAsync(Array.Empty<string>());
            }
        }
    }

    /// <summary>
    /// Clicks into a folder row. Folders render as buttons while files render
    /// as links, so the click targets the button inside the row.
    /// </summary>
    public async Task OpenFolderAsync(string name)
    {
        var row = Row(name);
        await row.GetByRole(AriaRole.Button, new() { Name = name }).ClickAsync();
        // Inside the folder the folder no longer lists itself, so its row going
        // away is the signal that the new listing replaced the old one.
        await row.WaitForAsync(new() { State = WaitForSelectorState.Detached, Timeout = 30_000 });
    }

    public async Task ExpectRowAsync(string text)
    {
        await Row(text).First.WaitForAsync(new() { Timeout = 60_000 });
    }

    /// <summary>
    /// Fails while <paramref name="text"/> is still listed. The grid refreshes
    /// on a delay after uploads and share changes, so poll briefly.
    /// </summary>
    public async Task ExpectNoRowAsync(string text)
    {
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (DateTime.UtcNow < deadline)
        {
            if (await Rows.Filter(new() { HasText = text }).CountAsync() == 0)
            {
                return;
            }
            await page.WaitForTimeoutAsync(500);
        }
        throw new AssertionException($"Row '{text}' is still listed after 20 seconds.");
    }

    /// <summary>Clicks the Access-column button on a row, which opens the share dialog.</summary>
    public async Task<ShareDialog> OpenShareAsync(string rowText)
    {
        await Row(rowText).Locator("td[data-caption='Access'] button").First.ClickAsync();
        var dialog = Modal();
        await dialog.Locator("#share-public").WaitForAsync(new() { Timeout = 30_000 });
        return new ShareDialog(dialog);
    }

    /// <summary>Opens a row's overflow menu and clicks the named item.</summary>
    public async Task RowActionAsync(string rowText, string actionName)
    {
        var row = Row(rowText);
        await row.Locator(".dropdown-toggle").First.ClickAsync();
        await row.Locator(".dropdown-item", new() { HasText = actionName }).First.ClickAsync();
    }

    private ILocator Row(string text) => Rows.Filter(new() { HasText = text });

    /// <summary>
    /// The visible modal. Blazorise leaves a closed modal in the DOM, so the
    /// shown one is the last visible match.
    /// </summary>
    private ILocator Modal() => page.Locator(".modal.show").Last;
}

/// <summary>
/// The admin page's encryption card. Encryption is what turned a short read
/// into a silently truncated upload, so the upload tests only mean something
/// with it on — and the admin page is the only way to turn it on.
/// </summary>
public sealed class AdminPage(IPage page)
{
    /// <summary>
    /// Generates an encryption key if none exists yet, then waits until the
    /// page reports the latest version so later uploads are encrypted.
    /// </summary>
    public async Task EnableEncryptionAsync()
    {
        // Whatever the page logs on its way to failing is worth more than a
        // bare timeout, so keep it for the message thrown at the end.
        var browserMessages = new List<string>();
        page.Console += (_, message) => browserMessages.Add($"[{message.Type}] {message.Text}");
        page.PageError += (_, error) => browserMessages.Add(error);

        await page.GotoAsync("/admin");
        var card = page.Locator(".card").Filter(new() { HasText = "File Encryption" }).First;
        var generate = card.GetByRole(AriaRole.Button, new() { Name = "Generate first encryption key" });
        var latest = card.GetByText("Latest key version:");

        // The page resolves the signed-in user's admin flag before it renders
        // anything, and the card only exists for an admin, so waiting for the
        // card is what separates "still loading" from "no key stored yet".
        await card.WaitForAsync(new() { Timeout = 60_000 });

        // The card reads "Loading..." until the stored status resolves, and a
        // click issued against that placeholder lands on nothing.
        await card.GetByText("Loading...").First
            .WaitForAsync(new() { State = WaitForSelectorState.Hidden, Timeout = 60_000 });

        // The page is prerendered and the Blazor circuit only wires up its
        // event handlers once it connects afterwards, so a press raised in that
        // gap never reaches the server at all. Press, wait for the card to
        // react, and press again while the button is still there.
        var deadline = DateTime.UtcNow.AddSeconds(60);
        while (DateTime.UtcNow < deadline)
        {
            if (await latest.CountAsync() > 0)
            {
                return;
            }
            if (await generate.CountAsync() > 0)
            {
                await generate.First.ClickAsync();
            }
            try
            {
                await latest.First.WaitForAsync(new() { Timeout = 5_000 });
                return;
            }
            catch (TimeoutException)
            {
                // Nothing changed, so the press was dropped. Try once more.
            }
        }

        throw new AssertionException(await DescribeFailureAsync(card, browserMessages));
    }

    /// <summary>
    /// What the page actually showed when no key ever appeared, which is the
    /// only way to tell a dropped press from a handler that failed.
    /// </summary>
    private async Task<string> DescribeFailureAsync(ILocator card, List<string> browserMessages)
    {
        string cardText;
        try
        {
            cardText = (await card.InnerTextAsync()).Trim();
        }
        catch (PlaywrightException)
        {
            cardText = "<the card is gone>";
        }

        var messages = browserMessages.Count == 0
            ? "none"
            : string.Join(" | ", browserMessages.Take(10));
        return "The encryption card never reported a key version after 60 seconds."
            + $"{Environment.NewLine}Page: {page.Url}"
            + $"{Environment.NewLine}Card: {cardText}"
            + $"{Environment.NewLine}Browser: {messages}";
    }
}