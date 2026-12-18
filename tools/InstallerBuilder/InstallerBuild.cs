using System.Text.RegularExpressions;

namespace InstallerBuilder;

/// <summary>Runs an installer plan with the supplied process runner and Windows compiler lookup.</summary>
public sealed class InstallerBuild(
    Func<string, IEnumerable<string>, string, int> run,
    Func<string, Task<string>> resolveNsis,
    TextWriter messages)
{
    /// <summary>Builds a validated package using the matching recipe or the portable archive writer.</summary>
    public async Task<int> ExecuteAsync(InstallerPlan plan, string repository, string output)
    {
        string signScript = Path.Combine(repository, "packaging", "windows", "Sign-Code.ps1");
        if (plan.SignWindowsBinaries)
        {
            int result = run("powershell.exe", ["-NoProfile", "-ExecutionPolicy", "Bypass", "-File", signScript, "-CheckOnly"], repository);
            if (result != 0) return result;
        }

        var buildResult = plan.Format is "portable" or "portable-no-runtime"
            ? _buildPortable(plan, repository, output, signScript)
            : await _buildNativeAsync(plan, repository);
        if (buildResult != 0) return buildResult;

        if (!File.Exists(output)) throw new IOException($"Packaging finished without creating {output}.");
        messages.WriteLine($"Created {output}");
        return 0;
    }

    private int _buildPortable(InstallerPlan plan, string repository, string output, string signScript)
    {
        var publishDirectory = Path.Combine(repository, "artifacts", "publish", $"portable-{Guid.NewGuid():N}");
        Directory.CreateDirectory(publishDirectory);
        try
        {
            var result = run("dotnet", ["publish", Path.Combine(repository, "AthanTime.Net", "AthanTime.Net.csproj"),
                "-c", "Release", "-r", plan.Runtime,
                "--self-contained", plan.IncludesRuntime ? "true" : "false",
                $"-p:AthanRuntimeNotIncluded={!plan.IncludesRuntime}",
                $"-p:Version={plan.Version}", "-p:PublishSingleFile=false", "-p:DebugType=None",
                "-o", publishDirectory], repository);
            if (result != 0) return result;
            if (plan.SignWindowsBinaries)
            {
                // Publish can copy dependencies from NuGet; sign the final tree before archiving it.
                result = run("powershell.exe", ["-NoProfile", "-ExecutionPolicy", "Bypass", "-File", signScript,
                    "-Path", publishDirectory], repository);
                if (result != 0) return result;
            }

            var outputDirectory = Path.GetDirectoryName(output)!;
            Directory.CreateDirectory(outputDirectory);
            var temporaryArchive = Path.Combine(outputDirectory, Path.GetRandomFileName());
            try
            {
                PortablePackage.Create(publishDirectory, temporaryArchive, plan, repository);
                File.Move(temporaryArchive, output, true);
            }
            finally { if (File.Exists(temporaryArchive)) File.Delete(temporaryArchive); }
            return 0;
        }
        finally { Directory.Delete(publishDirectory, true); }
    }

    private async Task<int> _buildNativeAsync(InstallerPlan plan, string repository)
    {
        var packagingDirectory = Path.Combine(repository, "packaging");
        if (plan.Host == BuildHost.Windows)
        {
            var compiler = await resolveNsis(Path.Combine(repository, "artifacts", "tools"));
            messages.WriteLine($"Using NSIS: {compiler}");
            var script = Path.Combine(packagingDirectory, "windows", "build-installer.ps1");
            string[] arguments = ["-NoProfile", "-ExecutionPolicy", "Bypass", "-File", script,
                "-Version", plan.Version, "-NsisCompiler", compiler];
            if (!plan.IncludesRuntime) arguments = [.. arguments, "-RuntimeNotIncluded"];
            return run("powershell.exe", arguments, repository);
        }

        if (plan.Host == BuildHost.Linux)
        {
            var script = Path.Combine(packagingDirectory, "linux", "build-deb.sh");
            var architecture = plan.Runtime == "linux-arm64" ? "arm64" : "amd64";
            return run("bash", [script, plan.Version, architecture], repository);
        }

        var macScript = Path.Combine(packagingDirectory, "macos", "build-app.sh");
        return run("bash", [macScript, plan.Version, plan.Runtime], repository);
    }
}

/// <summary>The operating system on which the packaging command runs.</summary>
public enum BuildHost { Windows, Linux, MacOS }

