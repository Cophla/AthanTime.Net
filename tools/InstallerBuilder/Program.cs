using System.Diagnostics;
using System.Xml.Linq;
using InstallerBuilder;

try
{
    if (args.Any(argument => argument.Equals("--help", StringComparison.OrdinalIgnoreCase)))
    {
        Console.WriteLine("Usage: dotnet run --project tools/InstallerBuilder -c Release -- [--format native|native-no-runtime|portable|portable-no-runtime] [--rid RID] [--version VERSION] [--dry-run]");
        Console.WriteLine("Native-no-runtime builds the Windows x64 Setup that requires a separately installed .NET runtime.");
        Console.WriteLine("RIDs: win-x64, linux-x64, linux-arm64, osx-x64, osx-arm64. Native uses the current OS; portable works across OSes.");
        Console.WriteLine("Native macOS bundles use a three-part numeric base; prerelease labels remain visible. Windows signing uses the ATHAN_SIGNING_* environment settings.");
        return 0;
    }

    string format = "native";
    string? runtime = null;
    string? version = null;
    bool dryRun = false;
    for (int index = 0; index < args.Length; index++)
    {
        string option = args[index].ToLowerInvariant();
        if (option == "--dry-run") { dryRun = true; continue; }
        if (index + 1 >= args.Length) throw new ArgumentException($"Missing value for {args[index]}.");
        string value = args[++index];
        switch (option)
        {
            case "--format": format = value; break;
            case "--rid": runtime = value; break;
            case "--version": version = value; break;
            default: throw new ArgumentException($"Unknown option: {args[index - 1]}.");
        }
    }

    BuildHost host = OperatingSystem.IsWindows() ? BuildHost.Windows :
        OperatingSystem.IsMacOS() ? BuildHost.MacOS : BuildHost.Linux;
    string repository = FindRepository();
    // Read the canonical value, preserving labels instead of truncating to AssemblyVersion's numeric fields.
    version ??= XDocument.Load(Path.Combine(repository, "Directory.Build.props")).Descendants("Version").Single().Value;
    bool windowsSigningRequested = !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("ATHAN_SIGNING_CERTIFICATE_THUMBPRINT")) ||
        Environment.GetEnvironmentVariable("ATHAN_REQUIRE_SIGNING") == "1";
    InstallerPlan plan = InstallerPlan.Create(format, runtime, version, host, windowsSigningRequested);
    string output = Path.Combine(repository, "artifacts", "packages", plan.FileName);
    Console.WriteLine($"{plan.Format}: {plan.Runtime} -> {output}");
    if (dryRun) return 0;

    return await new InstallerBuild(Run, ResolveNsisAsync, Console.Out).ExecuteAsync(plan, repository, output);
}
catch (Exception exception)
{
    Console.Error.WriteLine(exception.Message);
    return 1;
}

static string FindRepository()
{
    for (DirectoryInfo? directory = new(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        if (File.Exists(Path.Combine(directory.FullName, "AthanTime.Net.slnx")) &&
            Directory.Exists(Path.Combine(directory.FullName, "packaging")))
            return directory.FullName;
    throw new DirectoryNotFoundException("Run InstallerBuilder from a build inside the Athan Time repository.");
}

static int Run(string command, IEnumerable<string> arguments, string workingDirectory)
{
    using Process process = new();
    process.StartInfo.FileName = command;
    process.StartInfo.WorkingDirectory = workingDirectory;
    process.StartInfo.UseShellExecute = false;
    foreach (string argument in arguments) process.StartInfo.ArgumentList.Add(argument);
    process.Start();
    process.WaitForExit();
    return process.ExitCode;
}


static async Task<string> ResolveNsisAsync(string cacheDirectory)
{
    using var client = new HttpClient { Timeout = TimeSpan.FromMinutes(2) };
    return await new NsisCompiler(client).ResolveAsync(cacheDirectory, NsisCompiler.InstalledCandidates());
}
