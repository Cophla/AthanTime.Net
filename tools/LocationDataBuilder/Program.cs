using LocationDataBuilder;
using Serilog;

using var logger = new LoggerConfiguration()
    .MinimumLevel.Information()
    .WriteTo.Console()
    .CreateLogger();

var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
var cache = Path.Combine(root, ".location-cache");
var output = Path.Combine(root, "AthanTime.Net", "Data", "locations.json.br");
var database = Path.ChangeExtension(Path.ChangeExtension(output, null), ".db");
if (args.Contains("--database-only", StringComparer.OrdinalIgnoreCase))
{
    LocationDatabase.Build(output, database);
    logger.Information("Rebuilt offline SQLite database {Database} and its versioned ZIP", database);
    return;
}

using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(20) };
await new GeoNamesCatalogBuilder(http, logger).BuildAsync(cache, output, database);