/// <summary>A validated package request with native-host restrictions and Windows signing intent.</summary>
public sealed record InstallerPlan(string Format, string Runtime, string Version, BuildHost Host, bool SignWindowsBinaries = false)
{
    private static readonly string[] _runtimes =
        ["win-x64", "linux-x64", "linux-arm64", "osx-x64", "osx-arm64"];

    /// <summary>Validates a request and chooses the host's default runtime when omitted.</summary>
    public static InstallerPlan Create(string format, string? runtime, string version, BuildHost host, bool windowsSigningRequested = false)
    {
        format = format.ToLowerInvariant();
        runtime = runtime?.ToLowerInvariant() ?? host switch
        {
            BuildHost.Windows => "win-x64",
            BuildHost.Linux => System.Runtime.InteropServices.RuntimeInformation.OSArchitecture ==
                System.Runtime.InteropServices.Architecture.Arm64 ? "linux-arm64" : "linux-x64",
            _ => System.Runtime.InteropServices.RuntimeInformation.OSArchitecture ==
                System.Runtime.InteropServices.Architecture.Arm64 ? "osx-arm64" : "osx-x64"
        };

        if (format is not ("native" or "native-no-runtime" or "portable" or "portable-no-runtime"))
            throw new ArgumentException("Format must be native, native-no-runtime, portable, or portable-no-runtime.");
        if (!_runtimes.Contains(runtime, StringComparer.OrdinalIgnoreCase))
            throw new ArgumentException($"Unsupported runtime: {runtime}.");
        if (!Regex.IsMatch(version, @"\A[0-9]+(?:\.[0-9]+){1,3}(?:-[A-Za-z0-9.-]+)?\z"))
            throw new ArgumentException("Version must be a numeric dotted version, optionally with a prerelease suffix.");
        if (format == "native-no-runtime" && (host != BuildHost.Windows || runtime != "win-x64"))
            throw new ArgumentException("Runtime-free Setup is available for Windows x64 on a Windows build host. Use portable-no-runtime for other targets.");
        if (format == "native" && host == BuildHost.MacOS && !Regex.IsMatch(version.Split('-')[0], @"\A[0-9]+\.[0-9]+\.[0-9]+\z"))
            throw new ArgumentException("Native macOS bundles require a three-part numeric base version (for example 1.2.3-beta.1).");
        if (format == "native" && !(host switch
            {
                BuildHost.Windows => runtime.StartsWith("win-", StringComparison.OrdinalIgnoreCase),
                BuildHost.Linux => runtime.StartsWith("linux-", StringComparison.OrdinalIgnoreCase),
                _ => runtime.StartsWith("osx-", StringComparison.OrdinalIgnoreCase)
            }))
            throw new ArgumentException("Native installers must be built on their target operating system. Use portable for a cross-OS ZIP.");

        bool signWindowsBinaries = windowsSigningRequested && runtime.StartsWith("win-", StringComparison.OrdinalIgnoreCase);
        if (signWindowsBinaries && host != BuildHost.Windows)
            throw new ArgumentException("Windows Authenticode signing requires a Windows build host.");
        return new InstallerPlan(format, runtime, version, host, signWindowsBinaries);
    }

    /// <summary>Indicates whether the download includes its own .NET runtime.</summary>
    public bool IncludesRuntime => Format is not ("native-no-runtime" or "portable-no-runtime");

    /// <summary>Names downloads by operating system and CPU rather than exposing runtime identifiers.</summary>
    public string PlatformName => Runtime switch
    {
        "win-x64" => "Windows-x64",
        "linux-x64" => "Linux-x64",
        "linux-arm64" => "Linux-arm64",
        "osx-x64" => "macOS-Intel-x64",
        "osx-arm64" => "macOS-AppleSilicon-arm64",
        _ => throw new InvalidOperationException($"Unsupported runtime: {Runtime}.")
    };

    /// <summary>Returns a GitHub-safe filename; installation identities stay independent of download names.</summary>
    public string FileName
    {
        get
        {
            string extension = Format switch
            {
                "portable-no-runtime" => "-Portable-Runtime-Not-Included.zip",
                "native-no-runtime" => "-Setup-Runtime-Not-Included.exe",
                "portable" => "-Portable.zip",
                _ => Host switch
                {
                    BuildHost.Windows => "-Setup.exe",
                    BuildHost.Linux => ".deb",
                    _ => ".dmg"
                }
            };
            return $"AthanTime-{Version}-{PlatformName}{extension}";
        }
    }
}
