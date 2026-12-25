using System.IO.Compression;
using System.Globalization;
using AthanTime.Net.Models;
using Microsoft.Extensions.Logging;
using Serilog;
using Serilog.Core;
using Serilog.Events;

namespace AthanTime.Net.Services;

/// <summary>Controls the optional file log and diagnostic verbosity without restarting.</summary>
public sealed class LoggingLevelController(LoggingLevelSwitch levelSwitch, FileLogSink fileSink,
    ILogger<LoggingLevelController> logger)
{
    internal bool StorageFailed { get; private set; }

    /// <summary>Applies the logging preference and reports whether the log folder was accessible.</summary>
    public bool TrySetEnabled(bool enabled)
    {
        try
        {
            SetEnabled(enabled);
            StorageFailed = false;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            StorageFailed = true;
        }
        return !StorageFailed;
    }

    /// <summary>Applies the current user's automatic log cleanup policy.</summary>
    public void ConfigureCleanup(int intervalDays, int retentionDays) =>
        fileSink.ConfigureCleanup(intervalDays, retentionDays, logger);

    /// <summary>Enables logging or closes the sink and deletes only Athan Time log files.</summary>
    public void SetEnabled(bool enabled)
    {
        fileSink.SetEnabled(enabled);
        if (enabled) logger.LogInformation("File logging enabled");
    }

    /// <summary>Applies the JSON-backed per-user debug preference.</summary>
    public void SetDebug(bool enabled)
    {
        levelSwitch.MinimumLevel = enabled ? LogEventLevel.Debug : LogEventLevel.Information;
        logger.LogInformation("Diagnostic logging {State}", enabled ? "enabled" : "disabled");
    }
}

/// <summary>Opens the app's file logger only while logging is enabled.</summary>
public sealed class FileLogSink : ILogEventSink, IDisposable
{
    internal const string CleanupMarkerName = "athan-cleanup.utc";
    private readonly object _gate = new();
    private readonly string _directory;
    private readonly string? _legacyDirectory;
    private readonly TimeProvider _clock;
    private Serilog.ILogger? _fileLogger;
    private ILogger<LoggingLevelController>? _cleanupLogger;
    private ITimer? _cleanupTimer;
    private int _cleanupGeneration;
    private int _intervalDays = AppSettings.DefaultLogCleanupDays;
    private int _retentionDays = AppSettings.DefaultLogCleanupDays;
    private volatile bool _enabled;

    /// <summary>Uses the logs folder in the per-user application directory.</summary>
    public FileLogSink(string appDataDirectory, TimeProvider? clock = null)
    {
        var profile = Path.GetFullPath(appDataDirectory);
        _directory = Path.Combine(profile, "logs");
        // Windows resolves both names to the same location.
        _legacyDirectory = OperatingSystem.IsWindows() ? null : Path.Combine(profile, "Logs");
        _clock = clock ?? TimeProvider.System;
    }

    /// <summary>Whether any app logging is currently allowed.</summary>
    public bool Enabled => _enabled;

    /// <summary>Returns the existing log folder if it is safe to open.</summary>
    public DirectoryInfo? GetLogDirectory() =>
        _canCleanDirectory(_directory) ? new DirectoryInfo(_directory) : null;

    /// <summary>Creates or closes the file sink, deleting only app-owned log files when disabled.</summary>
    public void SetEnabled(bool enabled)
    {
        lock (_gate)
        {
            if (enabled == _enabled)
            {
                if (!enabled) _deleteLogs();
                return;
            }
            if (enabled)
            {
                if (_isLink(_directory) || _isLink(Path.GetDirectoryName(_directory)!))
                    throw new IOException("The app log directory or its parent is linked.");
                Directory.CreateDirectory(_directory);
                // Directory creation alone cannot detect an existing read-only directory.
                using (new FileStream(Path.Combine(_directory, Path.GetRandomFileName()), FileMode.CreateNew,
                    FileAccess.Write, FileShare.None, bufferSize: 1, FileOptions.DeleteOnClose)) { }
                _enabled = true;
                _scheduleCleanup();
            }
            else
            {
                _enabled = false;
                _scheduleCleanup();
                _closeLogger();
                _deleteLogs();
            }
        }
    }

    internal void ConfigureCleanup(int intervalDays, int retentionDays, ILogger<LoggingLevelController> logger)
    {
        lock (_gate)
        {
            _intervalDays = Math.Clamp(intervalDays, 0, AppSettings.MaximumLogCleanupIntervalDays);
            _retentionDays = Math.Clamp(retentionDays, 1, AppSettings.MaximumLogRetentionDays);
            _cleanupLogger = logger;
            _scheduleCleanup();
        }
    }

    /// <inheritdoc />
    public void Emit(LogEvent logEvent)
    {
        lock (_gate)
        {
            if (!_enabled) return;
            (_fileLogger ??= new LoggerConfiguration().MinimumLevel.Verbose()
                .WriteTo.File(Path.Combine(_directory, "athan-.log"), rollingInterval: RollingInterval.Day,
                    retainedFileCountLimit: null, fileSizeLimitBytes: 5 * 1024 * 1024,
                    rollOnFileSizeLimit: true, shared: true).CreateLogger()).Write(logEvent);
        }
    }

