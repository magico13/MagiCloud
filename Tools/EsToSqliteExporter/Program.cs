using EsToSqliteExporter;
using MagiCloud.Configuration;
using MagiCloud.Storage;
using MagiCommon.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Nest;
using System.Security.Cryptography.X509Certificates;

// One-time migration: copy every document from the Elasticsearch indices
// into the SQLite storage database. Run once, before switching the app over
// to the SQLite repositories. Requires the ElasticSettings section
// (Url/ApiKey/ApiKeyId) and a StorageSettings:ConnectionString.
//
//   dotnet run --project Tools/EsToSqliteExporter

var configuration = new ConfigurationBuilder()
    .AddJsonFile("appsettings.json", optional: false)
    .AddEnvironmentVariables()
    .Build();

var elastic = configuration.GetSection(nameof(ElasticSettings)).Get<ElasticSettings>() ?? new();
var storage = configuration.GetSection(nameof(StorageSettings)).Get<StorageSettings>() ?? new();

if (string.IsNullOrWhiteSpace(elastic.Url) || !Uri.TryCreate(elastic.Url, UriKind.Absolute, out var url))
{
    Console.Error.WriteLine("ElasticSettings:Url is not configured with a valid absolute URI.");
    return 1;
}

var connectionSettings = new ConnectionSettings(url)
    .DefaultMappingFor<ElasticFileInfo>(i => i.IndexName("magicloud_files").IdProperty(p => p.Id))
    .DefaultMappingFor<ElasticFolder>(i => i.IndexName("magicloud_folders").IdProperty(p => p.Id))
    .RequestTimeout(TimeSpan.FromMinutes(2));
if (!string.IsNullOrWhiteSpace(elastic.ApiKey))
{
    connectionSettings.ApiKeyAuthentication(elastic.ApiKeyId, elastic.ApiKey);
}
else if (!string.IsNullOrWhiteSpace(elastic.Username))
{
    connectionSettings.BasicAuthentication(elastic.Username, elastic.Password);
}
if (!string.IsNullOrWhiteSpace(elastic.CaCertificatePath) && File.Exists(elastic.CaCertificatePath))
{
    var trustAnchors = new X509Certificate2Collection();
    trustAnchors.ImportFromPem(File.ReadAllText(elastic.CaCertificatePath));
    connectionSettings.ServerCertificateValidationCallback((_, cert, chain, _) =>
    {
        chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        chain.ChainPolicy.CustomTrustStore.AddRange(trustAnchors);
        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        return chain.Build(X509CertificateLoader.LoadCertificate(cert.GetRawCertData()));
    });
}
var client = new ElasticClient(connectionSettings);

var options = new DbContextOptionsBuilder<StorageDbContext>()
    .UseSqlite(storage.ConnectionString)
    .Options;
await using var db = new StorageDbContext(options);
await StorageSchemaInitializer.EnsureCreatedAsync(db);

async Task<int> ExportAsync<T>(string index) where T : ElasticObject, new()
{
    var count = 0;
    var search = await client.SearchAsync<T>(s => s
        .Index(index)
        .Size(1000)
        .Scroll("5m")
        .Query(q => q.MatchAll()));
    if (!search.IsValid)
    {
        Console.Error.WriteLine($"Failed to search {index}: {search.ServerError}");
        return -1;
    }
    var scrollId = search.ScrollId;
    while (search.Hits.Count > 0)
    {
        foreach (var hit in search.Hits)
        {
            hit.Source.Id = hit.Id;
            db.Set<T>().Add(hit.Source);
            count++;
        }
        await db.SaveChangesAsync();
        search = await client.ScrollAsync<T>("5m", scrollId);
        if (!search.IsValid)
        {
            break;
        }
        scrollId = search.ScrollId;
    }
    if (!string.IsNullOrWhiteSpace(scrollId))
    {
        await client.ClearScrollAsync(new ClearScrollRequest(scrollId));
    }
    return count;
}

var fileCount = await ExportAsync<ElasticFileInfo>("magicloud_files");
var folderCount = await ExportAsync<ElasticFolder>("magicloud_folders");
Console.WriteLine($"Exported {fileCount} files and {folderCount} folders to {storage.ConnectionString}.");
return fileCount < 0 || folderCount < 0 ? 1 : 0;