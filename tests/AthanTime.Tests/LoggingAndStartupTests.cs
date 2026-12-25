using System.Xml.Linq;
using System.IO.Compression;
using System.Collections.Concurrent;
using AthanTime.Net.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Serilog;
using Serilog.Core;

namespace AthanTime.Tests;

/// <summary>Captures diagnostics from app services without touching a user profile.</summary>
internal sealed class RecordingLogger<T> : ILogger<T>
{
    public ConcurrentQueue<(LogLevel Level, string Message, Exception? Exception)> Entries { get; } = new();

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
    public bool IsEnabled(LogLevel logLevel) => logLevel != LogLevel.None;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
        Func<TState, Exception?, string> formatter) => Entries.Enqueue((logLevel, formatter(state, exception), exception));
}

/// <summary>Exercises log deletion and portable login-entry rendering without touching a real user profile.</summary>
public sealed class LoggingAndStartupTests
{
    [Fact]
    public void LowercaseLogFolderPreservesExportOfEarlierLogs()
    {
        var root = Directory.CreateTempSubdirectory("athan-log-layout-");
        try
        {
            using var sink = new FileLogSink(root.FullName, new LogClock());
            Assert.Null(sink.GetLogDirectory());
            var oldFolder = root.CreateSubdirectory("Logs");
            File.WriteAllText(Path.Combine(oldFolder.FullName, "athan-old.log"), "previous log");
            sink.SetEnabled(true);
            var folder = Assert.IsType<DirectoryInfo>(sink.GetLogDirectory());
            Assert.Equal(Path.Combine(root.FullName, "logs"), folder.FullName);
            File.WriteAllText(Path.Combine(folder.FullName, "athan-new.log"), "current log");

            using var output = new MemoryStream();
            Assert.True(sink.Export(output));
            output.Position = 0;
            using var zip = new ZipArchive(output);
            Assert.Equal(new[] { "athan-new.log", "athan-old.log" }, zip.Entries.Select(entry => entry.Name).Order());
        }
        finally { root.Delete(recursive: true); }
    }

