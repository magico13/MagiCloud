using System;
using System.Threading.Tasks;
using Microsoft.JSInterop;

namespace MagiCloud.Services;

public class ThemeService(IJSRuntime js)
{
    public bool IsDarkMode { get; private set; }

    public event Action? Changed;

    public async Task SetDarkModeAsync(bool darkMode)
    {
        if (IsDarkMode == darkMode)
        {
            return;
        }
        IsDarkMode = darkMode;
        try
        {
            await js.InvokeVoidAsync(
                "eval", $"document.documentElement.setAttribute('data-bs-theme', '{(darkMode ? "dark" : "light")}')");
        }
        catch (Exception)
        {
            // JS unavailable; preference just won't apply.
        }
        Changed?.Invoke();
    }

    public Task ToggleAsync() => SetDarkModeAsync(!IsDarkMode);

    public async Task RestoreAsync()
    {
        try
        {
            var stored = await js.InvokeAsync<string?>("localStorage.getItem", "magicloud-dark-mode");
            if (bool.TryParse(stored, out var darkMode) && darkMode)
            {
                await SetDarkModeAsync(true);
            }
        }
        catch (Exception)
        {
            // JS unavailable; stay in light mode.
        }
    }
}
