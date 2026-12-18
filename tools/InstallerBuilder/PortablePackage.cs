using System.IO.Compression;
using System.Text.Json;
using System.Xml.Linq;

namespace InstallerBuilder;

/// <summary>Writes portable desktop layouts with Unix executable permissions, including when built on Windows.</summary>
public static class PortablePackage
{
    /// <summary>Archives a verified publish folder, desktop launchers, and runtime guide when required.</summary>
    public static void Create(string publishDirectory, string archivePath, InstallerPlan plan, string repository)
    {
        var mac = plan.Runtime.StartsWith("osx-", StringComparison.Ordinal);
        var linux = plan.Runtime.StartsWith("linux-", StringComparison.Ordinal);
        var prefix = mac ? "Athan Time.app/Contents/MacOS/" : "";
        using (var archive = ZipFile.Open(archivePath, ZipArchiveMode.Create))
        {
            foreach (var file in Directory.EnumerateFiles(publishDirectory, "*", SearchOption.AllDirectories))
            {
                var relative = Path.GetRelativePath(publishDirectory, file).Replace('\\', '/');
                // Keep the user guide visible beside the macOS bundle, rather than inside it.
                var destination = mac && relative == "README.txt" ? relative : prefix + relative;
                Add(file, destination, (mac || linux) && relative == "AthanTime.Net");
            }
            if (mac)
            {
                var document = XDocument.Load(Path.Combine(repository, "packaging/macos/Info.plist.template"));
                var numeric = Version.Parse(plan.Version.Split('-')[0]);
                var text = document.ToString().Replace("@NUMERIC_VERSION@", $"{numeric.Major}.{numeric.Minor}.{Math.Max(0, numeric.Build)}")
                    .Replace("@VERSION@", plan.Version);
                var info = archive.CreateEntry("Athan Time.app/Contents/Info.plist");
                info.ExternalAttributes = 0x81a4 << 16;
                using (var writer = new StreamWriter(info.Open()))
                    writer.Write(text);
                Add(Path.Combine(repository, "packaging/macos/Launch-Athan-Time.command"), "Launch-Athan-Time.command", true);
                Add(Path.Combine(repository, "packaging/Remove-My-Settings.sh"), "Remove-My-Settings.command", true);
                Add(Path.Combine(repository, "packaging/macos/START-HERE.txt"), "START-HERE.txt", false);
            }
            if (linux)
            {
                Add(Path.Combine(repository, "AthanTime.Net/Assets/athan-icon.png"), "athan-time.png", false);
                Add(Path.Combine(repository, "packaging/Remove-My-Settings.sh"), "Remove-My-Settings.sh", true);
                Add(Path.Combine(repository, "packaging/linux/Launch-Athan-Time.sh"), "Launch-Athan-Time.sh", true);
                Add(Path.Combine(repository, "packaging/linux/Install-Shortcut.sh"), "Install-Shortcut.sh", true);
                Add(Path.Combine(repository, "packaging/linux/Install-Requirements.sh"), "Install-Requirements.sh", true);
                Add(Path.Combine(repository, "packaging/linux/START-HERE.txt"), "START-HERE.txt", false);
            }
            if (!mac && !linux)
                Add(Path.Combine(repository, "packaging/windows/Remove-My-Settings.cmd"), "Remove-My-Settings.cmd", false);
            if (!plan.IncludesRuntime)
                _addRuntimeGuide(archive, publishDirectory, plan);

            void Add(string file, string name, bool executable)
            {
                var entry = archive.CreateEntryFromFile(file, name, CompressionLevel.Optimal);
                // ZIP's upper mode bits are portable; File.GetUnixFileMode cannot read Unix permissions on Windows.
                entry.ExternalAttributes = (executable ? 0x81ed : 0x81a4) << 16;
            }
        }
        if (mac || linux) _markUnixArchive(archivePath);
    }

