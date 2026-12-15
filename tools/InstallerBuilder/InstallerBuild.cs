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

        if (plan.Format == "portable")
        {
            string publishParent = Path.Combine(repository, "artifacts", "publish");
            Directory.CreateDirectory(publishParent);
            string publishDirectory = Path.Combine(publishParent, $"portable-{Guid.NewGuid():N}");
            Directory.CreateDirectory(publishDirectory);
            try
            {
                int result = run("dotnet", ["publish", Path.Combine(repository, "AthanTime.Net", "AthanTime.Net.csproj"),
                    "-c", "Release", "-r", plan.Runtime, "--self-contained", "true",
                    $"-p:Version={plan.Version}", "-p:PublishSingleFile=false", "-p:DebugType=None",
                    "-o", publishDirectory], repository);
                if (result != 0) return result;
                if (plan.SignWindowsBinaries)
                {
                    // Publish can copy dependencies from NuGet; sign this final tree before archiving it.
                    result = run("powershell.exe", ["-NoProfile", "-ExecutionPolicy", "Bypass", "-File", signScript, "-Path", publishDirectory], repository);
                    if (result != 0) return result;
                }
                Directory.CreateDirectory(Path.GetDirectoryName(output)!);
                string temporaryArchive = Path.Combine(Path.GetDirectoryName(output)!, Path.GetRandomFileName());
                try
                {
                    PortablePackage.Create(publishDirectory, temporaryArchive, plan, repository);
                    File.Move(temporaryArchive, output, true);
                }
                finally { if (File.Exists(temporaryArchive)) File.Delete(temporaryArchive); }
            }
            finally { Directory.Delete(publishDirectory, true); }
        }
        else
        {
            string? nsisCompiler = null;
            if (plan.Host == BuildHost.Windows)
            {
                nsisCompiler = await resolveNsis(Path.Combine(repository, "artifacts", "tools"));
                messages.WriteLine($"Using NSIS: {nsisCompiler}");
            }
            string script = plan.Host switch
            {
                BuildHost.Windows => Path.Combine(repository, "packaging", "windows", "build-installer.ps1"),
                BuildHost.Linux => Path.Combine(repository, "packaging", "linux", "build-deb.sh"),
                _ => Path.Combine(repository, "packaging", "macos", "build-app.sh")
            };
            string command = plan.Host == BuildHost.Windows ? "powershell.exe" : "bash";
            string[] arguments = plan.Host switch
            {
                BuildHost.Windows => ["-NoProfile", "-ExecutionPolicy", "Bypass", "-File", script,
                    "-Version", plan.Version, "-NsisCompiler", nsisCompiler!],
                BuildHost.Linux => [script, plan.Version, plan.Runtime == "linux-arm64" ? "arm64" : "amd64"],
                _ => [script, plan.Version, plan.Runtime]
            };
            int result = run(command, arguments, repository);
            if (result != 0) return result;
        }

        if (!File.Exists(output)) throw new IOException($"Packaging finished without creating {output}.");
        messages.WriteLine($"Created {output}");
        return 0;
    }
}
