using MagiCloud.Storage;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using System.Threading.Tasks;

namespace MagiCloud.Middleware;

/// <summary>
/// Blocks the Identity registration page (GET and POST) when an admin
/// has disabled registration. The scaffolded Register page ships as
/// part of the Identity UI package and cannot be edited, so this
/// gate is enforced at the pipeline level instead.
/// </summary>
public class RegistrationGateMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context)
    {
        if (context.Request.Path.StartsWithSegments("/Identity/Account/Register", System.StringComparison.OrdinalIgnoreCase))
        {
            var settings = context.RequestServices.GetRequiredService<AppSettingsService>();
            if (!await settings.IsRegistrationEnabledAsync())
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                await context.Response.WriteAsync("Registration is currently disabled.");
                return;
            }
        }
        await next(context);
    }
}
