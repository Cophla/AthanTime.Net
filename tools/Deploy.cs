#:property TargetFramework=net11.0
#:property PublishAot=false
#:project InstallerBuilder/InstallerBuilder.csproj

using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Xml.Linq;
using InstallerBuilder;

const string _REPOSITORY = "Cophla/AthanTime.Net";
const string _SOLUTION = "AthanTime.Net.slnx";

try
{
    if (args.Length == 0 || args is ["--help"])
    {
        Console.WriteLine("""
            Run from the repository root with the .NET 11 SDK.
              dotnet run tools/Deploy.cs -- plan
              dotnet run tools/Deploy.cs -- build
              dotnet run tools/Deploy.cs -- build-target <rid>
              dotnet run tools/Deploy.cs -- collect <github-run-id>
              dotnet run tools/Deploy.cs -- release <release-notes.md>
              dotnet run tools/Deploy.cs -- prepare <release-notes.md>
              dotnet run tools/Deploy.cs -- publish <release-notes.md>
            build runs Debug and Release tests, then builds all portable ZIPs and matching native packages.
            build-target builds one RID after the separate CI test step.
            release runs build and prepare locally without GitHub.
            prepare verifies and stages release files locally without GitHub.
            publish requires a clean, approved commit already on GitHub main and an authenticated gh CLI.
            """);
        return 0;
    }

    var version = XDocument.Load("Directory.Build.props").Descendants("Version").Single().Value;
    var host = OperatingSystem.IsWindows() ? BuildHost.Windows :
        OperatingSystem.IsMacOS() ? BuildHost.MacOS : BuildHost.Linux;
    string[] runtimes = ["win-x64", "linux-x64", "linux-arm64", "osx-x64", "osx-arm64"];
    var portable = runtimes.SelectMany(rid => new[] { "portable", "portable-no-runtime" }
        .Select(format => InstallerPlan.Create(format, rid, version, host))).ToArray();
    var requiredPackages = portable.Concat(new[] { "native", "native-no-runtime" }
        .Select(format => InstallerPlan.Create(format, "win-x64", version, BuildHost.Windows))).ToArray();
    var crossPlatformPackages = requiredPackages.Concat(runtimes.Where(rid => rid != "win-x64")
        .Select(rid => InstallerPlan.Create("native", rid, version,
            rid.StartsWith("linux-", StringComparison.Ordinal) ? BuildHost.Linux : BuildHost.MacOS))).ToArray();
    var matchingPrefix = host switch { BuildHost.Windows => "win-", BuildHost.Linux => "linux-", _ => "osx-" };
    var native = runtimes.Where(rid => rid.StartsWith(matchingPrefix, StringComparison.Ordinal))
        .Select(rid => InstallerPlan.Create("native", rid, version, host)).ToList();
    if (host == BuildHost.Windows)
        native.Add(InstallerPlan.Create("native-no-runtime", "win-x64", version, host));

    switch (args)
    {
        case ["plan"]:
            foreach (var plan in portable.Concat(native)) Console.WriteLine(plan.FileName);
            break;
        case ["build"]:
            _buildAll(portable.Concat(native));
            break;
        case ["build-target", var rid] when runtimes.Contains(rid):
            _build(portable.Concat(native).Where(plan => plan.Runtime == rid));
            break;
        case ["collect", var runId] when long.TryParse(runId, out var id) && id > 0:
            _collect(runId, version, crossPlatformPackages);
            break;
        case ["release" or "prepare" or "publish", var notes]:
            var notesText = File.ReadAllText(notes);
            if (string.IsNullOrWhiteSpace(notesText)) throw new InvalidDataException("Release notes are empty.");
            if (_run("git", ["status", "--porcelain"], capture: true).Length != 0)
                throw new InvalidOperationException("A clean checkout of the approved release commit is required.");
            var commit = _run("git", ["rev-parse", "HEAD"], capture: true);
            var tree = _run("git", ["rev-parse", "HEAD^{tree}"], capture: true);
            if (args[0] != "publish")
            {
                if (args[0] == "release")
                {
                    if (host != BuildHost.Windows)
                        _checkReceipts(requiredPackages.Where(plan => plan.Runtime == "win-x64" &&
                            plan.Format is "native" or "native-no-runtime").Select(_verifyPackage), tree);
                    _buildAll(portable.Concat(native));
                }
                var candidate = _stage(requiredPackages, version, notesText, commit, tree);
                Console.WriteLine(Path.GetFullPath(candidate.Folder));
            }
            else
                _publish(crossPlatformPackages, version, notesText, commit, tree);
            break;
        default:
            throw new ArgumentException("Use --help for supported commands.");
    }
    return 0;
}
catch (Exception exception)
{
    Console.Error.WriteLine(exception.Message);
    return 1;
}

