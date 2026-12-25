using AthanTime.Net.Models;
using AthanTime.Net.Services;
using AthanTime.Net.ViewModels;
using Microsoft.Extensions.Logging;

namespace AthanTime.Tests;

/// <summary>Constructor-injected application services with deterministic clock/audio/settings boundaries.</summary>
public sealed class ViewModelHarness(IPrayerConventionRepository conventions, ILocationRepository locations,
    ILocalizationService localization, IHijriDateService hijri, ManualLocationService manual,
    ILogger<MainViewModel> logger, DefaultAdhkarRepository defaultAdhkar, LoggingLevelController loggingLevel,
    ILoginStartupService loginStartup, AdhkarScheduler adhkar, TextAdhkarScheduler textAdhkar, TimeZoneService timeZones)
{
    public TestClock Clock { get; } = new();
    public MemorySettings Settings { get; } = new();
    public RecordingAudio Audio { get; } = new();
    public CountingCalculator Calculator { get; } = new();

    /// <summary>Creates the screen without starting the clock; an optional controlled repository exercises search concurrency.</summary>
    public MainViewModel Create(ILocationRepository? locationRepository = null, IPrayerCalculator? calculator = null,
        IMovementBreakRepository? movementRepository = null, TimeZoneService? zoneService = null,
        ReleaseChecker? releaseChecker = null, ILogger<MainViewModel>? viewLogger = null,
        AdhkarRecordingFolder? adhkarFolder = null) =>
        new(calculator ?? Calculator, conventions,
        locationRepository ?? locations, localization, hijri, Settings,
        viewLogger ?? logger, zoneService is null ? manual : new ManualLocationService(zoneService), Audio, adhkar, Clock,
        textAdhkar, defaultAdhkar, loggingLevel, loginStartup, zoneService ?? timeZones,
        movementRepository ?? new MemoryMovementRepository(), new MovementBreakScheduler(), releaseChecker,
        adhkarFolder: adhkarFolder);
}

/// <summary>Isolates movement preferences from real profiles and counts database boundaries.</summary>
public sealed class MemoryMovementRepository : IMovementBreakRepository
{
    public MovementBreakPreferences Value { get; set; } = new()
    {
        Practices = [new("first", new Dictionary<string, string> { ["en"] = "Rest your hands.", ["ar"] = "أرح يديك." }),
            new("second", new Dictionary<string, string> { ["en"] = "Stand comfortably." })]
    };
    public int Loads { get; private set; }
    public int Saves { get; private set; }
    public int Exports { get; private set; }
    public int Imports { get; private set; }
    public MovementBreakPreferences? ExportValue { get; private set; }
    public MovementBreakPreferences? ImportValue { get; set; }
    public bool Fail { get; set; }
    /// <inheritdoc />
    public MovementBreakPreferences Load() { Loads++; if (Fail) throw new IOException("Test storage failure"); return Value; }
    /// <inheritdoc />
    public void Save(MovementBreakPreferences preferences) { Saves++; if (Fail) throw new IOException("Test storage failure"); Value = preferences; }
    /// <inheritdoc />
    public void Export(MovementBreakPreferences preferences, string path) { Exports++; if (Fail) throw new IOException("Test storage failure"); ExportValue = preferences; }
    /// <inheritdoc />
    public MovementBreakPreferences ReadImport(string path) { Imports++; if (Fail) throw new IOException("Test storage failure"); return ImportValue ?? Value; }
}

/// <summary>Deterministic UTC test clock.</summary>
public sealed class TestClock : TimeProvider
{
    public ManualDeadlineTimer? ReminderTimer { get; private set; }
    /// <inheritdoc />
    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        ReminderTimer = new ManualDeadlineTimer(callback, state);
        ReminderTimer.Change(dueTime, period);
        return ReminderTimer;
    }
    public DateTimeOffset Now { get; set; } = new(2026, 9, 26, 10, 0, 0, TimeSpan.Zero);
    /// <inheritdoc />
    public override DateTimeOffset GetUtcNow() => Now;
}

