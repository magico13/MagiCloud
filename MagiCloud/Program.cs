using Blazorise;
using Blazorise.Bootstrap5;
using Blazorise.Icons.FontAwesome;
using MagiCloud.Areas.Identity;
using MagiCloud.Configuration;
using MagiCloud.DataManager;
using MagiCloud.Db;
using MagiCloud.Middleware;
using MagiCloud.Services;
using MagiCloud.Services.ChatServices;
using MagiCloud.Storage;
using MagiCommon;
using MagiCommon.Interfaces;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.UI.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using OpenAI;
using OpenAI.Responses;
using System.ClientModel;
using System.ClientModel.Primitives;
using System.Collections.Generic;
using System.Threading.Tasks;
using Serilog;
using Serilog.Events;
using System;
using System.IO;

var builder = WebApplication.CreateBuilder(args);

// Add services to the container.

// Set up configuration first
builder.Services.Configure<AssistantSettings>(builder.Configuration.GetSection(nameof(AssistantSettings)));
builder.Services.Configure<GeneralSettings>(builder.Configuration.GetSection(nameof(GeneralSettings)));
builder.Services.Configure<StorageSettings>(builder.Configuration.GetSection(nameof(StorageSettings)));
builder.Services.Configure<ExtractionSettings>(builder.Configuration.GetSection(nameof(ExtractionSettings)));

var assistantSettings = builder.Configuration.GetSection(nameof(AssistantSettings)).Get<AssistantSettings>() ?? new();
var generalSettings = builder.Configuration.GetSection(nameof(GeneralSettings)).Get<GeneralSettings>() ?? new();
var storageSettings = builder.Configuration.GetSection(nameof(StorageSettings)).Get<StorageSettings>() ?? new();

Log.Logger = new LoggerConfiguration()
    .Enrich.FromLogContext()
    .WriteTo.Console()
    .WriteTo.Debug()
    .MinimumLevel.Override("Microsoft", LogEventLevel.Warning)
    .MinimumLevel.Override("Microsoft.Hosting.Lifetime", LogEventLevel.Information)
    .CreateLogger();

builder.Host.UseSerilog(Log.Logger);

// Persist DataProtection keys so container restarts don't invalidate
// existing login cookies. Falls back to the default in-memory-ephemeral
// location when the data directory is not writable.
var dataProtectionPath = Path.Combine(AppContext.BaseDirectory, "data", "dataprotection-keys");
try
{
    Directory.CreateDirectory(dataProtectionPath);
    builder.Services.AddDataProtection()
        .PersistKeysToFileSystem(new DirectoryInfo(dataProtectionPath))
        .SetApplicationName("MagiCloud");
}
catch (Exception ex)
{
    Log.Logger.Warning(ex, "Could not configure persistent DataProtection keys; using defaults");
}

// IdentityServer/Auth setup
var connectionString = builder.Configuration.GetConnectionString("DefaultConnection");
builder.Services.AddDbContext<ApplicationDbContext>(options =>
    options.UseSqlite(connectionString));
builder.Services.AddDatabaseDeveloperPageExceptionFilter();
builder.Services.AddDefaultIdentity<IdentityUser>(options =>
    {
        options.SignIn.RequireConfirmedAccount = true;
        options.SignIn.RequireConfirmedEmail = true;
    })
    .AddEntityFrameworkStores<ApplicationDbContext>();

builder.Services.AddScoped<AuthenticationStateProvider, RevalidatingIdentityAuthenticationStateProvider<IdentityUser>>();

// Other setup
builder.Services
    .AddBlazorise(options =>
    {
        options.Immediate = true;
        options.ProductToken = generalSettings.BlazoriseProductToken;
    })
    .AddBootstrap5Providers()
    .AddFontAwesomeIcons();

builder.Services.AddControllersWithViews();
builder.Services.AddRazorPages();
builder.Services.AddServerSideBlazor();

builder.Services.AddDbContextFactory<StorageDbContext>(
    options => options.UseSqlite(storageSettings.ConnectionString),
    ServiceLifetime.Singleton);
builder.Services.AddSingleton<IStorageFileRepository, StorageFileRepository>();
builder.Services.AddSingleton<IStorageFolderRepository, StorageFolderRepository>();
builder.Services.AddSingleton<IShareRepository, ShareRepository>();
builder.Services.AddSingleton<EncryptionKeyRing>();
builder.Services.AddSingleton<ReencryptService>();
builder.Services.AddSingleton<AppSettingsService>();
builder.Services.AddSingleton<StorageManager>();
builder.Services.AddScoped<ShareService>();
builder.Services.AddSingleton<IDataManager, FileSystemDataManager>();
builder.Services.AddSingleton<IHashService, HashService>();
builder.Services.AddSingleton<FileStorageService>();
builder.Services.AddHttpClient();