    /// <summary>Streams app log files into a user-selected ZIP; never includes settings or other files.</summary>
    public bool Export(Stream destination)
    {
        lock (_gate)
        {
            if (!_enabled || !_canCleanDirectory(_directory)) return false;
            var files = _exportFiles(_directory, string.Empty).ToList();
            // On case-insensitive filesystems both names can refer to the same folder.
            if (_legacyDirectory is { } legacy && _canCleanDirectory(legacy))
            {
                var folders = Directory.EnumerateDirectories(Path.GetDirectoryName(_directory)!).ToArray();
                if (folders.Contains(_directory, StringComparer.Ordinal) && folders.Contains(legacy, StringComparer.Ordinal))
                    files.AddRange(_exportFiles(legacy, "legacy/"));
            }
            if (files.Count == 0) return false;
            using var archive = new ZipArchive(destination, ZipArchiveMode.Create, leaveOpen: true);
            foreach (var (path, name) in files)
            {
                using var source = new FileStream(path, FileMode.Open, FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete);
                using var entry = archive.CreateEntry(name, CompressionLevel.Fastest).Open();
                source.CopyTo(entry);
            }
            return true;
        }
    }

    private static IEnumerable<(string Path, string Name)> _exportFiles(string directory, string prefix) =>
        Directory.EnumerateFiles(directory, "athan-*.log").Where(path => !_isLink(path))
            .Select(path => (path, prefix + Path.GetFileName(path)));

    /// <inheritdoc />
    public void Dispose()
    {
        lock (_gate)
        {
            _enabled = false;
            _scheduleCleanup();
            _closeLogger();
        }
    }

    private void _closeLogger()
    {
        (_fileLogger as IDisposable)?.Dispose();
        _fileLogger = null;
    }

    private void _scheduleCleanup()
    {
        _cleanupGeneration++;
        _cleanupTimer?.Dispose();
        _cleanupTimer = _enabled && _intervalDays > 0
            ? _clock.CreateTimer(state => _cleanExpiredLogs((int)state!), _cleanupGeneration,
                TimeSpan.Zero, Timeout.InfiniteTimeSpan)
            : null;
    }

    private void _cleanExpiredLogs(int generation)
    {
        lock (_gate)
        {
            if (generation != _cleanupGeneration) return;
            var delay = TimeSpan.FromDays(_intervalDays);
            try
            {
                if (!_canCleanDirectory(_directory)) return;
                var marker = Path.Combine(_directory, CleanupMarkerName);
                if (_isLink(marker)) return;
                var now = _clock.GetUtcNow();
                if (new FileInfo(marker) is { Exists: true, Length: <= 32 } &&
                    long.TryParse(File.ReadAllText(marker), NumberStyles.None, CultureInfo.InvariantCulture, out var last) &&
                    last >= 0 && last <= now.UtcTicks)
                    delay = new TimeSpan(last + delay.Ticks - now.UtcTicks);
                else
                    delay = TimeSpan.Zero;

                if (delay <= TimeSpan.Zero)
                {
                    delay = TimeSpan.FromDays(_intervalDays);
                    var cutoff = now.UtcDateTime.AddDays(-_retentionDays);
                    _closeLogger();
                    var removed = _deleteExpiredLogs(_directory, cutoff);
                    if (_legacyDirectory is { } legacy) removed += _deleteExpiredLogs(legacy, cutoff);
                    File.WriteAllText(marker, now.UtcTicks.ToString(CultureInfo.InvariantCulture));
                    if (removed > 0) _cleanupLogger?.LogDebug("Removed {Count} expired app logs", removed);
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                _cleanupLogger?.LogWarning("Automatic app log cleanup could not finish ({ErrorType})", exception.GetType().Name);
            }
            finally
            {
                _cleanupTimer!.Change(delay, Timeout.InfiniteTimeSpan);
            }
        }
    }

    private int _deleteExpiredLogs(string directory, DateTime cutoff)
    {
        if (!_canCleanDirectory(directory)) return 0;
        var removed = 0;
        foreach (var path in Directory.EnumerateFiles(directory, "athan-*.log"))
        {
            try
            {
                if (_isLink(path) || File.GetLastWriteTimeUtc(path) >= cutoff) continue;
                File.Delete(path);
                removed++;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                _cleanupLogger?.LogWarning("Could not remove an expired app log ({ErrorType})", exception.GetType().Name);
            }
        }
        return removed;
    }

    private void _deleteLogs()
    {
        _deleteOwnLogs(_directory);
        if (_legacyDirectory is { } legacy) _deleteOwnLogs(legacy);
    }

    private static void _deleteOwnLogs(string directory)
    {
        if (_isLink(directory) || _isLink(Path.GetDirectoryName(directory)!))
            throw new IOException("The app log directory or its parent is linked.");
        if (!Directory.Exists(directory)) return;
        foreach (var file in Directory.EnumerateFiles(directory, "athan-*.log", SearchOption.TopDirectoryOnly))
            File.Delete(file);
        File.Delete(Path.Combine(directory, CleanupMarkerName));
        if (!Directory.EnumerateFileSystemEntries(directory).Any()) Directory.Delete(directory);
    }

    private static bool _canCleanDirectory(string path) =>
        Directory.Exists(path) && !_isLink(path) && !_isLink(Path.GetDirectoryName(path)!);

    private static bool _isLink(string path)
    {
        var attributes = new FileInfo(path).Attributes;
        return attributes != (FileAttributes)(-1) && (attributes & FileAttributes.ReparsePoint) != 0;
    }
}