/// <summary>Lets tests deliver a one-shot callback independently of the display clock.</summary>
public sealed class ManualDeadlineTimer(TimerCallback callback, object? state) : ITimer
{
    public TimeSpan Delay { get; private set; }
    public bool Disposed { get; private set; }
    public bool Change(TimeSpan dueTime, TimeSpan period)
    {
        Assert.Equal(Timeout.InfiniteTimeSpan, period);
        Delay = dueTime;
        return !Disposed;
    }
    public void Fire() => callback(state);
    public void Dispose() => Disposed = true;
    public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
}

/// <summary>Mutable in-memory JSON model boundary, without writing the user's actual profile.</summary>
public sealed class MemorySettings : ISettingsService
{
    public AppSettings Value { get; } = new()
    {
        LocationId = "manual-test",
        UseAutomaticConvention = false,
        SavedLocations = [new("manual-test", "Test place", "", 33.56, 35.37, "Etc/UTC")],
        PrayerNotifications = Enum.GetValues<Prayer>().ToDictionary(prayer => prayer, _ => new PrayerNotificationSettings())
    };
    public int Saves { get; private set; }
    public int ProfileLoads { get; private set; }
    /// <inheritdoc />
    public string StatusKey { get; private set; } = "";
    /// <inheritdoc />
    public event EventHandler? StatusChanged;
    /// <summary>Reports a deterministic storage outcome without accessing the filesystem.</summary>
    public void ReportStatus(string key) { StatusKey = key; StatusChanged?.Invoke(this, EventArgs.Empty); }
    /// <inheritdoc />
    public AppSettings Load() { ProfileLoads++; return Value; }
    /// <inheritdoc />
    public void Save(AppSettings settings) => Saves++;
    /// <inheritdoc />
    public bool ExportBackup(AppSettings settings, MovementBreakPreferences? movement, string section, string path) => true;
    public SettingsBackup? ReadBackup(AppSettings current, string section, string path) => null;
}

/// <summary>Records playback requests without opening a sound device.</summary>
public sealed class RecordingAudio : IAudioPlayer
{
    public bool IsBusy { get; set; }
    public List<string> Played { get; } = [];
    public event EventHandler<string>? StatusChanged;
    /// <inheritdoc />
    public Task PlayAsync(string path, int volume, bool interrupt = true)
    {
        if (!interrupt && IsBusy) return Task.CompletedTask;
        Played.Add(path); IsBusy = true;
        StatusChanged?.Invoke(this, "AudioPlaying");
        return Task.CompletedTask;
    }
    /// <inheritdoc />
    public Task StopAsync() { IsBusy = false; return Task.CompletedTask; }
}

/// <summary>Counts calculation calls and supplies simple located dates to exercise scheduling, not astronomy.</summary>
public sealed class CountingCalculator : IPrayerCalculator
{
    public int Calls { get; private set; }
    public TimeOnly Fajr { get; set; } = new(5, 0);
    public TimeOnly Isha { get; set; } = new(20, 0);
    /// <inheritdoc />
    public DailyPrayerTimes Calculate(DateOnly date, LocationInfo location, CalculationMethod method,
        AsrJuristic asr, HighLatitudeRule highLatitudeRule, IReadOnlyDictionary<Prayer, int>? adjustments = null,
        SummerTimeSettings? summerTime = null)
    {
        Calls++;
        TimeOnly[] times = [Fajr, new(6, 0), new(12, 0), new(15, 0), new(18, 0), Isha];
        return new(date, Enum.GetValues<Prayer>().Select((prayer, index) => new PrayerTime(prayer,
            date.ToDateTime(times[index]).AddMinutes(adjustments?.GetValueOrDefault(prayer) ?? 0))).ToArray(),
            date.ToDateTime(new TimeOnly(23, 30)), 160);
    }
}

/// <summary>In-memory login registration so tests never modify an OS profile.</summary>
public sealed class FakeLoginStartupService : ILoginStartupService
{
    public bool Enabled { get; private set; }
    /// <inheritdoc />
    public bool IsEnabled() => Enabled;
    /// <inheritdoc />
    public void SetEnabled(bool enabled) => Enabled = enabled;
}