builder.Services.AddSingleton<IMessageQueueService<string>, InMemoryMessageQueueService<string>>();

if (!string.IsNullOrWhiteSpace(generalSettings.SendGridKey))
{
    builder.Services.AddSingleton<IEmailSender, SendGridEmailService>();
}

if (!string.IsNullOrWhiteSpace(assistantSettings.OpenAIKey)
    || !string.IsNullOrWhiteSpace(assistantSettings.ApiBaseUrl))
{
    builder.Services.AddSingleton<ResponsesClient>(sp =>
    {
        var settings = sp.GetRequiredService<IOptions<AssistantSettings>>().Value;
        var options = new ResponsesClientOptions
        {
            Endpoint = new Uri(settings.ApiBaseUrl),
        };
        // Local servers reject any Authorization header, so only send a key
        // when talking to the real OpenAI API.
        if (string.Equals(settings.ApiBaseUrl, "https://api.openai.com/v1/", StringComparison.OrdinalIgnoreCase))
        {
            return new ResponsesClient(
                new ApiKeyCredential(string.IsNullOrWhiteSpace(settings.OpenAIKey) ? "local" : settings.OpenAIKey),
                options);
        }
        return new ResponsesClient(new NoAuthenticationPolicy(), options);
    });
    builder.Services.AddScoped<IChatCompletionService, ChatGPTCompletionService>();
}

// The theme toggle is part of the main layout, so it has to be registered
// whether or not an assistant is configured.
builder.Services.AddScoped<ThemeService>();

// Add text extraction abilities
builder.Services.AddSingleton<ExtractionHelper>();

builder.Services.AddSingleton<TextExtractionQueueWrapper>();
builder.Services.AddSingleton<TextExtractionQueueStatusService>();
builder.Services.AddHostedService<TextExtractionQueueBackgroundService>();

// Scoped, not singleton: the handler resolves ShareService, which is scoped.
builder.Services.AddScoped<ChatAssistantCommandHandler>();


var app = builder.Build();

// Ensure the directories for the SQLite databases exist; otherwise the
// first migration fails with "unable to open database file" on a fresh clone.
EnsureSqliteDirectoryExists(connectionString);
EnsureSqliteDirectoryExists(storageSettings.ConnectionString);

static void EnsureSqliteDirectoryExists(string? connectionString)
{
    if (string.IsNullOrWhiteSpace(connectionString))
    {
        return;
    }
    var parts = connectionString.Split("Data Source=", StringSplitOptions.None);
    if (parts.Length < 2)
    {
        return;
    }
    var directory = Path.GetDirectoryName(parts[1]);
    if (!string.IsNullOrWhiteSpace(directory))
    {
        Directory.CreateDirectory(directory);
    }
}

// Run migration for the identity database
// TODO: Not recommended way of doing this, but for our purposes is fine for now
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
    db.Database.Migrate();

    var storageFactory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<StorageDbContext>>();
    await using var storageDb = await storageFactory.CreateDbContextAsync();
    await StorageSchemaInitializer.EnsureCreatedAsync(storageDb);

    await scope.ServiceProvider.GetRequiredService<EncryptionKeyRing>().ReloadAsync();

    scope.ServiceProvider.GetRequiredService<IDataManager>().SweepStaleTempFiles();
}


// Configure the HTTP request pipeline.
if (app.Environment.IsDevelopment())
{
    app.UseMigrationsEndPoint();
}
else
{
    app.UseExceptionHandler("/Error");
    // The default HSTS value is 30 days. You may want to change this for production scenarios, see https://aka.ms/aspnetcore-hsts.
    //app.UseHsts();
}

//app.UseHttpsRedirection();

app.UseStaticFiles();

app.UseMiddleware<RegistrationGateMiddleware>();

app.UseRouting();

app.UseAuthentication();
app.UseAuthorization();

app.MapControllers();
app.MapBlazorHub();
app.MapRazorPages();
app.MapFallbackToPage("/_Host");



await app.RunAsync();

/// <summary>
/// Sends no Authorization header. Local OpenAI-compatible servers reject
/// any bearer token, so non-OpenAI endpoints use this instead of a key.
/// </summary>
public sealed class NoAuthenticationPolicy : AuthenticationPolicy
{
    public override void Process(
        PipelineMessage message,
        IReadOnlyList<PipelinePolicy> pipeline,
        int index)
    {
        pipeline[index + 1].Process(message, pipeline, index + 1);
    }

    public override async ValueTask ProcessAsync(
        PipelineMessage message,
        IReadOnlyList<PipelinePolicy> pipeline,
        int index)
    {
        await pipeline[index + 1].ProcessAsync(message, pipeline, index + 1).ConfigureAwait(false);
    }
}