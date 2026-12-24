using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using System.Linq;
using System.Threading.Tasks;

namespace MagiCloud.Storage;

/// <summary>
/// Reads and writes runtime-editable application settings (currently
/// just whether new account registration is open). Values are stored
/// as strings in the AppSettings table; a missing key means the
/// default, so no row needs to be seeded at startup.
/// </summary>
public class AppSettingsService(
    IDbContextFactory<StorageDbContext> dbFactory,
    ILogger<AppSettingsService> logger)
{
    public const string RegistrationEnabledKey = "RegistrationEnabled";

    public async Task<bool> IsRegistrationEnabledAsync()
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        var value = await db.AppSettings
            .Where(s => s.Key == RegistrationEnabledKey)
            .Select(s => s.Value)
            .FirstOrDefaultAsync();
        // Default to enabled until an admin explicitly turns it off.
        return !string.Equals(value, "false", System.StringComparison.OrdinalIgnoreCase);
    }

    public async Task SetRegistrationEnabledAsync(bool enabled)
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        var setting = await db.AppSettings
            .FirstOrDefaultAsync(s => s.Key == RegistrationEnabledKey);
        if (setting is null)
        {
            setting = new AppSetting { Key = RegistrationEnabledKey };
            db.AppSettings.Add(setting);
        }
        setting.Value = enabled ? "true" : "false";
        await db.SaveChangesAsync();
        logger.LogInformation("Registration {State}", enabled ? "enabled" : "disabled");
    }
}