    private static void _addRuntimeGuide(ZipArchive archive, string publishDirectory, InstallerPlan plan)
    {
        using var config = JsonDocument.Parse(File.ReadAllText(Path.Combine(publishDirectory, "AthanTime.Net.runtimeconfig.json")));
        var framework = config.RootElement.GetProperty("runtimeOptions").GetProperty("framework");
        if (framework.GetProperty("name").GetString() != "Microsoft.NETCore.App")
            throw new InvalidDataException("Expected the shared .NET runtime in the application configuration.");
        var version = Version.Parse(framework.GetProperty("version").GetString()!);
        var series = version.ToString(2);
        var download = $"https://dotnet.microsoft.com/en-us/download/dotnet/{series}";
        var platformSteps = plan.Runtime switch
        {
            "win-x64" => $"Open {download} and find .NET Runtime {series}.\nDownload the Windows x64 installer and run it. Then open AthanTime.Net.exe.",
            "osx-x64" or "osx-arm64" => $"Open {download} and find .NET Runtime {series}.\nDownload the macOS {(plan.Runtime == "osx-x64" ? "x64 (Intel)" : "Arm64 (Apple Silicon)")} .pkg installer and run it.\nThen open Athan Time.app.",
            _ => $"Follow Microsoft's instructions for your Linux distribution and CPU:\nhttps://learn.microsoft.com/en-us/dotnet/core/install/linux\nInstall the system-wide .NET Runtime {series} (package dotnet-runtime-{series} where available).\nCheck START-HERE.txt for desktop libraries, then run sh Launch-Athan-Time.sh."
        };

        var entry = archive.CreateEntry("INSTALL-DOTNET-RUNTIME.txt");
        entry.ExternalAttributes = 0x81a4 << 16;
        using var writer = new StreamWriter(entry.Open());
        writer.WriteLine($"""
            Athan Time - {plan.PlatformName}
            Install .NET before opening this download

            This download requires the separate Microsoft .NET Runtime {series}
            ({version} or a newer patch in the {series} series). Use the latest patch.
            The .NET SDK, ASP.NET Core Runtime and Windows Desktop Runtime are optional.

            {platformSteps}

            If you already have .NET, run dotnet --list-runtimes in a terminal.
            Look for Microsoft.NETCore.App {series}.x for the matching CPU architecture.
            If you cannot install .NET, choose the regular portable ZIP for your computer.
            It includes the runtime. Once the app starts, prayer times and reminders work offline.
            """);
    }

    private static void _markUnixArchive(string path)
    {
        // .NET stamps the build host as the ZIP creator. Unix extractors need creator=Unix
        // as well as mode bits. Adjust only central-directory metadata in our own comment-free ZIP.
        using var stream = File.Open(path, FileMode.Open, FileAccess.ReadWrite);
        using var reader = new BinaryReader(stream);
        stream.Seek(-22, SeekOrigin.End);
        if (reader.ReadUInt32() != 0x06054b50) throw new InvalidDataException("Unexpected ZIP end record.");
        stream.Seek(6, SeekOrigin.Current);
        var count = reader.ReadUInt16();
        stream.Seek(4, SeekOrigin.Current);
        var offset = reader.ReadUInt32();
        if (count == ushort.MaxValue || offset == uint.MaxValue)
            throw new InvalidDataException("Portable desktop archives require fewer than 65535 entries and a directory below 4 GiB.");
        stream.Position = offset;
        for (var index = 0; index < count; index++)
        {
            var header = stream.Position;
            if (reader.ReadUInt32() != 0x02014b50) throw new InvalidDataException("Unexpected ZIP directory entry.");
            stream.Position = header + 5;
            stream.WriteByte(3); // APPNOTE creator platform 3 = Unix.
            stream.Position = header + 28;
            var nameLength = reader.ReadUInt16();
            var extraLength = reader.ReadUInt16();
            var commentLength = reader.ReadUInt16();
            stream.Position = header + 46 + nameLength + extraLength + commentLength;
        }
    }
}
