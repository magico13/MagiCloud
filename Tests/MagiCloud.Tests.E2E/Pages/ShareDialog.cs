using Microsoft.Playwright;

namespace MagiCloud.Tests.E2E.Pages;

/// <summary>
/// The sharing dialog: toggling the public flag, granting access to another
/// user, and seeing what has already been granted.
/// </summary>
public sealed class ShareDialog(ILocator modal)
{
    public ILocator Modal { get; } = modal;

    public ILocator PublicCheckbox => Modal.Locator("#share-public");

    /// <summary>The "Shared with" table body, empty when nobody has access.</summary>
    public ILocator GranteeRows => Modal.Locator("table tbody tr");

    public async Task SetPublicAsync(bool isPublic)
    {
        if (await PublicCheckbox.IsCheckedAsync() != isPublic)
        {
            await PublicCheckbox.ClickAsync();
        }
    }

    /// <summary>
    /// Picks a user in the "Share with" list. The options carry the user id as
    /// their value and the email as their label, so match on the label.
    /// </summary>
    public async Task QueueShareWithAsync(string email)
    {
        await Modal.Locator("select.form-select")
            .SelectOptionAsync(new[] { new SelectOptionValue { Label = email } });
    }

    /// <summary>
    /// Writes the queued changes. Apply leaves the dialog open and swaps the
    /// "(not shared yet)" marker for the persisted rows, so wait for that
    /// marker to clear rather than for the dialog to close.
    /// </summary>
    public async Task ApplyAsync()
    {
        await Modal.GetByRole(AriaRole.Button, new() { Name = "Apply" }).ClickAsync();
        await Modal.GetByText("(not shared yet)").First
            .WaitForAsync(new() { State = WaitForSelectorState.Detached, Timeout = 30_000 });
    }

    /// <summary>The emails in the "Shared with" list, without their row buttons.</summary>
    public async Task<string[]> GranteeEmailsAsync()
    {
        var emails = new List<string>();
        var cells = GranteeRows.Locator("td:first-child");
        var count = await cells.CountAsync();
        for (var i = 0; i < count; i++)
        {
            var text = (await cells.Nth(i).InnerTextAsync()).Trim();
            if (text.Length > 0)
            {
                emails.Add(text);
            }
        }
        return emails.ToArray();
    }
}