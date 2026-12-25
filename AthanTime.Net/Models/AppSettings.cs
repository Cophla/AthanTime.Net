namespace AthanTime.Net.Models;

/// <summary>JSON preferences for calculations, per-location corrections and independent prayer/sunrise reminders.</summary>
public sealed class AppSettings
{
    public const int DefaultReadingHighlightSpeed = 12;
    public const int MinimumReadingHighlightSpeed = 2;
    public const int MaximumReadingHighlightSpeed = 20;
    public const int DefaultLogCleanupDays = 7;
    public const int MaximumLogCleanupIntervalDays = 30;
    public const int MaximumLogRetentionDays = 365;

    public int SchemaVersion { get; set; } = 6;
    public string LocationId { get; set; } = "geonames-276781";
    public string Language { get; set; } = "en";
    /// <summary>Only new regional defaults require confirmation; missing legacy fields remain confirmed.</summary>
    public bool LocationNeedsConfirmation { get; set; }
    public bool UseAutomaticConvention { get; set; } = true;
    public string MethodId { get; set; } = "MWL";
    public AsrJuristic AsrJuristic { get; set; } = AsrJuristic.Standard;
    public HighLatitudeRule HighLatitudeRule { get; set; } = HighLatitudeRule.AngleBased;
    public bool Use24HourClock { get; set; }
    public bool UseDarkMode { get; set; }
    /// <summary>Highlight pace from 2 to 20. The default gives about 90 words per minute.</summary>
    public int ReadingHighlightSpeed { get; set; } = DefaultReadingHighlightSpeed;
    public bool StartMinimized { get; set; }
    public bool StartOnLogin { get; set; }
    /// <summary>Enables anonymous background release checks. A newer app version restores the default.</summary>
    public bool NotifyAboutUpdates { get; set; } = true;
    /// <summary>The latest installed version that applied the background-check default to this profile.</summary>
    public string? UpdateCheckDefaultsVersion { get; set; }
    /// <summary>Limits background checks across app restarts, including when GitHub cannot be reached.</summary>
    public DateTimeOffset? LastUpdateCheckUtc { get; set; }
    /// <summary>Suppresses repeat automatic notices for the same version on this device.</summary>
    public string? LastNotifiedUpdateVersion { get; set; }
    public bool CloseToTray { get; set; } = true;
    public bool NotificationsEnabled { get; set; } = true;
    public bool PrayerAudioEnabled { get; set; } = true;
    public DateTimeOffset? NotificationsPausedUntilUtc { get; set; }
    public int NotificationPauseMinutes { get; set; } = 60;
    public bool DebugLoggingEnabled { get; set; }
    public bool LoggingEnabled { get; set; } = true;
    /// <summary>Days between automatic log cleanups. Zero disables automatic cleanup.</summary>
    public int LogCleanupIntervalDays { get; set; } = DefaultLogCleanupDays;
    /// <summary>Minimum age in days a log must exceed before automatic deletion.</summary>
    public int LogRetentionDays { get; set; } = DefaultLogCleanupDays;
    /// <summary>Per-event reminder choices; the persisted Sunrise key identifies a time marker, not a prayer.</summary>
    public Dictionary<Prayer, PrayerNotificationSettings> PrayerNotifications { get; set; } = [];
    public int HijriAdjustment { get; set; }
    public Dictionary<Prayer, int> MinuteAdjustments { get; set; } = [];
    /// <summary>Explicit user corrections per location; MinuteAdjustments is the active location's copy.</summary>
    public Dictionary<string, Dictionary<Prayer, int>> LocationMinuteAdjustments { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Bounded UTC reminder identities prevent duplicate notifications after restart or clock reversal.</summary>
    public List<string> RecentPrayerAlerts { get; set; } = [];
    public List<LocationInfo> SavedLocations { get; set; } = [];
    public int AudioVolume { get; set; } = 80;
    public AdhkarSettings Adhkar { get; set; } = new();
    public TextAdhkarSettings TextAdhkar { get; set; } = new();
    /// <summary>Explicit daylight-saving overrides by IANA zone; missing entries use automatic rules.</summary>
    public Dictionary<string, SummerTimeSettings> SummerTimeOverrides { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>Automatic IANA rules, or an explicit user-selected seasonal clock adjustment.</summary>
public sealed class SummerTimeSettings
{
    public bool Automatic { get; set; } = true;
    public bool Enabled { get; set; }
    public int AdjustmentMinutes { get; set; } = 60;
    /// <summary>When automatic is off, follow the user's annual dates instead of forcing a constant state.</summary>
    public bool UseCustomSchedule { get; set; }
    public SummerTimeRule Start { get; set; } = new() { Month = 3, Hour = 2 };
    public SummerTimeRule End { get; set; } = new() { Month = 10, Hour = 3 };
}

/// <summary>A yearly Gregorian calendar day or first/second/third/fourth/last weekday, at local time before the change.</summary>
public sealed class SummerTimeRule
{
    public int Month { get; set; } = 3;
    public bool UseWeekday { get; set; } = true;
    public int Day { get; set; } = 1;
    /// <summary>1–4 selects the nth weekday; 5 selects the last, even in a four-occurrence month.</summary>
    public int Occurrence { get; set; } = 5;
    public DayOfWeek Weekday { get; set; } = DayOfWeek.Sunday;
    public int Hour { get; set; } = 2;
    public int Minute { get; set; }
}

/// <summary>Independent before/at/after and audio choices for one prayer or optional sunrise reminder.</summary>
public sealed class PrayerNotificationSettings
{
    public bool NotifyBefore { get; set; } = true;
    public int MinutesBefore { get; set; } = 15;
    public bool NotifyAtTime { get; set; } = true;
    public bool NotifyAfter { get; set; }
    public int MinutesAfter { get; set; } = 5;
    public bool AudioEnabled { get; set; }
    public string AudioPath { get; set; } = "";
}

/// <summary>Plays one local recording per interval, in list order or randomly.</summary>
public sealed class AdhkarSettings
{
    public bool Enabled { get; set; }
    public bool RandomOrder { get; set; }
    public int IntervalMinutes { get; set; } = 30;
    public List<string> AudioFiles { get; set; } = [.. Services.BundledAudio.AdhkarFiles];

    /// <summary>Playlist paths excluded from scheduled playback.</summary>
    public HashSet<string> DisabledAudioFiles { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>Shows one text, closes it after the reading duration, then waits before the next text.</summary>
public sealed class TextAdhkarSettings
{
    public bool Enabled { get; set; }
    /// <summary>Bundled reading language. Older profiles follow the app language until a choice is saved.</summary>
    public string? Language { get; set; }
    public int DisplaySeconds { get; set; } = 5;
    public int PauseMinutes { get; set; } = 30;
    public Dictionary<AdhkarCategory, AdhkarCategorySettings> Categories { get; set; } = CreateCategories();

    [System.Text.Json.Serialization.JsonPropertyName("texts")]
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? LegacyTexts { get; set; }

    internal static Dictionary<AdhkarCategory, AdhkarCategorySettings> CreateCategories() => new()
    {
        [AdhkarCategory.General] = new(),
        [AdhkarCategory.Morning] = new() { Start = new(4, 0), End = new(12, 0) },
        [AdhkarCategory.Evening] = new() { Start = new(16, 0) },
        [AdhkarCategory.Personalized] = new() { Enabled = false }
    };
}

/// <summary>Identifies the bundled groups and the separate group for personal readings.</summary>
public enum AdhkarCategory
{
    General,
    Morning,
    Evening,
    Travel, // Legacy JSON key retained for existing profiles and backups.
    Personalized
}

/// <summary>Defines one daily window in the selected city's time and an optional custom list.</summary>
public sealed class AdhkarCategorySettings
{
    public bool Enabled { get; set; } = true;
    public TimeOnly Start { get; set; }
    public TimeOnly End { get; set; }
    public List<string> Texts { get; set; } = [];

    /// <summary>Tests a start-inclusive, end-exclusive window. Matching times mean all day.</summary>
    public bool IsActive(TimeOnly time) => Enabled && (Start < End
        ? time >= Start && time < End
        : time >= Start || time < End);
}
