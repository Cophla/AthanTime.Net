using System.Security.Cryptography;

namespace AthanTime.Net.Services;

/// <summary>Stores local copies of custom Adhkar recordings inside the current user's profile.</summary>
public sealed class AdhkarRecordingFolder(string profileDirectory)
{
    private const string _FOLDER_NAME = "AdhkarAudio";
    private const string _LEGACY_FOLDER_NAME = "Adhkar";
    private readonly string _profile = Path.GetFullPath(profileDirectory);

    /// <summary>Gets the directory that holds user recordings.</summary>
    public string DirectoryPath => Path.Combine(_profile, _FOLDER_NAME);

    /// <summary>Finds a local copy of a managed recording referenced in a backup from any supported OS.</summary>
    public string ResolveBackupPath(string savedPath)
    {
        var portablePath = savedPath.Replace('\\', '/');
        var parent = Path.GetDirectoryName(portablePath);
        var container = Path.GetFileName(parent);
        if (container is null
            || (!container.Equals(_FOLDER_NAME, StringComparison.OrdinalIgnoreCase)
                && !container.Equals(_LEGACY_FOLDER_NAME, StringComparison.OrdinalIgnoreCase)))
            return savedPath;

        var fileName = Path.GetFileName(portablePath);
        if (!Path.GetExtension(fileName).Equals(".ogg", StringComparison.OrdinalIgnoreCase)
            || fileName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            return savedPath;

        var localPath = Path.Combine(DirectoryPath, fileName);
        try { return Exists(localPath) ? localPath : savedPath; }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return savedPath;
        }
    }

    /// <summary>Creates and returns the recordings folder, rejecting linked profile directories.</summary>
    public DirectoryInfo OpenFolder()
    {
        _checkDirectory(_profile);
        _checkDirectory(DirectoryPath);
        var folder = Directory.CreateDirectory(DirectoryPath);
        _checkDirectory(DirectoryPath);
        return folder;
    }

    /// <summary>Checks whether a fully qualified path points directly into the recordings folder.</summary>
    public bool Owns(string path) => _isDirectChild(path, DirectoryPath);

    /// <summary>Deletes a managed recording after confirmation, without touching source recordings.</summary>
    public void Delete(string path)
    {
        if (!Owns(path) || !Path.GetExtension(path).Equals(".ogg", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Only a custom recording in the current profile can be deleted.");
        var fullPath = Path.GetFullPath(path);
        if (Exists(fullPath)) File.Delete(fullPath);
    }

    /// <summary>Checks for an accessible regular file, surfacing errors separately from absence.</summary>
    public bool Exists(string path)
    {
        if (!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\", StringComparison.Ordinal)
            || path.StartsWith("//", StringComparison.Ordinal))
            throw new InvalidDataException("A local recording path is required.");

        if (Owns(path))
        {
            _checkDirectory(_profile);
            _checkDirectory(DirectoryPath);
        }
        else if (_isDirectChild(path, Path.Combine(_profile, _LEGACY_FOLDER_NAME)))
        {
            // Read the previous recordings folder during migration without following links.
            _checkDirectory(_profile);
            _checkDirectory(Path.Combine(_profile, _LEGACY_FOLDER_NAME));
        }
        try
        {
            var attributes = File.GetAttributes(path);
            if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                throw new IOException("The recording path is a directory or link.");
            return true;
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return false;
        }
    }

    /// <summary>Validates and copies a recording without overwriting existing files.</summary>
    public string Add(string source, bool migrating = false)
    {
        if (!Path.IsPathFullyQualified(source) || source.StartsWith(@"\\", StringComparison.Ordinal)
            || source.StartsWith("//", StringComparison.Ordinal)
            || !Path.GetExtension(source).Equals(".ogg", StringComparison.OrdinalIgnoreCase)
            || !Exists(source))
            throw new InvalidDataException("A local Ogg Vorbis recording is required.");

        if (Owns(source))
        {
            using var recording = new VorbisAudioProvider(source);
            return source;
        }

        var folder = OpenFolder();
        var filename = Path.GetFileName(source);
        var destination = Path.Combine(folder.FullName, filename);
        var existing = Directory.EnumerateFileSystemEntries(folder.FullName)
            .FirstOrDefault(item => Path.GetFileName(item).Equals(filename, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
        {
            // A previous migration may have copied the file before settings could be saved.
            if (migrating && Exists(existing) && _sameContents(source, existing)) return existing;
            throw new IOException("The recordings folder already contains that filename.");
        }

        var temporary = Path.Combine(folder.FullName, $".{Guid.NewGuid():N}.tmp");
        var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        try
        {
            using (output)
            {
                using var input = File.OpenRead(source);
                input.CopyTo(output);
            }
            using (new VorbisAudioProvider(temporary)) { }
            _checkDirectory(folder.FullName);
            File.Move(temporary, destination);
            return destination;
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    private static bool _sameContents(string first, string second)
    {
        using var left = File.OpenRead(first);
        using var right = File.OpenRead(second);
        return left.Length == right.Length && SHA256.HashData(left).AsSpan().SequenceEqual(SHA256.HashData(right));
    }

    private static bool _isDirectChild(string path, string directory) => Path.IsPathFullyQualified(path)
        && string.Equals(Path.GetDirectoryName(path), directory,
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    private static void _checkDirectory(string path)
    {
        try
        {
            var attributes = File.GetAttributes(path);
            if ((attributes & FileAttributes.ReparsePoint) != 0 || (attributes & FileAttributes.Directory) == 0)
                throw new IOException("The recordings folder path is a link or a file.");
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException) { }
    }
}
