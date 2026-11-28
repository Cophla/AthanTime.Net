using System.Xml.Linq;
using System.IO.Compression;
using AthanTime.Net.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Serilog;
using Serilog.Core;

namespace AthanTime.Tests;

/// <summary>Exercises log deletion and portable login-entry rendering without touching a real user profile.</summary>
public sealed class LoggingAndStartupTests
{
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
            Assert.False(Directory.Exists(Path.Combine(root.FullName, "Logs")));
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
            Assert.False(Directory.Exists(Path.Combine(root.FullName, "Logs")));
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public void InaccessibleLogDirectoryLeavesLoggingOffAndCanBeRetried()
    {
        var root = Directory.CreateTempSubdirectory("athan-log-blocked-");
        try
        {
            var path = Path.Combine(root.FullName, "Logs");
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
            var logs = root.CreateSubdirectory("Logs");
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
            var logs = root.CreateSubdirectory("Logs").FullName;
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
            var oldLog = Path.Combine(root.FullName, "Logs", "athan-old.log");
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
            var logs = Path.Combine(root, "Logs");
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
