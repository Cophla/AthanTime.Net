using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;
using AthanTime.Net.Services;
using LocationDataBuilder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Serilog;

namespace AthanTime.Tests;

/// <summary>Checks the versioned catalog archive and real incremental MSBuild extraction without native installers.</summary>
public sealed class LocationCatalogBuildTests
{
    [Fact]
    public async Task InjectedGeoNamesTransportBuildsAnOfflineSqliteCatalogAndReusesItsCache()
    {
        var directory = Directory.CreateTempSubdirectory("athan-geonames-fixture-");
        try
        {
            var country = new string[17];
            country[0] = "LB"; country[4] = "Lebanon"; country[16] = "272103";
            var city = new string[18];
            city[0] = "276781"; city[1] = "Beirut"; city[4] = "33.9"; city[5] = "35.5";
            city[8] = "LB"; city[14] = "360000"; city[17] = "Asia/Beirut";
            var downloads = new GeoNamesFixture(new Dictionary<string, byte[]>
            {
                ["cities500.zip"] = _zipEntry("cities500.txt", string.Join('\t', city)),
                ["alternateNamesV2.zip"] = _zipEntry("alternateNamesV2.txt", "1\t276781\tfr\tBeyrouth\t1"),
                ["countryInfo.txt"] = Encoding.UTF8.GetBytes(string.Join('\t', country))
            });
            using var client = new HttpClient(downloads);
            using var logger = new LoggerConfiguration().CreateLogger();
            var builder = new GeoNamesCatalogBuilder(client, logger);
            var cache = Path.Combine(directory.FullName, "cache");
            var archive = Path.Combine(directory.FullName, "locations.json.br");
            var database = Path.Combine(directory.FullName, "locations.db");
            await builder.BuildAsync(cache, archive, database);

            Assert.Equal(new[] { "cities500.zip", "alternateNamesV2.zip", "countryInfo.txt" }, downloads.Requests);
            Assert.True(File.Exists(archive));
            Assert.True(File.Exists(database + ".zip"));
            var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
                { ["Application:LocationDatabasePath"] = database }).Build();
            var catalog = new LocationRepository(config, NullLogger<LocationRepository>.Instance);
            Assert.Equal(1, catalog.Count);
            Assert.Equal("Beyrouth", Assert.Single(catalog.Search("Beyrouth", "fr")).Name("fr"));

            downloads.Requests.Clear();
            await builder.BuildAsync(cache, archive, database);
            Assert.Empty(downloads.Requests);
        }
        finally { directory.Delete(recursive: true); }
    }

    private static byte[] _zipEntry(string name, string text)
    {
        using var output = new MemoryStream();
        using (var archive = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        using (var entry = archive.CreateEntry(name).Open())
            entry.Write(Encoding.UTF8.GetBytes(text));
        return output.ToArray();
    }

    private sealed class GeoNamesFixture(IReadOnlyDictionary<string, byte[]> files) : HttpMessageHandler
    {
        public List<string> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var file = Path.GetFileName(request.RequestUri!.AbsolutePath);
            Requests.Add(file);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(files[file]) });
        }
    }

    [Fact]
    public void ArchiveContainsExactlyThePublishedDatabase()
    {
        using var archive = ZipFile.OpenRead(Path.Combine(AppContext.BaseDirectory, "ReferenceData", "locations.db.zip"));
        var entry = Assert.Single(archive.Entries);
        Assert.Equal("locations.db", entry.FullName);
        Assert.Equal(2000, entry.LastWriteTime.Year);
        using var compressed = entry.Open();
        using var published = File.OpenRead(Path.Combine(AppContext.BaseDirectory, "Data", "locations.db"));
        Assert.Equal(published.Length, entry.Length);
        Assert.Equal(SHA256.HashData(published), SHA256.HashData(compressed));
        Assert.False(File.Exists(Path.Combine(AppContext.BaseDirectory, "Data", "locations.db.zip")));
    }

    [Fact]
    public async Task ExtractionIsIncrementalAndRecoversChangedArchivesOrMissingOutputs()
    {
        var directory = Directory.CreateTempSubdirectory("athan-catalog-build-");
        try
        {
            var source = Path.Combine(directory.FullName, "catalog.zip");
            var project = _fixture(directory.FullName, source);
            var output = Path.Combine(directory.FullName, "obj", "location-catalog", "locations.db");
            _archive(source, "locations.db", "first");
            File.SetLastWriteTimeUtc(source, new DateTime(2010, 1, 1));
            var built = await _run(project);
            Assert.Equal(0, built.ExitCode);
            Assert.Equal("first", File.ReadAllText(output));
            Assert.Equal("Data/locations.db", File.ReadAllText(Path.Combine(directory.FullName, "mapping.txt")).Trim());
            // Fixed relative dates prove skipping without timing thresholds or sleeps.
            var marker = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            File.SetLastWriteTimeUtc(output, marker);
            Assert.Equal(0, (await _run(project)).ExitCode);
            Assert.Equal(marker, File.GetLastWriteTimeUtc(output));
            _archive(source, "locations.db", "other"); // Same entry length and ZIP-entry timestamp.
            File.SetLastWriteTimeUtc(source, new DateTime(2021, 1, 1));
            Assert.Equal(0, (await _run(project)).ExitCode);
            Assert.Equal("other", File.ReadAllText(output));
            File.Delete(output);
            Assert.Equal(0, (await _run(project)).ExitCode);
            Assert.Equal("other", File.ReadAllText(output));
        }
        finally { directory.Delete(recursive: true); }
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("corrupt")]
    [InlineData("wrong-entry")]
    public async Task InvalidArchiveFailsVisiblyInsteadOfCreatingAnEmptyCatalog(string kind)
    {
        var directory = Directory.CreateTempSubdirectory("athan-invalid-catalog-");
        try
        {
            var source = Path.Combine(directory.FullName, "catalog.zip");
            if (kind == "corrupt") File.WriteAllText(source, "not a ZIP");
            if (kind == "wrong-entry") _archive(source, "other.db", "wrong");
            var result = await _run(_fixture(directory.FullName, source));
            Assert.NotEqual(0, result.ExitCode);
            if (kind == "missing") Assert.Contains("Missing offline catalog archive", result.Output);
            if (kind == "wrong-entry") Assert.Contains("must contain locations.db", result.Output);
            Assert.False(File.Exists(Path.Combine(directory.FullName, "obj", "location-catalog", "locations.db")));
        }
        finally { directory.Delete(recursive: true); }
    }

    private static void _archive(string path, string name, string text)
    {
        File.Delete(path);
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        var entry = archive.CreateEntry(name);
        entry.LastWriteTime = new DateTimeOffset(2000, 1, 1, 0, 0, 0, TimeSpan.Zero);
        using var writer = new StreamWriter(entry.Open());
        writer.Write(text);
    }

    private static string _fixture(string directory, string archive)
    {
        var path = Path.Combine(directory, "catalog.proj");
        new XDocument(new XElement("Project",
            new XElement("PropertyGroup",
                new XElement("IntermediateOutputPath", Path.Combine(directory, "obj") + Path.DirectorySeparatorChar),
                new XElement("LocationCatalogArchive", archive)),
            new XElement("Import", new XAttribute("Project", Path.Combine(AppContext.BaseDirectory, "ReferenceData", "LocationCatalog.targets"))),
            new XElement("Target", new XAttribute("Name", "AssignTargetPaths"),
                new XElement("WriteLinesToFile", new XAttribute("File", Path.Combine(directory, "mapping.txt")),
                    new XAttribute("Lines", "@(Content->'%(Link)')"), new XAttribute("Overwrite", "true")))))
            .Save(path);
        return path;
    }

    private static async Task<(int ExitCode, string Output)> _run(string project)
    {
        using var process = new Process { StartInfo = new ProcessStartInfo("dotnet")
        {
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
            WorkingDirectory = Path.GetDirectoryName(project)!
        } };
        foreach (var argument in new[] { "msbuild", project, "-nologo", "-verbosity:minimal", "-target:AssignTargetPaths" })
            process.StartInfo.ArgumentList.Add(argument);
        process.StartInfo.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        process.StartInfo.Environment["DOTNET_GENERATE_ASPNET_CERTIFICATE"] = "false";
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        process.Start();
        try
        {
            var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var error = process.StandardError.ReadToEndAsync(timeout.Token);
            await process.WaitForExitAsync(timeout.Token);
            return (process.ExitCode, await output + await error);
        }
        finally { if (!process.HasExited) process.Kill(entireProcessTree: true); }
    }
}
