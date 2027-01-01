using System.Diagnostics;
using System.Net.Sockets;

namespace MagiCloud.Tests.E2E.Fixtures;

/// <summary>
/// Runs the real MagiCloud app as a child process against throwaway SQLite
/// databases in a temp directory, so the tests exercise the same code path
/// production does rather than an in-memory host.
/// </summary>
public sealed class MagiCloudServer : IAsyncDisposable
{
    private Process? _process;
    private string _dataDirectory = string.Empty;
    private readonly System.Text.StringBuilder _output = new();
    private readonly object _outputLock = new();
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(30) };

    public string BaseUrl { get; private set; } = string.Empty;

    /// <summary>The app process id, so a diagnostic can inspect it (cwd, open files).</summary>
    public int ProcessId => _process?.Id ?? 0;

    /// <summary>The app's log so far, for test diagnostics.</summary>
    public string Log
    {
        get
        {
            lock (_outputLock)
            {
                return _output.ToString();
            }
        }
    }

    /// <summary>
    /// Appends one line of app output. stdout and stderr are drained on separate
    /// threads, and a StringBuilder is not safe to append from both — a line
    /// lost here is a clue lost in the log a failure is diagnosed from.
    /// </summary>
    private void AppendLine(string? line)
    {
        if (line is null)
        {
            return;
        }
        lock (_outputLock)
        {
            _output.AppendLine(line);
        }
    }

    /// <summary>The last <paramref name="lines"/> lines of the app's log.</summary>
    public string LogTail(int lines)
    {
        var all = Log.Split('\n');
        return string.Join('\n', all.Skip(Math.Max(0, all.Length - lines)));
    }

    /// <summary>
    /// Starts the app and waits until it answers the health endpoint.
    /// </summary>
    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        var repoRoot = FindRepoRoot();
        var projectDirectory = Path.Combine(repoRoot, "MagiCloud");
        _dataDirectory = Path.Combine(Path.GetTempPath(), "magicloud-e2e-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(_dataDirectory, "data"));
        Directory.CreateDirectory(Path.Combine(_dataDirectory, "identity"));

        // A free port rather than a fixed one: appsettings.Production.json pins
        // Kestrel to 8001, so the env override below has to name the endpoint
        // explicitly, and a fixed port would clash with a developer's running
        // instance or a parallel test run.
        var port = GetFreePort();
        BaseUrl = $"http://127.0.0.1:{port}";

        var startInfo = new ProcessStartInfo
        {
            FileName = "dotnet",
            // Run from the temp directory so the app's relative "data" folder
            // (where blobs are stored) lands in the throwaway directory rather
            // than the repository's working copy.
            WorkingDirectory = _dataDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        // Run the built app directly rather than `dotnet run`: the app is a
        // black box here, and `dotnet run` would rebuild it — possibly racing
        // with the build that produced this test assembly.
        startInfo.ArgumentList.Add(GetAppAssemblyPath(projectDirectory));
        // Content root stays on the project so appsettings and wwwroot resolve.
        startInfo.ArgumentList.Add("--contentRoot");
        startInfo.ArgumentList.Add(projectDirectory);

        // Development, not Production: outside Development the app does not
        // serve static web assets, so _framework/blazor.server.js and the
        // Blazorise CSS 404 and no page is interactive at all. The code under
        // test — upload, encryption, sharing — is the same either way.
        startInfo.Environment["ASPNETCORE_ENVIRONMENT"] = "Development";
        startInfo.Environment["ASPNETCORE_URLS"] = BaseUrl;
        // A Kestrel endpoint from configuration wins over ASPNETCORE_URLS, so
        // name the endpoint explicitly rather than trusting which appsettings
        // file the environment happened to load.
        startInfo.Environment["Kestrel__Endpoints__Http__Url"] = BaseUrl;
        startInfo.Environment["ConnectionStrings__DefaultConnection"] =
            $"Data Source={Path.Combine(_dataDirectory, "identity", "identity.db")}";
        startInfo.Environment["StorageSettings__ConnectionString"] =
            $"Data Source={Path.Combine(_dataDirectory, "data", "storage.db")}";
        // No email sender: the Identity UI then shows the confirmation link on
        // screen instead of trying to deliver it. No assistant key either, so
        // the chat pages are not part of these tests.
        startInfo.Environment["GeneralSettings__SendGridKey"] = string.Empty;
        startInfo.Environment["AssistantSettings__ApiBaseUrl"] = string.Empty;
        startInfo.Environment["AssistantSettings__OpenAIKey"] = string.Empty;
        // Extraction is not running in these tests; point it at a dead port so
        // the queue gives up quickly instead of hanging on a real request.
        startInfo.Environment["ExtractionSettings__GogglesAPIEndpoints__0"] = "http://127.0.0.1:1";
        // Keep the app's own data directory out of the repo working copy.
        startInfo.Environment["DOTNET_CLI_HOME"] = _dataDirectory;

        _process = new Process { StartInfo = startInfo };
        // Buffer the app's log so a startup failure can be reported instead of
        // silently swallowed by the test runner.
        _process.OutputDataReceived += (_, e) =>
        {
            AppendLine(e.Data);
        };
        _process.ErrorDataReceived += (_, e) => AppendLine(e.Data);
        if (!_process.Start())
        {
            throw new InvalidOperationException("Could not start the MagiCloud process.");
        }
        _process.BeginOutputReadLine();
        _process.BeginErrorReadLine();

        await WaitForHealthyAsync(cancellationToken);
    }

    /// <summary>
    /// Registers a user and confirms their email. Without a SendGrid key the
    /// Identity UI prints the confirmation link instead of emailing it, so this
    /// walks that link rather than reading mail.
    /// </summary>
    public async Task<E2EUser> RegisterUserAsync(string email, string password)
    {
        using var handler = new HttpClientHandler
        {
            AllowAutoRedirect = false,
            UseCookies = true,
            CookieContainer = new System.Net.CookieContainer(),
        };
        using var client = new HttpClient(handler) { BaseAddress = new Uri(BaseUrl) };

        var registerPage = await client.GetStringAsync("/Identity/Account/Register");
        var token = ReadAntiForgeryToken(registerPage);

        var form = new FormUrlEncodedContent(new[]
        {
            new KeyValuePair<string, string>("Input.Email", email),
            new KeyValuePair<string, string>("Input.Password", password),
            new KeyValuePair<string, string>("Input.ConfirmPassword", password),
            new KeyValuePair<string, string>("InputRememberMe", "false"),
            new KeyValuePair<string, string>("__RequestVerificationToken", token),
        });
        var registerResponse = await client.PostAsync("/Identity/Account/Register", form);
        var location = registerResponse.Headers.Location?.ToString()
            ?? throw new InvalidOperationException(
                $"Registration did not redirect for {email}: {(int)registerResponse.StatusCode}.");

        // The confirmation link is only on screen when no email sender is
        // configured; follow it so the account can sign in.
        var confirmationPage = await client.GetStringAsync(location);
        var confirmationLink = ExtractConfirmationLink(confirmationPage)
            ?? throw new InvalidOperationException(
                $"No on-screen confirmation link for {email}. Is a SendGrid key configured?");
        await client.GetStringAsync(confirmationLink);

        return new E2EUser(email, password);
    }

    /// <summary>
    /// Binds an ephemeral port, closes it, and returns the number. The short
    /// window before the app binds it is acceptable on a dev machine or a CI
    /// runner; the app's startup failure would surface immediately either way.
    /// </summary>
    private static int GetFreePort()
    {
        var listener = new TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            return ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        }
        finally
        {
            listener.Stop();
        }
    }

    private async Task WaitForHealthyAsync(CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow.AddSeconds(90);
        while (DateTime.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_process is { HasExited: true })
            {
                throw new InvalidOperationException(
                    $"The MagiCloud process exited during startup.{Environment.NewLine}{_output}");
            }
            try
            {
                var response = await _http.GetStringAsync($"{BaseUrl}/api/", cancellationToken);
                if (response.Contains("operational", StringComparison.Ordinal))
                {
                    return;
                }
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                // Not up yet; keep waiting.
            }
            await Task.Delay(500, cancellationToken);
        }
        throw new TimeoutException(
            $"The MagiCloud app never became healthy.{Environment.NewLine}{_output}");
    }

    private static string ReadAntiForgeryToken(string html)
    {
        // Regex contains a quote adjacent to the closing delimiter, so use a plain escaped string.
        var match = System.Text.RegularExpressions.Regex.Match(
            html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"");
        return match.Success
            ? match.Groups[1].Value
            : throw new InvalidOperationException("No anti-forgery token on the page.");
    }

    private static string? ExtractConfirmationLink(string html)
    {
        var match = System.Text.RegularExpressions.Regex.Match(
            html, "href=\"([^\"]*ConfirmEmail[^\"]*)\"");
        if (!match.Success)
        {
            return null;
        }
        // The link is HTML-escaped, so its query separators are "&amp;" until
        // decoded; requesting it verbatim makes the callback fail to parse.
        return System.Net.WebUtility.HtmlDecode(match.Groups[1].Value);
    }

    /// <summary>
    /// Locates the app assembly the tests drive. The end-to-end project has no
    /// project reference on purpose — the app is exercised as a black box — so
    /// the path is resolved from the repository layout and the build is a
    /// prerequisite, which is what makes the tests a check on the real build.
    /// </summary>
    private static string GetAppAssemblyPath(string projectDirectory)
    {
        var path = Path.Combine(projectDirectory, "bin", "Debug", "net10.0", "MagiCloud.dll");
        return File.Exists(path)
            ? path
            : throw new InvalidOperationException(
                $"MagiCloud.dll was not found at {path}. Build the MagiCloud project before running the end-to-end tests.");
    }

    private static string FindRepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "MagiCloud.slnx")))
        {
            directory = directory.Parent;
        }
        return directory?.FullName
            ?? throw new InvalidOperationException("Could not locate the repository root from the test assembly.");
    }

    public async ValueTask DisposeAsync()
    {
        _http.Dispose();
        if (_process is { HasExited: false })
        {
            try
            {
                _process.Kill(entireProcessTree: true);
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                await _process.WaitForExitAsync(timeout.Token);
            }
            catch (InvalidOperationException)
            {
                // Already gone.
            }
        }
        _process?.Dispose();
        // The log is only useful alongside the databases and blobs it describes,
        // so it lands in the same directory that is kept or deleted as a unit.
        if (Directory.Exists(_dataDirectory))
        {
            try
            {
                File.WriteAllText(Path.Combine(_dataDirectory, "app.log"), Log);
            }
            catch (IOException)
            {
                // Losing the log should not fail an otherwise clean run.
            }
        }
        // Kept when asked for, so a failed run can be inspected after the fact.
        if (Directory.Exists(_dataDirectory) && Environment.GetEnvironmentVariable("MAGICLOUD_E2E_KEEP_DATA") != "1")
        {
            try
            {
                Directory.Delete(_dataDirectory, recursive: true);
            }
            catch (IOException)
            {
                // A lingering file handle should not fail the test run.
            }
        }
    }
}

/// <summary>Accounts created for a test run, with the password they were registered with.</summary>
public sealed record E2EUser(string Email, string Password);