static void _buildAll(IEnumerable<InstallerPlan> plans)
{
    foreach (var configuration in new[] { "Debug", "Release" })
    {
        _run("dotnet", ["build", _SOLUTION, "-c", configuration]);
        _run("dotnet", ["test", "--solution", _SOLUTION, "-c", configuration, "--no-build"]);
    }
    _build(plans);
}

static void _build(IEnumerable<InstallerPlan> plans)
{
    var tree = _run("git", ["status", "--porcelain"], capture: true).Length == 0
        ? _run("git", ["rev-parse", "HEAD^{tree}"], capture: true) : null;
    Directory.CreateDirectory(Path.Combine("artifacts", "packages"));
    _run("dotnet", ["build", "tools/InstallerBuilder", "-c", "Release"]);
    foreach (var plan in plans)
    {
        var receipt = Path.Combine("artifacts", "packages", plan.FileName + ".build");
        File.Delete(receipt);
        _run("dotnet", ["run", "--project", "tools/InstallerBuilder", "-c", "Release", "--no-build",
            "--", "--format", plan.Format, "--rid", plan.Runtime]);
        var file = _verifyPackage(plan);
        if (tree is not null && _run("git", ["status", "--porcelain"], capture: true).Length == 0
            && tree == _run("git", ["rev-parse", "HEAD^{tree}"], capture: true))
            File.WriteAllText(receipt, $"{tree} {_sha256(file)}");
    }
}

static string _verifyPackage(InstallerPlan plan)
{
    var file = Path.Combine("artifacts", "packages", plan.FileName);
    if (new FileInfo(file).Length == 0) throw new IOException($"Empty package: {file}");
    if (plan.Format.StartsWith("portable", StringComparison.Ordinal))
    {
        using var zip = ZipFile.OpenRead(file);
        var hasRuntime = zip.Entries.Any(entry => entry.Name == "System.Private.CoreLib.dll");
        var hasGuide = zip.GetEntry("INSTALL-DOTNET-RUNTIME.txt") is not null;
        if (hasRuntime != plan.IncludesRuntime || hasGuide == plan.IncludesRuntime ||
            !zip.Entries.Any(entry => entry.Name == "AthanTime.Net.dll") || zip.GetEntry("README.txt") is null)
            throw new InvalidDataException($"Invalid portable layout: {file}");
    }
    return file;
}

static (string Folder, List<string> Packages, Dictionary<string, string> Hashes) _stage(
    IEnumerable<InstallerPlan> requiredPackages, string version, string notesText, string commit, string tree)
{
    var packages = requiredPackages.Select(_verifyPackage).ToList();
    foreach (var (rid, host) in new[] { ("linux-x64", BuildHost.Linux), ("linux-arm64", BuildHost.Linux),
        ("osx-x64", BuildHost.MacOS), ("osx-arm64", BuildHost.MacOS) })
    {
        var native = InstallerPlan.Create("native", rid, version, host);
        if (!packages.Any(path => Path.GetFileName(path) == native.FileName)
            && File.Exists(Path.Combine("artifacts", "packages", native.FileName)))
            packages.Add(_verifyPackage(native));
    }
    var hashes = _checkReceipts(packages, tree);
    var folder = Path.Combine("artifacts", "release-candidates", $"v{version}");
    var expected = hashes.Keys.Concat([$"AthanTime-{version}-Source.zip", "SHA256SUMS.txt", "RELEASE-NOTES.md"]);
    if (Directory.Exists(folder) && Directory.EnumerateFileSystemEntries(folder)
        .Any(path => !expected.Contains(Path.GetFileName(path), StringComparer.Ordinal)))
        throw new IOException($"The candidate contains files from an earlier build: {folder}");
    Directory.CreateDirectory(folder);
    // A completed manifest should only exist after staging and verifying every asset.
    var checksums = Path.Combine(folder, "SHA256SUMS.txt");
    File.Delete(checksums);
    for (var index = 0; index < packages.Count; index++)
    {
        var staged = Path.Combine(folder, Path.GetFileName(packages[index]));
        File.Copy(packages[index], staged, overwrite: true);
        if (_sha256(staged) != hashes[Path.GetFileName(staged)])
            throw new InvalidDataException($"Package changed while staging: {staged}");
        packages[index] = staged;
    }
    var source = Path.Combine(folder, $"AthanTime-{version}-Source.zip");
    _run("git", ["archive", "--format=zip", $"-o{source}", commit]);
    packages.Add(source);
    hashes.Add(Path.GetFileName(source), _sha256(source));
    File.WriteAllText(Path.Combine(folder, "RELEASE-NOTES.md"), notesText);
    File.WriteAllLines(checksums, hashes.OrderBy(pair => pair.Key, StringComparer.Ordinal)
        .Select(pair => $"{pair.Value}  {pair.Key}"));
    packages.Add(checksums);
    hashes.Add("SHA256SUMS.txt", _sha256(checksums));
    return (folder, packages, hashes);
}

