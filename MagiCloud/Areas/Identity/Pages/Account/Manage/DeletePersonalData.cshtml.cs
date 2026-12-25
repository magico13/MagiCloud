// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
#nullable disable

using MagiCloud.DataManager;
using MagiCloud.Storage;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using System.Threading.Tasks;

namespace MagiCloud.Areas.Identity.Pages.Account.Manage;

public class DeletePersonalDataModel : PageModel
{
    private readonly UserManager<IdentityUser> _userManager;
    private readonly SignInManager<IdentityUser> _signInManager;
    private readonly ILogger<DeletePersonalDataModel> _logger;
    private readonly IDbContextFactory<StorageDbContext> _storageDbFactory;
    private readonly IDataManager _dataManager;

    public DeletePersonalDataModel(
        UserManager<IdentityUser> userManager,
        SignInManager<IdentityUser> signInManager,
        ILogger<DeletePersonalDataModel> logger,
        IDbContextFactory<StorageDbContext> storageDbFactory,
        IDataManager dataManager)
    {
        _userManager = userManager;
        _signInManager = signInManager;
        _logger = logger;
        _storageDbFactory = storageDbFactory;
        _dataManager = dataManager;
    }

    /// <summary>
    ///     This API supports the ASP.NET Core Identity default UI infrastructure and is not intended to be used
    ///     directly from your code. This API may change or be removed in future releases.
    /// </summary>
    [BindProperty]
    public InputModel Input { get; set; }

    /// <summary>
    ///     This API supports the ASP.NET Core Identity default UI infrastructure and is not intended to be used
    ///     directly from your code. This API may change or be removed in future releases.
    /// </summary>
    public string StatusMessage { get; set; }

    /// <summary>
    ///     This API supports the ASP.NET Core Identity default UI infrastructure and is not intended to be used
    ///     directly from your code. This API may change or be removed in future releases.
    /// </summary>
    public bool HasExternalLogins { get; set; }

    /// <summary>
    ///     This API supports the ASP.NET Core Identity default UI infrastructure and is not intended to be used
    ///     directly from your code. This API may change or be removed in future releases.
    /// </summary>
    public bool RequirePassword { get; set; }

    public class InputModel
    {
        [DataType(DataType.Password)]
        [Display(Name = "Current password")]
        public string Password { get; set; }
    }

    public async Task<IActionResult> OnGetAsync()
    {
        var user = await _userManager.GetUserAsync(User);
        if (user == null)
        {
            return NotFound($"Unable to load user with ID '{_userManager.GetUserId(User)}'.");
        }

        HasExternalLogins = (await _signInManager.GetExternalAuthenticationSchemesAsync()).Any();

        // If the user currently has a password set, then we require the user to confirm
        // it before we can delete the account.
        RequirePassword = await _userManager.HasPasswordAsync(user);

        return Page();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        var user = await _userManager.GetUserAsync(User);
        if (user == null)
        {
            return NotFound($"Unable to load user with ID '{_userManager.GetUserId(User)}'.");
        }

        HasExternalLogins = (await _signInManager.GetExternalAuthenticationSchemesAsync()).Any();

        // If the user currently has a password set, then we require the user to confirm
        // it before we can delete the account.
        RequirePassword = await _userManager.HasPasswordAsync(user);
        if (RequirePassword)
        {
            if (!await _userManager.CheckPasswordAsync(user, Input.Password))
            {
                StatusMessage = "Incorrect password.";
                return Page();
            }
        }

        await DeleteUserStorageAsync(user.Id);

        var result = await _userManager.DeleteAsync(user);
        var userId = await _userManager.GetUserIdAsync(user);
        if (result.Succeeded)
        {
            await _signInManager.SignOutAsync();

            _logger.LogInformation("User with ID '{UserId}' deleted themselves.", userId);
            return Redirect("~/");
        }

        StatusMessage = "Unexpected error occurred deleting user.";
        return Page();
    }

    private async Task DeleteUserStorageAsync(string userId)
    {
        await using var db = await _storageDbFactory.CreateDbContextAsync();
        var fileIds = await db.Files
            .Where(f => f.UserId == userId)
            .Select(f => f.Id)
            .ToListAsync();

        foreach (var id in fileIds)
        {
            _dataManager.DeleteFile(id);
        }

        db.Files.RemoveRange(db.Files.Where(f => f.UserId == userId));
        db.Folders.RemoveRange(db.Folders.Where(f => f.UserId == userId));
        await db.SaveChangesAsync();
        _logger.LogInformation("Deleted {FileCount} stored files and folders for user '{UserId}'.", fileIds.Count, userId);
    }
}