    [Theory]
    [InlineData("Development")]
    [InlineData("Release")]
    public void RealHostHonorsLoggingAndDiagnosticSettings(string environment)
    {
        var root = Directory.CreateTempSubdirectory("athan-host-log-");
        try
        {
            using var host = global::Program.CreateHost([], root.FullName, environment);
            var controller = host.Services.GetRequiredService<LoggingLevelController>();
            var sink = host.Services.GetRequiredService<FileLogSink>();
            var logger = host.Services.GetRequiredService<ILogger<LoggingAndStartupTests>>();
            controller.ConfigureCleanup(0, 7);
            controller.SetDebug(false);
            logger.LogCritical("Disabled even at critical severity");
            Assert.False(Directory.Exists(Path.Combine(root.FullName, "logs")));
            Assert.True(controller.TrySetEnabled(true));
            logger.LogInformation("Normal operation");
            logger.LogDebug("Filtered diagnostic");
            controller.SetDebug(true);
            logger.LogDebug("Enabled diagnostic");
            logger.LogCritical("Terminal error");
            using var output = new MemoryStream();
            Assert.True(sink.Export(output));
            output.Position = 0;
            using var zip = new ZipArchive(output, ZipArchiveMode.Read, leaveOpen: true);
            using var log = new StreamReader(Assert.Single(zip.Entries).Open());
            var text = log.ReadToEnd();
            Assert.Contains("Normal operation", text);
            Assert.Contains("Enabled diagnostic", text);
            Assert.Contains("Terminal error", text);
            Assert.DoesNotContain("Filtered diagnostic", text);
            Assert.DoesNotContain("Disabled even", text);
            Assert.True(controller.TrySetEnabled(false));
            logger.LogWarning("After disable");
            Assert.False(Directory.Exists(Path.Combine(root.FullName, "logs")));
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public void InaccessibleLogDirectoryLeavesLoggingOffAndCanBeRetried()
    {
        var root = Directory.CreateTempSubdirectory("athan-log-blocked-");
        try
        {
            var path = Path.Combine(root.FullName, "logs");
            File.WriteAllText(path, "unrelated file");
            using var sink = new FileLogSink(root.FullName, new LogClock());
            var controller = new LoggingLevelController(new LoggingLevelSwitch(), sink,
                NullLogger<LoggingLevelController>.Instance);
            Assert.False(controller.TrySetEnabled(true));
            Assert.False(sink.Enabled);
            Assert.Equal("unrelated file", File.ReadAllText(path));
            File.Delete(path);
            Assert.True(controller.TrySetEnabled(true));
            Assert.True(sink.Enabled);
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public void ExportSkipsLinkedAndUnrelatedFiles()
    {
        var root = Directory.CreateTempSubdirectory("athan-log-export-");
        try
        {
            var logs = root.CreateSubdirectory("logs");
            var outside = Path.Combine(root.FullName, "private.txt");
            File.WriteAllText(outside, "outside the log directory");
            File.WriteAllText(Path.Combine(logs.FullName, "notes.log"), "unrelated");
            File.WriteAllText(Path.Combine(logs.FullName, "athan-example.log"), "app log");
            var link = Path.Combine(logs.FullName, "athan-link.log");
            try { File.CreateSymbolicLink(link, outside); }
            catch (Exception exception) when (exception is UnauthorizedAccessException or IOException)
            { Assert.Skip("Symbolic-link creation requires native permissions."); return; }
            using var sink = new FileLogSink(root.FullName, new LogClock());
            sink.SetEnabled(true);
            using var output = new MemoryStream();
            Assert.True(sink.Export(output));
            output.Position = 0;
            using var zip = new ZipArchive(output, ZipArchiveMode.Read);
            Assert.Equal("athan-example.log", Assert.Single(zip.Entries).FullName);
            Assert.Equal("outside the log directory", File.ReadAllText(outside));
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public void CleanupKeepsRecentLogsAndRemembersItsNextCheckAcrossRestarts()
    {
        var root = Directory.CreateTempSubdirectory("athan-retention-test-");
        try
        {
            var clock = new LogClock();
            var logs = root.CreateSubdirectory("logs").FullName;
            var expired = WriteLog("athan-expired.log", 8);
            var boundary = WriteLog("athan-boundary.log", 7);
            var recent = WriteLog("athan-recent.log", 1);
            var unrelated = WriteLog("another-app.log", 30);

            using (var sink = new FileLogSink(root.FullName, clock))
            {
                sink.SetEnabled(true);
                clock.Advance(0);
                Assert.False(File.Exists(expired));
                Assert.True(File.Exists(boundary));
                Assert.True(File.Exists(recent));
            }

            using var restarted = new FileLogSink(root.FullName, clock);
            clock.Advance(1);
            restarted.SetEnabled(true);
            clock.Advance(0);
            Assert.True(File.Exists(boundary));
            clock.Advance(5);
            Assert.True(File.Exists(boundary));
            clock.Advance(1);
            Assert.False(File.Exists(boundary));
            Assert.False(File.Exists(recent));
            Assert.True(File.Exists(unrelated));

            string WriteLog(string name, int age)
            {
                var path = Path.Combine(logs, name);
                File.WriteAllText(path, "test");
                File.SetLastWriteTimeUtc(path, clock.GetUtcNow().UtcDateTime.AddDays(-age));
                return path;
            }
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public void ChangingCleanupPolicyRearmsTimerAndZeroCancelsIt()
    {
        var root = Directory.CreateTempSubdirectory("athan-retention-settings-");
        try
        {
            var clock = new LogClock();
            using var sink = new FileLogSink(root.FullName, clock);
            var controller = new LoggingLevelController(new LoggingLevelSwitch(), sink,
                NullLogger<LoggingLevelController>.Instance);
            controller.ConfigureCleanup(0, 10);
            sink.SetEnabled(true);
            var oldLog = Path.Combine(root.FullName, "logs", "athan-old.log");
            File.WriteAllText(oldLog, "test");
            File.SetLastWriteTimeUtc(oldLog, clock.GetUtcNow().UtcDateTime.AddDays(-8));
            clock.Advance(7);
            Assert.True(File.Exists(oldLog));
            Assert.Null(clock.Due);
            controller.ConfigureCleanup(2, 20);
            clock.Advance(0);
            Assert.True(File.Exists(oldLog));
            controller.ConfigureCleanup(2, 1);
            clock.Advance(0);
            Assert.True(File.Exists(oldLog));
            clock.Advance(2);
            Assert.False(File.Exists(oldLog));
            sink.SetEnabled(false);
            Assert.Null(clock.Due);
            Assert.False(Directory.Exists(Path.GetDirectoryName(oldLog)));
        }
        finally { root.Delete(recursive: true); }
    }

    [Theory]
    [InlineData("valid")]
    [InlineData("damaged")]
    [InlineData("future")]
    public void RestartCleansOverdueLogsIncludingLegacyOutput(string markerState)
    {
        var root = Directory.CreateTempSubdirectory("athan-retention-catchup-");
        try
        {
            var clock = new LogClock();
            using (var original = new FileLogSink(root.FullName, clock))
            {
                original.SetEnabled(true);
                clock.Advance(0);
            }
            var expired = WriteLog("logs", "athan-expired.log");
            var legacy = WriteLog("Logs", "athan-legacy.log");
            var unrelated = WriteLog("logs", "notes.log");
            clock.Advance(8);
            var fresh = WriteLog("logs", "athan-fresh.log");
            var marker = Path.Combine(root.FullName, "logs", "athan-cleanup.utc");
            if (markerState == "damaged") File.WriteAllText(marker, "invalid marker");
            if (markerState == "future")
                File.WriteAllText(marker, clock.GetUtcNow().AddYears(1).UtcTicks.ToString(System.Globalization.CultureInfo.InvariantCulture));

            var diagnostics = new RecordingLogger<LoggingLevelController>();
            using var restarted = new FileLogSink(root.FullName, clock);
            var controller = new LoggingLevelController(new LoggingLevelSwitch(), restarted, diagnostics);
            controller.ConfigureCleanup(7, 7);
            controller.SetEnabled(true);
            clock.Advance(0);

            Assert.False(File.Exists(expired));
            Assert.False(File.Exists(legacy));
            Assert.True(File.Exists(unrelated));
            Assert.True(File.Exists(fresh));
            Assert.Equal(clock.GetUtcNow().AddDays(7), clock.Due);
            Assert.Single(diagnostics.Entries, entry => entry.Message == "Removed 2 expired app logs");

            string WriteLog(string directory, string name)
            {
                var path = Path.Combine(root.CreateSubdirectory(directory).FullName, name);
                File.WriteAllText(path, "test");
                File.SetLastWriteTimeUtc(path, clock.GetUtcNow().UtcDateTime);
                return path;
            }
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public void DisablingLoggingClosesAndDeletesOnlyAppLogs()
    {
        var root = Directory.CreateTempSubdirectory("athan-logging-test-").FullName;
        try
        {
            using var sink = new FileLogSink(root);
            sink.SetEnabled(true);
            using var logger = new LoggerConfiguration().WriteTo.Sink(sink).CreateLogger();
            logger.Information("A test event");
            var logs = Path.Combine(root, "logs");
            Assert.NotEmpty(Directory.EnumerateFiles(logs, "athan-*.log"));
            sink.SetEnabled(false);
            Assert.False(Directory.Exists(logs));

            Directory.CreateDirectory(logs);
            File.WriteAllText(Path.Combine(logs, "notes.txt"), "user file");
            File.WriteAllText(Path.Combine(logs, "athan-old.log"), "old app log");
            sink.SetEnabled(false);
            Assert.False(File.Exists(Path.Combine(logs, "athan-old.log")));
            Assert.True(File.Exists(Path.Combine(logs, "notes.txt")));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void LinuxAndMacLoginEntriesQuotePathsWithoutShells()
    {
        const string path = "/Applications/Athan & Time/AthanTime.Net";
        var desktop = LoginStartupService.BuildLinuxDesktopEntry(path);
        Assert.Contains("Exec=\"/Applications/Athan & Time/AthanTime.Net\" --start-minimized", desktop);
        Assert.DoesNotContain("sh -c", desktop, StringComparison.OrdinalIgnoreCase);
        var plist = XDocument.Parse(LoginStartupService.BuildMacLaunchAgent(path));
        Assert.Contains(path, plist.Descendants("string").Select(item => item.Value));
        Assert.Contains("--start-minimized", plist.Descendants("string").Select(item => item.Value));
        Assert.Equal("\"C:\\Program Files\\Athan Time\\AthanTime.Net.exe\" --start-minimized",
            LoginStartupService.BuildWindowsRunValue(@"C:\Program Files\Athan Time\AthanTime.Net.exe"));
    }

    private sealed class LogClock : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 11, 28, 12, 0, 0, TimeSpan.Zero);
        private ManualTimer? _timer;
        public DateTimeOffset? Due => _timer?.Due;
        public override DateTimeOffset GetUtcNow() => _now;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            _timer = new ManualTimer(this, () => callback(state));
            _timer.Change(dueTime, period);
            return _timer;
        }

        public void Advance(int days)
        {
            _now = _now.AddDays(days);
            _timer?.FireIfDue();
        }

        private sealed class ManualTimer(LogClock clock, Action callback) : ITimer
        {
            public DateTimeOffset? Due { get; private set; }
            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                Assert.Equal(Timeout.InfiniteTimeSpan, period);
                Due = dueTime == Timeout.InfiniteTimeSpan ? null : clock.GetUtcNow() + dueTime;
                return true;
            }

            public void FireIfDue()
            {
                if (Due > clock.GetUtcNow() || Due is null) return;
                Due = null;
                callback();
            }

            public void Dispose() => Due = null;
            public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
        }
    }
}