void _collect(string runId, string version, InstallerPlan[] plans)
{
    if (_run("git", ["status", "--porcelain"], capture: true).Length != 0)
        throw new InvalidOperationException("Collect from a clean checkout of the approved release commit.");
    var tree = _run("git", ["rev-parse", "HEAD^{tree}"], capture: true);
    using var run = JsonDocument.Parse(_run("gh", ["run", "view", runId, "-R", _REPOSITORY,
        "--json", "conclusion,workflowName"], capture: true));
    if (run.RootElement.GetProperty("conclusion").GetString() != "success"
        || run.RootElement.GetProperty("workflowName").GetString() != "Desktop release validation")
        throw new InvalidOperationException("Choose a successful Desktop release validation run.");
    var download = Directory.CreateTempSubdirectory("athan-release-");
    try
    {
        _run("gh", ["run", "download", runId, "-R", _REPOSITORY, "--pattern", $"AthanTime-{version}-*",
            "--dir", download.FullName]);
        var files = plans.Select(plan => Directory.EnumerateFiles(download.FullName, plan.FileName, SearchOption.AllDirectories)
            .Single()).ToArray();
        _checkReceipts(files, tree);
        var packages = Directory.CreateDirectory(Path.Combine("artifacts", "packages"));
        foreach (var file in files)
        {
            var destination = Path.Combine(packages.FullName, Path.GetFileName(file));
            File.Copy(file, destination, overwrite: true);
            File.Copy(file + ".build", destination + ".build", overwrite: true);
        }
    }
    finally { download.Delete(recursive: true); }
}

static Dictionary<string, string> _checkReceipts(IEnumerable<string> packages, string tree)
{
    var hashes = new Dictionary<string, string>(StringComparer.Ordinal);
    foreach (var file in packages)
    {
        var hash = _sha256(file);
        if (!File.Exists(file + ".build") || File.ReadAllText(file + ".build") != $"{tree} {hash}")
            throw new InvalidDataException($"Build this package from the approved source before staging: {file}");
        hashes.Add(Path.GetFileName(file), hash);
    }
    return hashes;
}

void _publish(IEnumerable<InstallerPlan> requiredPackages, string version, string notesText, string commit, string tree)
{
    using var main = JsonDocument.Parse(_run("gh", ["api", $"repos/{_REPOSITORY}/commits/main"], capture: true));
    var target = main.RootElement.GetProperty("sha").GetString()!;
    if (main.RootElement.GetProperty("commit").GetProperty("tree").GetProperty("sha").GetString() != tree)
        throw new InvalidOperationException("GitHub main must contain the approved release files.");

    var tag = $"v{version}";
    var prerelease = version.Contains('-');
    using var published = _release();
    if (published is not null) _requireExpectedDraft(published.RootElement);
    using var refs = JsonDocument.Parse(_run("gh",
        ["api", $"repos/{_REPOSITORY}/git/matching-refs/tags/{tag}"], capture: true));
    if (refs.RootElement.EnumerateArray().Any(item => item.GetProperty("ref").GetString() == $"refs/tags/{tag}"))
        throw new InvalidOperationException("The release tag already exists. Use a new version.");

    var (folder, packages, hashes) = _stage(requiredPackages, version, notesText, commit, tree);
    var notes = Path.Combine(folder, "RELEASE-NOTES.md");

    if (published is null)
    {
        var create = new List<string> { "release", "create", tag, "-R", _REPOSITORY, "--draft", "--target", target,
            "--title", $"Athan Time {tag}", "--notes-file", notes };
        if (prerelease) create.Add("--prerelease");
        _run("gh", create);
    }
    using var draft = published is null ? _release() : null;
    var release = (published ?? draft ?? throw new InvalidOperationException("Draft is missing.")).RootElement;
    _requireExpectedDraft(release);
    var present = _verifiedAssets(release, hashes);
    foreach (var package in packages.Where(path => !present.Contains(Path.GetFileName(path))))
        _run("gh", ["release", "upload", tag, package, "-R", _REPOSITORY]);
    using var uploaded = _release() ?? throw new InvalidOperationException("Uploaded draft is missing.");
    _requireExpectedDraft(uploaded.RootElement);
    if (_verifiedAssets(uploaded.RootElement, hashes).Count != hashes.Count)
        throw new InvalidOperationException("Upload verification is incomplete.");
    _run("gh", ["release", "edit", tag, "-R", _REPOSITORY, "--draft=false", "--notes-file", notes]);
    var publishedCommit = _run("gh", ["api", $"repos/{_REPOSITORY}/commits/{tag}", "--jq", ".sha"], capture: true);
    if (publishedCommit != target) throw new InvalidOperationException("GitHub published an unexpected tag target.");
    using var live = JsonDocument.Parse(_run("gh", ["api", $"repos/{_REPOSITORY}/releases/tags/{tag}"], capture: true));
    if (live.RootElement.GetProperty("draft").GetBoolean() ||
        live.RootElement.GetProperty("prerelease").GetBoolean() != prerelease ||
        _verifiedAssets(live.RootElement, hashes).Count != hashes.Count)
        throw new InvalidOperationException("The published release does not match the verified draft.");
    Console.WriteLine(live.RootElement.GetProperty("html_url").GetString());

    void _requireExpectedDraft(JsonElement candidate)
    {
        if (!candidate.GetProperty("draft").GetBoolean() || candidate.GetProperty("target_commitish").GetString() != target ||
            candidate.GetProperty("prerelease").GetBoolean() != prerelease)
            throw new InvalidOperationException("The existing release does not match the expected draft.");
    }

    JsonDocument? _release()
    {
        using var releases = JsonDocument.Parse(_run("gh",
            ["api", $"repos/{_REPOSITORY}/releases?per_page=100"], capture: true));
        foreach (var item in releases.RootElement.EnumerateArray())
            if (item.GetProperty("tag_name").GetString() == tag) return JsonDocument.Parse(item.GetRawText());
        return null;
    }
}

static HashSet<string> _verifiedAssets(JsonElement release, Dictionary<string, string> hashes)
{
    var present = new HashSet<string>(StringComparer.Ordinal);
    foreach (var asset in release.GetProperty("assets").EnumerateArray())
    {
        var name = asset.GetProperty("name").GetString()!;
        if (!hashes.TryGetValue(name, out var hash) || asset.GetProperty("digest").GetString() != $"sha256:{hash}")
            throw new InvalidDataException($"The GitHub draft contains an unexpected or mismatched file: {name}");
        present.Add(name);
    }
    return present;
}

static string _sha256(string path)
{
    using var stream = File.OpenRead(path);
    return Convert.ToHexStringLower(SHA256.HashData(stream));
}

static string _run(string executable, IEnumerable<string> arguments, bool capture = false)
{
    var start = new ProcessStartInfo(executable) { RedirectStandardOutput = capture, UseShellExecute = false };
    foreach (var argument in arguments) start.ArgumentList.Add(argument);
    using var process = Process.Start(start) ?? throw new InvalidOperationException($"Could not start {executable}.");
    var output = capture ? process.StandardOutput.ReadToEnd().Trim() : string.Empty;
    process.WaitForExit();
    if (process.ExitCode != 0) throw new InvalidOperationException($"{executable} exited with code {process.ExitCode}.");
    return output;
}
