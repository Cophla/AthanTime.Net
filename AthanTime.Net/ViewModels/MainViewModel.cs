using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using AthanTime.Net.Models;
using AthanTime.Net.Services;
using Microsoft.Extensions.Logging;

namespace AthanTime.Net.ViewModels;

/// <summary>Represents one labeled value in a settings selector.</summary>
public sealed class SelectOption<T>(T value, string label) : INotifyPropertyChanged
{
    public T Value { get; } = value;
    public string Label { get; private set; } = label;
    public event PropertyChangedEventHandler? PropertyChanged;
    /// <summary>Changes the caption without replacing the selected option.</summary>
    public void Translate(string label)
    {
        Label = label;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Label)));
    }
}

/// <summary>Represents one localized offline place-search result.</summary>
public sealed record LocationResult(LocationInfo Location, string Title, string Subtitle);

/// <summary>Represents one displayed prayer or Shoroq/sunrise schedule row.</summary>
public sealed record PrayerRow(string Name, string Time, string Status, double Emphasis);

/// <summary>Identifies when a configured reminder occurs relative to a scheduled prayer or sunrise.</summary>
public enum PrayerAlertMoment { Before, AtTime, After }

/// <summary>Contains localized popup text and audio availability for a prayer or sunrise reminder.</summary>
public sealed record PrayerAlert(
    PrayerAlertMoment Moment,
    string Title,
    string Message,
    string PrayerName,
    string Time,
    string LocationName,
    string DismissLabel,
    bool HasAudio = false);

/// <summary>Provides editable reminder settings and event-specific captions for one prayer or sunrise row.</summary>
public sealed class PrayerNotificationRow : INotifyPropertyChanged
{
    private readonly PrayerNotificationSettings _settings;
    private readonly Action _save;

    /// <summary>Creates one localized row backed by the user's JSON settings.</summary>
    public PrayerNotificationRow(
        Prayer prayer,
        string prayerName,
        string beforeLabel,
        string atTimeLabel,
        string afterLabel,
        string atTimeDescription,
        PrayerNotificationSettings settings,
        Action save)
    {
        Prayer = prayer;
        PrayerName = prayerName;
        BeforeLabel = beforeLabel;
        AtTimeLabel = atTimeLabel;
        AfterLabel = afterLabel;
        AtTimeDescription = atTimeDescription;
        _settings = settings;
        _save = save;
    }

    /// <summary>Raised when an editable reminder value changes.</summary>
    public event PropertyChangedEventHandler? PropertyChanged;

    public Prayer Prayer { get; }
    public string PrayerName { get; private set; }
    public string BeforeLabel { get; private set; }
    public string AtTimeLabel { get; private set; }
    public string AfterLabel { get; private set; }
    /// <summary>Explains the displayed event time without describing sunrise as a prayer.</summary>
    public string AtTimeDescription { get; private set; }
    public bool AudioEnabled { get => _settings.AudioEnabled; set => _set(_settings.AudioEnabled, value, result => _settings.AudioEnabled = result); }
    public string AudioPath { get => _settings.AudioPath; set => _set(_settings.AudioPath, value, result => _settings.AudioPath = result); }
    public string AudioFileName => Path.GetFileName(string.IsNullOrWhiteSpace(AudioPath) ? BundledAudio.Athan : AudioPath);

    /// <summary>Updates translations without replacing a bound row or changing its settings.</summary>
    public void Translate(string name, string before, string atTime, string after, string atTimeDescription)
    {
        PrayerName = name; BeforeLabel = before; AtTimeLabel = atTime; AfterLabel = after;
        AtTimeDescription = atTimeDescription;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
    }
    public bool NotifyBefore { get => _settings.NotifyBefore; set => _set(_settings.NotifyBefore, value, result => _settings.NotifyBefore = result); }
    public int MinutesBefore { get => _settings.MinutesBefore; set => _set(_settings.MinutesBefore, Math.Clamp(value, 1, 180), result => _settings.MinutesBefore = result); }
    public bool NotifyAtTime { get => _settings.NotifyAtTime; set => _set(_settings.NotifyAtTime, value, result => _settings.NotifyAtTime = result); }
    public bool NotifyAfter { get => _settings.NotifyAfter; set => _set(_settings.NotifyAfter, value, result => _settings.NotifyAfter = result); }
    public int MinutesAfter { get => _settings.MinutesAfter; set => _set(_settings.MinutesAfter, Math.Clamp(value, 1, 180), result => _settings.MinutesAfter = result); }

    private void _set<T>(T current, T value, Action<T> assign, [CallerMemberName] string? property = null)
    {
        if (current is string first && value is string second
            ? first.Equals(second, StringComparison.OrdinalIgnoreCase)
            : EqualityComparer<T>.Default.Equals(current, value)) return;
        assign(value);
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
        if (property == nameof(AudioPath)) PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(AudioFileName)));
        _save();
    }
}

/// <summary>Coordinates application state for the main prayer-time window.</summary>
public sealed partial class MainViewModel : INotifyPropertyChanged, IDisposable
{
    private readonly IPrayerCalculator _prayerCalculator;
    private readonly IPrayerConventionRepository _prayerConventionRepository;
    private readonly ILocationRepository _locationRepository;
    private readonly ILocalizationService _localizationService;
    private readonly IHijriDateService _hijriDateService;
    private readonly ISettingsService _settingsService;
    private readonly ILogger<MainViewModel> _logger;
    private readonly DispatcherTimer _timer;
    private ITimer? _reminderTimer;
    private DateTimeOffset? _nextReminderUtc;
    private readonly TimeProvider _timeProvider;
    private readonly Dictionary<DateOnly, DailyPrayerTimes> _scheduleCache = [];
    private NodaTime.DateTimeZone _timeZone = NodaTime.DateTimeZone.Utc;
    private readonly TimeZoneService _timeZones;
    private string _lastTrayText = "";
    private (DateOnly Date, Prayer Prayer, bool Tomorrow)? _lastRowKey;
    private bool _disposed;
    private AppSettings _settings;
    private LocationInfo _location;
    private DateOnly _selectedDate;
    private string _currentClock = "";
    private string _nextPrayerName = "";
    private string _nextPrayerTime = "";
    private string _countdown = "";
    private double _dayProgress;
    private string _searchText = "";
    private int _searchRevision;
    private Task _searchTask = Task.CompletedTask;
    private (int Revision, string Query, string Language)? _pendingSearch;
    private IReadOnlyList<LocationResult> _searchResults = [];
    private IReadOnlyList<PrayerRow> _prayerRows = [];
    private IReadOnlyList<SelectOption<AsrJuristic>> _asrOptions = [];
    private IReadOnlyList<SelectOption<CalculationMethod>> _methodOptions = [];
    private IReadOnlyList<SelectOption<HighLatitudeRule>> _highLatitudeOptions = [];
    private IReadOnlyList<PrayerNotificationRow> _notificationRows = [];
    private DailyPrayerTimes? _daily;
    private DailyPrayerTimes? _currentDaily;
    private readonly HashSet<string> _raisedAlertKeys = new(StringComparer.OrdinalIgnoreCase);
    private DateTimeOffset? _lastTickUtc;
    private DateTimeOffset? _reminderNotBeforeUtc;
    private readonly DefaultAdhkarRepository _defaultAdhkar;
    private readonly LoggingLevelController _loggingLevel;
    private readonly ILoginStartupService _loginStartup;
    private bool _loginStartupError;
    private bool _loggingError;
    private int? _lastSummerTimeMinutes;
    private bool? _lastSummerPreviewEnabled;
    private string _settingsActionStatusKey = "";

    /// <summary>Creates the view model from services supplied by dependency injection.</summary>
    public MainViewModel(
        IPrayerCalculator prayerCalculator,
        IPrayerConventionRepository prayerConventionRepository,
        ILocationRepository locationRepository,
        ILocalizationService localizationService,
        IHijriDateService hijriDateService,
        ISettingsService settingsService,
        ILogger<MainViewModel> logger,
        ManualLocationService manualLocations,
        IAudioPlayer audioPlayer,
        AdhkarScheduler adhkarScheduler,
        TimeProvider timeProvider,
        TextAdhkarScheduler textAdhkarScheduler,
        DefaultAdhkarRepository defaultAdhkar,
        LoggingLevelController loggingLevel,
        ILoginStartupService loginStartup,
        TimeZoneService timeZones,
        IMovementBreakRepository movementRepository,
        MovementBreakScheduler movementScheduler,
        ReleaseChecker? releaseChecker = null,
        Lazy<AppSettings>? startupSettings = null,
        AdhkarRecordingFolder? adhkarFolder = null)
    {
        _prayerCalculator = prayerCalculator;
        _prayerConventionRepository = prayerConventionRepository;
        _locationRepository = locationRepository;
        _localizationService = localizationService;
        _hijriDateService = hijriDateService;
        _settingsService = settingsService;
        _logger = logger;
        _manualLocations = manualLocations;
        _audioPlayer = audioPlayer;
        _adhkarFolder = adhkarFolder;
        _adhkarScheduler = adhkarScheduler;
        _timeProvider = timeProvider;
        _releaseChecker = releaseChecker;
        _textAdhkarScheduler = textAdhkarScheduler;
        _defaultAdhkar = defaultAdhkar;
        _loggingLevel = loggingLevel;
        _loggingError = loggingLevel.StorageFailed;
        _loginStartup = loginStartup;
        _timeZones = timeZones;
        _computerTimeZone = new(timeZones.GetSystemZoneId);
        _settings = startupSettings?.Value ?? _settingsService.Load();
        _movementRepository = movementRepository;
        _movementScheduler = movementScheduler;
        _movementEditorLanguage = Languages.FirstOrDefault(item => item.Code.Equals(_settings.Language, StringComparison.OrdinalIgnoreCase)) ?? Languages[0];
        _reloadMovementBreaks(startup: true);
        _raisedAlertKeys.UnionWith(_settings.RecentPrayerAlerts);
        _location = _settings.SavedLocations.FirstOrDefault(item => item.Id.Equals(_settings.LocationId, StringComparison.OrdinalIgnoreCase))
            ?? _locationRepository.Get(_settings.LocationId);
        _selectedSavedLocation = _settings.SavedLocations.FirstOrDefault(item => item.Id.Equals(_location.Id, StringComparison.OrdinalIgnoreCase));
        _updateTimeZone();
        _loadLocationAdjustments();
        SummerTimeStartEditor = new(() => SummerDraft.Start, _changeSummerRule, _t);
        SummerTimeEndEditor = new(() => SummerDraft.End, _changeSummerRule, _t);
        _audioPlayer.StatusChanged += _onAudioStatusChanged;
        _settingsService.StatusChanged += _onSettingsStatusChanged;
        _rebuildLocalizedCollections();
        _applyAutomaticConvention();
        _selectedDate = DateOnly.FromDateTime(_locationNow());
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += (_, _) => Tick();
        RefreshAdhkarRecordings();
        _refreshAll();
        _logger.LogInformation("Main view initialized; city confirmation required: {ConfirmationRequired}",
            _settings.LocationNeedsConfirmation);
    }

    /// <summary>Raised when a bound property changes.</summary>
    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Raised when the tray tooltip should be refreshed.</summary>
    public event EventHandler<string>? TrayTextChanged;

    /// <summary>Raised once when a configured before/at/after prayer or sunrise reminder is due.</summary>
    public event EventHandler<PrayerAlert>? PrayerDue;

    /// <summary>Raised when a global pause begins so visible reminder windows can close.</summary>
    public event EventHandler? NotificationsPausedChanged;

    public IReadOnlyList<LanguageOption> Languages => LocalizationService.Languages;
    /// <summary>Localized method captions with stable calculation identities.</summary>
    public IReadOnlyList<SelectOption<CalculationMethod>> MethodOptions => _methodOptions;
    /// <summary>Maps the selected UI option to the unchanged calculation preset.</summary>
    public SelectOption<CalculationMethod> SelectedMethodOption
    {
        get => _methodOptions.First(option => option.Value == SelectedMethod);
        set { if (value is not null) SelectedMethod = value.Value; }
    }
    public IReadOnlyList<SelectOption<AsrJuristic>> AsrOptions => _asrOptions;
    public IReadOnlyList<SelectOption<HighLatitudeRule>> HighLatitudeOptions => _highLatitudeOptions;
    public IReadOnlyList<PrayerNotificationRow> NotificationRows => _notificationRows;
    /// <summary>Looks up new UI captions with the normal English fallback.</summary>
    public string this[string key] => _t(key);

    /// <summary>Starts the display and reminder timers after the desktop is ready.</summary>
    public void Start()
    {
        if (_disposed || _timer.IsEnabled) return;
        _backgroundUpdateStartUtc = _timeProvider.GetUtcNow().AddSeconds(15);
        _reminderTimer = _timeProvider.CreateTimer(_queueReminderCheck, null,
            Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        _nextReminderUtc = null;
        _timer.Start();
        Tick();
    }

    // The worker only wakes the dispatcher. Settings, alert history and UI events have one owner.
    private void _queueReminderCheck(object? state) =>
        Dispatcher.UIThread.Post(_onReminderDeadline, DispatcherPriority.Send);

    private void _onReminderDeadline()
    {
        if (_disposed) return;
        // A timer can wake early or after its schedule was edited. Recheck UTC before dispatch.
        _nextReminderUtc = null;
        Tick();
    }

    public LanguageOption SelectedLanguage
    {
        get => Languages.FirstOrDefault(x => x.Code.Equals(_settings.Language, StringComparison.OrdinalIgnoreCase)) ?? Languages[0];
        set
        {
            if (value is null || value.Code.Equals(_settings.Language, StringComparison.OrdinalIgnoreCase)) return;
            _settings.Language = value.Code;
            _invalidateAdhkarRotation();
            _refreshMovementTexts();
            DismissMovementBreak();
            _rebuildLocalizedCollections();
            _saveAndRefresh(localizationChanged: true);
        }
    }

    public CalculationMethod SelectedMethod
    {
        get => CalculationMethod.Find(_settings.MethodId);
        set
        {
            if (value is null || value.Id.Equals(_settings.MethodId, StringComparison.OrdinalIgnoreCase)) return;
            _settings.UseAutomaticConvention = false;
            _settings.MethodId = value.Id;
            _saveAndRefresh();
        }
    }

    public SelectOption<AsrJuristic> SelectedAsr
    {
        get => AsrOptions.First(x => x.Value == _settings.AsrJuristic);
        set
        {
            if (value is null || value.Value == _settings.AsrJuristic) return;
            _settings.UseAutomaticConvention = false;
            _settings.AsrJuristic = value.Value;
            _saveAndRefresh();
        }
    }

    public SelectOption<HighLatitudeRule> SelectedHighLatitude
    {
        get => HighLatitudeOptions.FirstOrDefault(x => x.Value == _settings.HighLatitudeRule)
            ?? HighLatitudeOptions[0];
        set
        {
            if (value is null || value.Value == _settings.HighLatitudeRule) return;
            _settings.UseAutomaticConvention = false;
            _settings.HighLatitudeRule = value.Value;
            _saveAndRefresh();
        }
    }

    public bool Use24HourClock
    {
        get => _settings.Use24HourClock;
        set { if (value != _settings.Use24HourClock) { _settings.Use24HourClock = value; _saveAndRefresh(calculationChanged: false); } }
    }

    public bool CloseToTray
    {
        get => _settings.CloseToTray;
        set { if (value != _settings.CloseToTray) { _settings.CloseToTray = value; _saveAndRefresh(calculationChanged: false); } }
    }

    public bool StartMinimized
    {
        get => _settings.StartMinimized;
        set { if (value != _settings.StartMinimized) { _settings.StartMinimized = value; _saveAndRefresh(calculationChanged: false); } }
    }

    /// <summary>Registers or removes a current-user, minimized login launch.</summary>
    public bool StartOnLogin
    {
        get => _loginStartup.IsEnabled();
        set
        {
            if (value == StartOnLogin) return;
            try
            {
                _loginStartup.SetEnabled(value);
                _settings.StartOnLogin = value;
                _loginStartupError = false;
                _settingsService.Save(_settings);
                _onPropertyChanged();
                _onPropertyChanged(nameof(LoginStartupError));
                _logger.LogInformation("Start on login {State}", value ? "enabled" : "disabled");
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
                or InvalidOperationException or PlatformNotSupportedException or System.Security.SecurityException)
            {
                _logger.LogError("Could not change start-on-login registration ({ErrorType})", exception.GetType().Name);
                _loginStartupError = true;
                _onPropertyChanged(nameof(StartOnLogin));
                _onPropertyChanged(nameof(LoginStartupError));
            }
        }
    }

    /// <summary>Shows a localized failure only after a startup-registration error.</summary>
    public string LoginStartupError => _loginStartupError ? _t("LoginStartupError") : "";

    public bool NotificationsEnabled
    {
        get => _settings.NotificationsEnabled;
        set
        {
            if (value == _settings.NotificationsEnabled) return;
            _settings.NotificationsEnabled = value;
            _saveAndRefresh(calculationChanged: false);
            _logger.LogInformation("Prayer reminders {State}", value ? "enabled" : "disabled");
        }
    }

    /// <summary>Whether all automatic prayer, audio, and text reminders are paused.</summary>
    public bool NotificationsPaused => _settings.NotificationsPausedUntilUtc > _timeProvider.GetUtcNow();

    /// <summary>Duration of a manual pause in minutes.</summary>
    public int NotificationPauseMinutes
    {
        get => _settings.NotificationPauseMinutes;
        set
        {
            value = Math.Clamp(value, 1, 1440);
            if (value == _settings.NotificationPauseMinutes) return;
            _settings.NotificationPauseMinutes = value;
            _saveAndRefresh(calculationChanged: false);
        }
    }

    public bool PrayerAudioEnabled
    {
        get => _settings.PrayerAudioEnabled;
        set
        {
            if (value == _settings.PrayerAudioEnabled) return;
            _settings.PrayerAudioEnabled = value;
            _saveAndRefresh(calculationChanged: false);
            _logger.LogInformation("Automatic prayer audio {State}", value ? "enabled" : "disabled");
        }
    }

    public bool DebugLoggingEnabled
    {
        get => _settings.DebugLoggingEnabled;
        set
        {
            if (value == _settings.DebugLoggingEnabled) return;
            _settings.DebugLoggingEnabled = value;
            _loggingLevel.SetDebug(value);
            _saveAndRefresh(calculationChanged: false);
        }
    }

    /// <summary>Enables file logging or deletes the app's Logs folder when disabled.</summary>
    public bool LoggingEnabled
    {
        get => _settings.LoggingEnabled;
        set
        {
            if (value == _settings.LoggingEnabled) return;
            _loggingError = !_loggingLevel.TrySetEnabled(value);
            // A failed startup enable can be retried by toggling logging off and back on.
            _settings.LoggingEnabled = value && !_loggingError;
            _saveAndRefresh(calculationChanged: false);
            _onPropertyChanged(nameof(LoggingEnabled));
            _onPropertyChanged(nameof(LoggingError));
        }
    }

    /// <summary>Shows when OS permissions or another process prevented log cleanup.</summary>
    public string LoggingError => _loggingError ? _t("LoggingError") : "";

    /// <summary>Days between automatic cleanup checks. Zero turns off automatic cleanup.</summary>
    public int LogCleanupIntervalDays
    {
        get => _settings.LogCleanupIntervalDays;
        set
        {
            value = Math.Clamp(value, 0, AppSettings.MaximumLogCleanupIntervalDays);
            if (value == _settings.LogCleanupIntervalDays) return;
            _settings.LogCleanupIntervalDays = value;
            _saveLogCleanupSettings();
        }
    }

    /// <summary>Age in days that an app log must exceed before it is removed.</summary>
    public int LogRetentionDays
    {
        get => _settings.LogRetentionDays;
        set
        {
            value = Math.Clamp(value, 1, AppSettings.MaximumLogRetentionDays);
            if (value == _settings.LogRetentionDays) return;
            _settings.LogRetentionDays = value;
            _saveLogCleanupSettings();
        }
    }

    private void _saveLogCleanupSettings()
    {
        _loggingLevel.ConfigureCleanup(_settings.LogCleanupIntervalDays, _settings.LogRetentionDays);
        _settingsService.Save(_settings);
        _logger.LogInformation("Log cleanup policy changed: check interval {IntervalDays} days, retain {RetentionDays} days",
            _settings.LogCleanupIntervalDays, _settings.LogRetentionDays);
        _onPropertyChanged(nameof(LogCleanupIntervalDays));
        _onPropertyChanged(nameof(LogRetentionDays));
    }

    public string PauseButtonLabel => _t(NotificationsPaused ? "ResumeNotifications" : "PauseNotifications");

    /// <summary>Pauses or resumes automatic reminders, stopping current sound and text.</summary>
    public void ToggleNotificationsPause()
    {
        if (NotificationsPaused) _reminderNotBeforeUtc = _timeProvider.GetUtcNow();
        _settings.NotificationsPausedUntilUtc = NotificationsPaused
            ? null : _timeProvider.GetUtcNow().AddMinutes(NotificationPauseMinutes);
        _adhkarScheduler.Reset();
        _textAdhkarScheduler.Reset();
        _resetMovementBreaks();
        _notifyTextAdhkarChanged(_timeProvider.GetUtcNow());
        if (NotificationsPaused)
        {
            _ = _audioPlayer.StopAsync();
            NotificationsPausedChanged?.Invoke(this, EventArgs.Empty);
        }
        _settingsService.Save(_settings);
        _onPropertyChanged(nameof(NotificationsPaused));
        _onPropertyChanged(nameof(PauseButtonLabel));
        _logger.LogInformation("Automatic reminders {State} until {Until}", NotificationsPaused ? "paused" : "resumed", _settings.NotificationsPausedUntilUtc);
    }

    public bool UseAutomaticConvention
    {
        get => _settings.UseAutomaticConvention;
        set
        {
            if (value == _settings.UseAutomaticConvention) return;
            _settings.UseAutomaticConvention = value;
            _applyAutomaticConvention();
            _saveAndRefresh();
        }
    }

    public bool UseDarkMode
    {
        get => _settings.UseDarkMode;
        set { if (value != _settings.UseDarkMode) { _settings.UseDarkMode = value; _saveAndRefresh(calculationChanged: false); } }
    }

    /// <summary>Shared word highlight pace for new Text Adhkar and Movement breaks popups.</summary>
    public int ReadingHighlightSpeed
    {
        get => _settings.ReadingHighlightSpeed;
        set
        {
            value = Math.Clamp(value, AppSettings.MinimumReadingHighlightSpeed, AppSettings.MaximumReadingHighlightSpeed);
            if (value == _settings.ReadingHighlightSpeed) return;
            _settings.ReadingHighlightSpeed = value;
            _settingsService.Save(_settings);
            _onPropertyChanged(nameof(ReadingHighlightSpeed));
        }
    }

    public ThemeVariant SelectedTheme => UseDarkMode ? ThemeVariant.Dark : ThemeVariant.Light;

    public int FajrAdjustment { get => _adjustment(Prayer.Fajr); set => _setAdjustment(Prayer.Fajr, value); }
    public int SunriseAdjustment { get => _adjustment(Prayer.Sunrise); set => _setAdjustment(Prayer.Sunrise, value); }
    public int DhuhrAdjustment { get => _adjustment(Prayer.Dhuhr); set => _setAdjustment(Prayer.Dhuhr, value); }
    public int AsrAdjustment { get => _adjustment(Prayer.Asr); set => _setAdjustment(Prayer.Asr, value); }
    public int MaghribAdjustment { get => _adjustment(Prayer.Maghrib); set => _setAdjustment(Prayer.Maghrib, value); }
    public int IshaAdjustment { get => _adjustment(Prayer.Isha); set => _setAdjustment(Prayer.Isha, value); }
    public int HijriAdjustment
    {
        get => _settings.HijriAdjustment;
        set
        {
            value = Math.Clamp(value, -2, 2);
            if (value == _settings.HijriAdjustment) return;
            _settings.HijriAdjustment = value;
            _saveAndRefresh(calculationChanged: false);
        }
    }

    public string SearchText
    {
        get => _searchText;
        set
        {
            if (_disposed) return;
            value ??= "";
            if (!_set(ref _searchText, value)) return;
            ++_searchRevision;
            _pendingSearch = null;
            if (value.Trim().Length < 2)
            {
                _searchTimer?.Stop();
                SearchResults = [];
                _onPropertyChanged(nameof(ShowNoResults));
                return;
            }
            _searchTimer ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
            _searchTimer.Tick -= _onSearchTimer;
            _searchTimer.Tick += _onSearchTimer;
            _searchTimer.Stop();
            _searchTimer.Start();
        }
    }

    public IReadOnlyList<LocationResult> SearchResults
    {
        get => _searchResults;
        private set => _set(ref _searchResults, value);
    }

    public bool ShowNoResults => SearchText.Trim().Length >= 2 && SearchResults.Count == 0;
    public IReadOnlyList<PrayerRow> PrayerRows { get => _prayerRows; private set => _set(ref _prayerRows, value); }
    public FlowDirection FlowDirection => SelectedLanguage.IsRightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;

    public string AppName => App.IsBeta ? $"{_t("AppName")} ({_t("Beta")})" : _t("AppName");
    public string Tagline => _t("Tagline");
    public string NextPrayerLabel => _t("NextPrayer");
    public string TodayLabel => _t("Today");
    public string LocationLabel => _t("Location");
    public string SearchPlaceLabel => _t("SearchPlace");
    public string SettingsLabel => _t("Settings");
    public string MethodLabel => _t("Method");
    public string AsrLabel => _t("Asr");
    public string HighLatitudeLabel => _t("HighLatitude");
    public string ClockLabel => _t("Clock");
    public string DarkModeLabel => _t("DarkMode");
    public string QiblaLabel => _t("Qibla");
    public string MidnightLabel => _t("Midnight");
    public string PreviousLabel => _t("Previous");
    public string NextLabel => _t("Next");
    public string CloseToTrayLabel => _t("CloseToTray");
    public string NotificationsLabel => _t("Notifications");
    public string AutomaticConventionLabel => _t("AutomaticConvention");
    public string ConventionLabel => _t("Convention");
    public string HelpLabel => _t("Help");
    public string AboutLabel => _t("About");
    public string OkLabel => _t("OK");
    public string TrayShowLabel => _t("TrayShow");
    public string TrayExitLabel => _t("TrayExit");
    public string AdjustmentsLabel => _t("Adjustments");
    public string HijriAdjustmentLabel => _t("HijriAdjustment");
    public string NoResultsLabel => _t("NoResults");
    public string OfflineLabel => $"{_t("Offline")} · {_locationRepository.Count:N0}";
    public string LocationName => _location.Name(_settings.Language);
    public string CountryName => _location.CountryName(_settings.Language);
    /// <summary>New OS-derived city hints must be reviewed before automatic prayer reminders.</summary>
    public bool NeedsLocationConfirmation => _settings.LocationNeedsConfirmation;

    /// <summary>Accepts the displayed city without replaying reminders due before confirmation.</summary>
    public void ConfirmLocation()
    {
        if (!_settings.LocationNeedsConfirmation) return;
        _settings.LocationNeedsConfirmation = false;
        _reminderNotBeforeUtc = _timeProvider.GetUtcNow();
        _saveAndRefresh(calculationChanged: false);
    }
    public string Coordinates => $"{_location.Latitude:0.####}, {_location.Longitude:0.####}";
    public string ConventionDescription
    {
        get
        {
            var convention = _prayerConventionRepository.Resolve(_location);
            return _settings.UseAutomaticConvention
                ? $"{_t("Method" + convention.MethodId)} · {_t("ConventionHelp")}"
                : $"{_t("Method" + SelectedMethod.Id)} · {_t("ManualOverride")}";
        }
    }
    public string HelpText => _t("HelpText") + "\n\n" + _t("SummerDraftHelp") + "\n\n" + _t("LocationAdjustmentsHelp")
        + "\n\n" + _t("SettingsTransferHelp") + "\n\n" + _t("CoordinateHelp") + "\n\n" + _t("AudioHelp")
        + "\n\n" + _t("PlaylistHelp") + "\n\n" + _t("TextAdhkarHelp") + "\n\n" + _t("TrayUnavailable");
    /// <summary>Localized product overview; the About window renders AppVersion separately with LTR direction.</summary>
    public string AboutText => _t("AboutText");
    public string AppVersion => App.ReleaseVersion;
    public string CurrentClock { get => _currentClock; private set => _set(ref _currentClock, value); }
    public string DisplayDate { get; private set; } = "";
    public string HijriDate { get; private set; } = "";
    public string QiblaValue { get; private set; } = "";
    public string MidnightValue { get; private set; } = "";
    /// <summary>Estimated time between calculated sunrise and sunset for the selected date.</summary>
    public string DaylightValue { get; private set; } = string.Empty;
    /// <summary>Indicates whether sunrise and sunset are available on the selected date.</summary>
    public bool HasDaylightValue => DaylightValue.Length > 0;
    private string _clockFormat => _settings.Use24HourClock ? "HH:mm:ss" : "h:mm:ss tt";
    public string NextPrayerName { get => _nextPrayerName; private set => _set(ref _nextPrayerName, value); }
    public string NextPrayerTime { get => _nextPrayerTime; private set => _set(ref _nextPrayerTime, value); }
    public string Countdown { get => _countdown; private set => _set(ref _countdown, value); }
    public double DayProgress { get => _dayProgress; private set => _set(ref _dayProgress, value); }

    /// <summary>Localized persistence, recovery and transfer outcome; never silently hides failures.</summary>
    public string SettingsStatus => _t(_settingsService.StatusKey.Length > 0 ? _settingsService.StatusKey : _settingsActionStatusKey);
    /// <summary>Hides the shared status banner when storage has no result or warning to report.</summary>
    public bool HasSettingsStatus => SettingsStatus.Length > 0;

    private bool _hasImportLocation(AppSettings imported)
    {
        var place = imported.SavedLocations.FirstOrDefault(item => item.Id.Equals(imported.LocationId, StringComparison.OrdinalIgnoreCase))
            ?? _locationRepository.Get(imported.LocationId);
        if (place.Id.Equals(imported.LocationId, StringComparison.OrdinalIgnoreCase)) return true;
        _settingsActionStatusKey = "SettingsImportFailed";
        _onPropertyChanged(nameof(SettingsStatus));
        _onPropertyChanged(nameof(HasSettingsStatus));
        _logger.LogWarning("Settings import references a location that could not be resolved");
        return false;
    }

    /// <summary>Exports the requested section, including the SQLite settings in an all-settings backup.</summary>
    public bool ExportSettingsBackup(string section, string path) =>
        _settingsService.ExportBackup(_settings, section == "All" && _movementLoaded ? _movementPreferences : null, section, path);

    /// <summary>Validates a proposed backup before asking for confirmation.</summary>
    public SettingsBackup? ReadSettingsBackup(string section, string path)
    {
        var backup = _settingsService.ReadBackup(_settings, section, path);
        return backup is not null && _hasImportLocation(backup.Settings)
            && (backup.Movement is null || _movementLoaded) ? backup : null;
    }

    /// <summary>Saves the confirmed backup before refreshing the live settings.</summary>
    public bool ApplySettingsBackup(SettingsBackup backup)
    {
        var imported = backup.Settings;
        _keepDeviceSettings(imported);
        imported.NotificationsPausedUntilUtc = backup.Section == "All" ? null : _settings.NotificationsPausedUntilUtc;
        var previousMovement = _movementPreferences;
        try
        {
            if (backup.Movement is { } movement)
            {
                if (!_movementLoaded) return false;
                _movementRepository.Save(movement);
            }
            _settingsService.Save(imported);
            if (_settingsService.StatusKey == "SettingsSaveFailed")
            {
                if (backup.Movement is not null) _movementRepository.Save(previousMovement);
                return false;
            }
        }
        catch (Exception exception) when (_movementStorageException(exception))
        {
            _logger.LogWarning("Could not save or restore the movement portion of the settings backup ({ErrorType})", exception.GetType().Name);
            return false;
        }

        if (backup.Movement is { } replacement)
        {
            _movementPreferences = replacement;
            _movementStorageFailed = false;
            SelectedMovementPractice = null;
        }
        _refreshImportedSettings(imported);
        return true;
    }

    private void _keepDeviceSettings(AppSettings imported)
    {
        imported.StartOnLogin = _settings.StartOnLogin;
        imported.NotifyAboutUpdates = _settings.NotifyAboutUpdates;
        imported.UpdateCheckDefaultsVersion = _settings.UpdateCheckDefaultsVersion;
        imported.LastUpdateCheckUtc = _settings.LastUpdateCheckUtc;
        imported.LastNotifiedUpdateVersion = _settings.LastNotifiedUpdateVersion;
        imported.LoggingEnabled = _settings.LoggingEnabled;
        imported.DebugLoggingEnabled = _settings.DebugLoggingEnabled;
        imported.LogCleanupIntervalDays = _settings.LogCleanupIntervalDays;
        imported.LogRetentionDays = _settings.LogRetentionDays;
        imported.RecentPrayerAlerts = _settings.RecentPrayerAlerts;
    }

    private void _refreshImportedSettings(AppSettings imported)
    {
        _settings = imported;
        RefreshAdhkarRecordings();
        _selectedAdhkarFile = null;
        _selectedAdhkarText = null;
        _adhkarTextDraft = "";
        _locationErrorKey = "";
        CancelPickingManualTimeZone();
        _location = _settings.SavedLocations.FirstOrDefault(item => item.Id.Equals(_settings.LocationId, StringComparison.OrdinalIgnoreCase))
            ?? _locationRepository.Get(_settings.LocationId);
        _selectedSavedLocation = _settings.SavedLocations.FirstOrDefault(item => item.Id.Equals(_location.Id, StringComparison.OrdinalIgnoreCase));
        _summerDraftZone = "";
        _loadLocationAdjustments();
        _updateTimeZone();
        _applyAutomaticConvention();
        _selectedDate = DateOnly.FromDateTime(_locationNow());
        _asrOptions = [];
        _rebuildLocalizedCollections();
        _invalidateAdhkarRotation();
        _adhkarScheduler.Reset();
        _textAdhkarScheduler.Reset();
        _notifyTextAdhkarChanged(_timeProvider.GetUtcNow());
        NotificationsPausedChanged?.Invoke(this, EventArgs.Empty);
        _resetMovementBreaks();
        _refreshMovementTexts();
        _ = _audioPlayer.StopAsync();
        SearchText = "";
        // Import changes calculation inputs too; language-only refresh deliberately does not clear this cache.
        _scheduleCache.Clear();
        _saveAndRefresh(localizationChanged: true, saveSettings: false);
        if (_settingsService.StatusKey.Length == 0) _settingsActionStatusKey = "SettingsImported";
        _onPropertyChanged(nameof(SettingsStatus));
        _onPropertyChanged(nameof(HasSettingsStatus));
        _logger.LogInformation("Imported settings; device startup and logging preferences retained");
    }

    private void _onSettingsStatusChanged(object? sender, EventArgs args)
    {
        _settingsActionStatusKey = "";
        _onPropertyChanged(nameof(SettingsStatus));
        _onPropertyChanged(nameof(HasSettingsStatus));
        _onPropertyChanged(nameof(SummerTimeEditStatus));
        _onPropertyChanged(nameof(CanApplySummerTime));
    }

    /// <summary>Selects an offline place and applies its convention when automatic selection is enabled.</summary>
    public void SelectLocation(LocationResult result)
    {
        _storeLocationAdjustments();
        _location = result.Location;
        _settings.LocationId = _location.Id;
        if (_settings.LocationNeedsConfirmation)
        {
            _settings.LocationNeedsConfirmation = false;
            _reminderNotBeforeUtc = _timeProvider.GetUtcNow();
        }
        _loadLocationAdjustments();
        _summerDraftZone = "";
        _selectedSavedLocation = _settings.SavedLocations.FirstOrDefault(item => item.Id.Equals(_location.Id, StringComparison.OrdinalIgnoreCase));
        _onPropertyChanged(nameof(SelectedSavedLocation));
        _updateTimeZone();
        _applyAutomaticConvention();
        _selectedDate = DateOnly.FromDateTime(_locationNow());
        SearchText = "";
        _saveAndRefresh();
        _logger.LogInformation("Changed prayer location; calculation method: {MethodId}", _settings.MethodId);
    }

    /// <summary>Moves the displayed schedule to the previous local date.</summary>
    public void PreviousDay() { _selectedDate = _selectedDate.AddDays(-1); _refreshAll(); }

    /// <summary>Moves the displayed schedule to the next local date.</summary>
    public void NextDay() { _selectedDate = _selectedDate.AddDays(1); _refreshAll(); }

    /// <summary>Returns the displayed schedule to today at the selected place.</summary>
    public void Today() { _selectedDate = DateOnly.FromDateTime(_locationNow()); _refreshAll(); }

    /// <summary>Stops the one-second UI timer.</summary>
    public void Dispose()
    {
        _disposed = true;
        _updateRequest?.Cancel();
        _timer.Stop();
        _reminderTimer?.Dispose();
        _searchTimer?.Stop();
        _pendingSearch = null;
        _audioPlayer.StatusChanged -= _onAudioStatusChanged;
        _settingsService.StatusChanged -= _onSettingsStatusChanged;
        _resetMovementBreaks();
    }

    private void _refreshAll()
    {
        _nextReminderUtc = null;
        _refreshSummerTimeEditors();
        _lastRowKey = null;
        _daily = _calculate(_selectedDate);
        var today = DateOnly.FromDateTime(_locationNow());
        _currentDaily = _selectedDate == today ? _daily : _calculate(today);
        var culture = _culture();
        DisplayDate = _selectedDate.ToDateTime(TimeOnly.MinValue).ToString("dddd, d MMMM yyyy", culture);
        HijriDate = _hijriDateService.Format(_selectedDate, _settings.Language, _settings.HijriAdjustment);
        QiblaValue = $"{_daily.QiblaBearing:0.0}° {_t("Direction")}";
        MidnightValue = _daily.Midnight.ToString(_clockFormat, culture);
        DaylightValue = _daily.DaylightDuration?.ToString(@"h\:mm\:ss", culture) ?? string.Empty;
        var nowUtc = _timeProvider.GetUtcNow();
        _refreshDynamicValues(_locationNow(nowUtc), nowUtc);
        _raiseAll();
    }

    /// <summary>Updates the clock and due reminders using the injected clock.</summary>
    public void Tick()
    {
        if (_disposed) return;
        _movementPrayerRaisedThisTick = false;
        var nowUtc = _timeProvider.GetUtcNow();
        if (_lastTickUtc is { } previousUtc && (nowUtc < previousUtc || nowUtc - previousUtc > TimeSpan.FromSeconds(5)))
        {
            // A resumed timer starts fresh intervals instead of releasing missed audio or readings.
            _nextReminderUtc = null;
            _reminderNotBeforeUtc = nowUtc;
            _adhkarScheduler.Reset();
            _textAdhkarScheduler.Reset();
            _resetMovementBreaks();
            _notifyTextAdhkarChanged(nowUtc);
            _logger.LogDebug("Reminder clocks restarted after UTC clock gap {Gap}", nowUtc - previousUtc);
        }
        _lastTickUtc = nowUtc;
        var summerMinutes = EffectiveSummerMinutes;
        if (_lastSummerTimeMinutes != summerMinutes)
        {
            _nextReminderUtc = null;
            var activeChanged = _lastSummerTimeMinutes is null
                || (_lastSummerTimeMinutes.Value != 0) != (summerMinutes != 0);
            _lastSummerTimeMinutes = summerMinutes;
            if (activeChanged) _onPropertyChanged(nameof(ActiveSummerTimeEnabled));
            _onPropertyChanged(nameof(ActiveSummerTimeDescription));
            _logger.LogDebug("Seasonal clock adjustment changed; active: {Active}; automatic: {Automatic}",
                summerMinutes != 0, SummerTime.Automatic);
        }
        // A draft can cross a different seasonal boundary from the committed clock.
        var previewEnabled = SummerTimeEnabled;
        if (_lastSummerPreviewEnabled != previewEnabled)
        {
            _lastSummerPreviewEnabled = previewEnabled;
            _onPropertyChanged(nameof(SummerTimeEnabled));
        }
        if (_settings.NotificationsPausedUntilUtc is { } until && until <= nowUtc)
        {
            _nextReminderUtc = null;
            _settings.NotificationsPausedUntilUtc = null;
            _reminderNotBeforeUtc = nowUtc;
            _settingsService.Save(_settings);
            _adhkarScheduler.Reset();
            if (_textAdhkarScheduler.CurrentText is null) _textAdhkarScheduler.Reset();
            _resetMovementBreaks();
            _onPropertyChanged(nameof(NotificationsPaused));
            _onPropertyChanged(nameof(PauseButtonLabel));
            _logger.LogInformation("Automatic reminder pause expired");
        }
        var localNow = _locationNow(nowUtc);
        var locationToday = DateOnly.FromDateTime(localNow);
        if (_currentDaily?.Date != locationToday)
        {
            if (_selectedDate == _currentDaily?.Date) _selectedDate = locationToday;
            _scheduleCache.Clear();
            _refreshAll();
        }
        else
        {
            // Setters notify changed values on every refresh path, including date/clock jumps.
            _refreshDynamicValues(localNow, nowUtc);
        }
        if (_settings.NotifyAboutUpdates && _backgroundUpdateStartUtc is { } start && nowUtc >= start
            && !IsCheckingForUpdates && (_settings.LastUpdateCheckUtc is not { } last || nowUtc - last >= TimeSpan.FromDays(1)))
            _ = _checkForUpdatesAsync(automatic: true);
        // The display clock also covers late timer callbacks and wall-clock jumps.
        // Finish an open reading even when automatic reminders cannot open another one.
        if (_textAdhkarScheduler.Expire(_settings.TextAdhkar, nowUtc))
        {
            _logger.LogDebug("Text Adhkar countdown ended");
            _nextReminderUtc = null;
            _notifyTextAdhkarChanged(nowUtc);
        }
        else _refreshAdhkarCountdown(nowUtc);
        if (_nextReminderUtc > nowUtc && !(_movementScheduler.CurrentText is not null && MovementBusy)) return;
        _nextReminderUtc = null;
        _processReminders(nowUtc, localNow, locationToday);
        _scheduleReminderCheck(nowUtc);
    }

    private void _processReminders(DateTimeOffset nowUtc, DateTime localNow, DateOnly locationToday)
    {
        if (NotificationsPaused) { _tickMovementBreaks(nowUtc); return; }
        _checkPrayerAlert(locationToday, nowUtc);
        var file = _adhkarScheduler.TakeDue(_settings.Adhkar, nowUtc, _audioPlayer.IsBusy);
        if (file is not null && _canPlayAdhkarFile(file))
            _ = _audioPlayer.PlayWhenIdleAsync(BundledAudio.Resolve(file), _settings.AudioVolume);
        if (!_textAdhkarScheduler.IsPreview && TextAdhkarEnabled
            && _textAdhkarScheduler.Tick(_settings.TextAdhkar, nowUtc, _getScheduledAdhkarTexts(localNow), ReadingHighlightSpeed))
            _notifyTextAdhkarChanged(nowUtc);
        _tickMovementBreaks(nowUtc);
    }

    private void _scheduleReminderCheck(DateTimeOffset now)
    {
        _considerDeadline(_settings.NotificationsPausedUntilUtc);
        if (_movementScheduler.CurrentText is not null || (!NotificationsPaused && _movementPreferences.Enabled))
            _considerDeadline(_movementScheduler.NextDeadline);
        if (_textAdhkarScheduler.CurrentText is not null || (!NotificationsPaused && TextAdhkarEnabled))
            _considerDeadline(_textAdhkarScheduler.NextDeadline);
        if (!NotificationsPaused)
        {
            _considerDeadline(_adhkarScheduler.NextDeadline);
            // Daily Adhkar windows and civil time transitions can change at a minute boundary.
            if (TextAdhkarEnabled)
                _considerDeadline(now.AddTicks(TimeSpan.TicksPerMinute - now.UtcTicks % TimeSpan.TicksPerMinute));
        }
        if (_nextReminderUtc is null) _nextReminderUtc = DateTimeOffset.MaxValue;
        if (_reminderTimer is null) return;
        if (_nextReminderUtc == DateTimeOffset.MaxValue)
        {
            _reminderTimer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            return;
        }
        var delay = _nextReminderUtc.Value - _timeProvider.GetUtcNow();
        _reminderTimer.Change(TimeSpan.FromMilliseconds(Math.Max(1, Math.Ceiling(delay.TotalMilliseconds))),
            Timeout.InfiniteTimeSpan);
    }

    private void _considerDeadline(DateTimeOffset? deadline)
    {
        if (deadline is { } due && (_nextReminderUtc is null || due < _nextReminderUtc))
            _nextReminderUtc = due;
    }

    private void _refreshDynamicValues(DateTime now, DateTimeOffset nowUtc)
    {
        if (_daily is null) return;
        CurrentClock = now.ToString(_clockFormat, _culture());
        var selectedPrayers = _findCurrentAndNext(_daily, nowUtc);
        _refreshSelectedSchedule(now, nowUtc, selectedPrayers);
        _refreshTrayStatus(now, nowUtc, selectedPrayers);
    }

    // The browsed date drives the main display; the tray always follows today's real UTC events.
    private void _refreshSelectedSchedule(DateTime now, DateTimeOffset nowUtc,
        (PrayerTime? Current, PrayerTime? Next) selectedPrayers)
    {
        var culture = _culture();
        var timeFormat = _clockFormat;
        var isToday = _selectedDate == DateOnly.FromDateTime(now);
        var next = isToday ? selectedPrayers.Next : _daily!.Times.First(item => item.Prayer != Prayer.Sunrise);
        var tomorrow = false;
        if (next is null)
        {
            var tomorrowDate = _selectedDate.AddDays(1);
            var nextDay = _calculate(tomorrowDate);
            next = nextDay.Times.First(x => x.Prayer == Prayer.Fajr);
            tomorrow = true;
        }

        NextPrayerName = _prayerName(next.Prayer) + (tomorrow ? $" · {_t("Tomorrow")}" : "");
        NextPrayerTime = next.LocalTime.ToString(timeFormat, culture);
        var remaining = _prayerUtc(next) - nowUtc;
        Countdown = isToday && remaining > TimeSpan.Zero
            ? remaining.TotalHours >= 1
                ? $"{(int)remaining.TotalHours}:{remaining.Minutes:00}:{remaining.Seconds:00}"
                : $"{remaining.Minutes}:{remaining.Seconds:00}"
            : "";

        var current = selectedPrayers.Current;
        var previous = current is not null ? _prayerUtc(current)
            : _timeZones.ToUtc(_selectedDate.ToDateTime(TimeOnly.MinValue), _timeZone, SummerTime);
        var segment = _prayerUtc(next) - previous;
        DayProgress = isToday && segment.TotalSeconds > 0
            ? Math.Clamp((nowUtc - previous).TotalSeconds / segment.TotalSeconds * 100, 0, 100)
            : 0;

        var rowKey = (_daily!.Date, next.Prayer, tomorrow);
        if (_lastRowKey != rowKey)
        {
            _lastRowKey = rowKey;
            PrayerRows = _daily.Times.Select(x => new PrayerRow(
            _prayerName(x.Prayer), x.LocalTime.ToString(timeFormat, culture),
            x.Prayer == next.Prayer && !tomorrow ? _t("NextPrayer") : "",
                x.Prayer == next.Prayer && !tomorrow ? 1 : 0.45)).ToArray();
        }
    }

    private void _refreshTrayStatus(DateTime now, DateTimeOffset nowUtc,
        (PrayerTime? Current, PrayerTime? Next) selectedPrayers)
    {
        var trayPrayers = ReferenceEquals(_daily, _currentDaily) ? selectedPrayers : _findCurrentAndNext(_currentDaily!, nowUtc);
        var trayCurrent = trayPrayers.Current;
        if (trayCurrent is null)
            trayCurrent = _calculate(DateOnly.FromDateTime(now).AddDays(-1)).Times.Last(item => item.Prayer == Prayer.Isha);
        var trayNext = trayPrayers.Next
            ?? _calculate(DateOnly.FromDateTime(now).AddDays(1)).Times.First(item => item.Prayer == Prayer.Fajr);
        var trayRemaining = _prayerUtc(trayNext) - nowUtc;
        var trayText = $"{_t("CurrentPrayer")}: {_prayerName(trayCurrent.Prayer)} · {_t("NextPrayer")}: "
            + $"{_prayerName(trayNext.Prayer)} {_formatRemaining(trayRemaining)} · {LocationName}";
        if (NotificationsPaused) trayText = _t("NotificationsPaused") + " | " + trayText;
        if (!trayText.Equals(_lastTrayText, StringComparison.OrdinalIgnoreCase))
        {
            _lastTrayText = trayText;
            TrayTextChanged?.Invoke(this, trayText);
        }
    }

    // Both displays use the same six cached events. Avoid per-tick filtered lists and repeated scans on Today.
    private (PrayerTime? Current, PrayerTime? Next) _findCurrentAndNext(DailyPrayerTimes daily, DateTimeOffset nowUtc)
    {
        PrayerTime? current = null, next = null;
        foreach (var prayer in daily.Times)
        {
            if (prayer.Prayer == Prayer.Sunrise) continue;
            if (_prayerUtc(prayer) <= nowUtc) current = prayer;
            else next ??= prayer;
        }
        return (current, next);
    }

    private void _checkPrayerAlert(DateOnly today, DateTimeOffset nowUtc)
    {
        if (_settings.LocationNeedsConfirmation || !_settings.NotificationsEnabled || _currentDaily is null
            || _currentDaily.Date != today) return;
        // Adjacent days are required for before/after reminders that cross local midnight.
        for (var offset = -1; offset <= 1; offset++)
        foreach (var prayer in _calculate(today.AddDays(offset)).Times)
        {
            var notification = _settings.PrayerNotifications[prayer.Prayer];
            var prayerUtc = _prayerUtc(prayer);
            if (notification.NotifyBefore)
                _raiseAlertAt(prayer, PrayerAlertMoment.Before, prayerUtc.AddMinutes(-notification.MinutesBefore), nowUtc);
            if (notification.NotifyAtTime)
                _raiseAlertAt(prayer, PrayerAlertMoment.AtTime, prayerUtc, nowUtc);
            if (notification.NotifyAfter)
                _raiseAlertAt(prayer, PrayerAlertMoment.After, prayerUtc.AddMinutes(notification.MinutesAfter), nowUtc);
        }
    }

    private DateTime _locationNow() => _locationNow(_timeProvider.GetUtcNow());

    private DateTime _locationNow(DateTimeOffset nowUtc) => _timeZones.ToLocal(nowUtc, _timeZone, SummerTime);

    // Real prayer instants avoid ambiguous or missing local hours at clock changes.
    private DateTimeOffset _prayerUtc(PrayerTime prayer) => prayer.UtcTime
        ?? _timeZones.ToUtc(prayer.LocalTime, _timeZone, SummerTime);

    private void _updateTimeZone()
    {
        _timeZone = _timeZones.Find(_location.TimeZoneId);
        _onPropertyChanged(nameof(LocationTimeZoneLabel));
    }

    private CultureInfo _culture()
    {
        var name = _settings.Language.ToLowerInvariant() switch
        {
            "ar" => "ar-LB", "fr" => "fr-FR", "es" => "es-ES", "tr" => "tr-TR",
            "de" => "de-DE", "id" => "id-ID", "ur" => "ur-PK", _ => "en-US"
        };
        return CultureInfo.GetCultureInfo(name);
    }

    private string _prayerName(Prayer prayer) => _t(prayer == Prayer.Asr ? "AsrPrayer" : prayer.ToString());
    private string _t(string key) => _localizationService[_settings.Language, key];

    private void _saveAndRefresh(bool localizationChanged = false, bool calculationChanged = true, bool saveSettings = true)
    {
        if (!localizationChanged && calculationChanged) _scheduleCache.Clear();
        if (saveSettings) _settingsService.Save(_settings);
        _refreshAll();
        if (localizationChanged)
        {
            _onPropertyChanged(nameof(AsrOptions));
            _onPropertyChanged(nameof(HighLatitudeOptions));
            _updateSearchResults();
        }
    }

    private void _raiseAll()
    {
        _onPropertyChanged(string.Empty);
        _onPropertyChanged("Item");
        _onPropertyChanged("Item[]");
    }

    private void _applyAutomaticConvention()
    {
        if (!_settings.UseAutomaticConvention) return;
        var convention = _prayerConventionRepository.Resolve(_location);
        _settings.MethodId = convention.MethodId;
        _settings.AsrJuristic = convention.AsrJuristic;
        _settings.HighLatitudeRule = convention.HighLatitudeRule;
    }

    private void _rebuildLocalizedCollections()
    {
        _clearBundledReadings();
        foreach (var option in AdhkarCategories) option.Translate(_t(option.Value + "Adhkar"));
        if (_asrOptions.Count > 0)
        {
            foreach (var option in _methodOptions) option.Translate(_t("Method" + option.Value.Id));
            foreach (var option in _asrOptions) option.Translate(_t(option.Value.ToString()));
            foreach (var option in _highLatitudeOptions) option.Translate(_t(option.Value.ToString()));
            foreach (var row in _notificationRows) row.Translate(_prayerName(row.Prayer),
                _t(row.Prayer == Prayer.Sunrise ? "NotifyBeforeSunrise" : "NotifyBefore"),
                _t(row.Prayer == Prayer.Sunrise ? "NotifyAtSunrise" : "NotifyAtTime"),
                _t(row.Prayer == Prayer.Sunrise ? "NotifyAfterSunrise" : "NotifyAfter"),
                _t(row.Prayer == Prayer.Sunrise ? "AtSunriseTiming" : "AtPrayerTiming"));
            return;
        }
        _methodOptions = CalculationMethod.All.Select(method => new SelectOption<CalculationMethod>(method, _t("Method" + method.Id))).ToArray();
        _asrOptions =
        [
            new(AsrJuristic.Standard, _t("Standard")),
            new(AsrJuristic.Hanafi, _t("Hanafi"))
        ];
        _highLatitudeOptions =
        [
            new(HighLatitudeRule.AngleBased, _t("AngleBased")),
            new(HighLatitudeRule.MiddleOfNight, _t("MiddleOfNight")),
            new(HighLatitudeRule.OneSeventh, _t("OneSeventh"))
        ];
        _notificationRows = Enum.GetValues<Prayer>()
            .Select(prayer => new PrayerNotificationRow(
                prayer,
                _prayerName(prayer),
                _t(prayer == Prayer.Sunrise ? "NotifyBeforeSunrise" : "NotifyBefore"),
                _t(prayer == Prayer.Sunrise ? "NotifyAtSunrise" : "NotifyAtTime"),
                _t(prayer == Prayer.Sunrise ? "NotifyAfterSunrise" : "NotifyAfter"),
                _t(prayer == Prayer.Sunrise ? "AtSunriseTiming" : "AtPrayerTiming"),
                _settings.PrayerNotifications[prayer],
                _saveNotificationSettings))
            .ToArray();
    }

    private void _saveNotificationSettings()
    {
        _nextReminderUtc = null;
        _settingsService.Save(_settings);
        _logger.LogDebug("Saved per-prayer notification settings");
    }

    private DailyPrayerTimes _calculate(DateOnly date)
    {
        if (_scheduleCache.TryGetValue(date, out var cached)) return cached;
        if (_scheduleCache.Count >= 10) _scheduleCache.Clear();
        var result = _prayerCalculator.Calculate(date, _location, SelectedMethod, _settings.AsrJuristic,
            _settings.HighLatitudeRule, _settings.MinuteAdjustments, SummerTime);
        _scheduleCache[date] = result;
        return result;
    }

    private static string _formatRemaining(TimeSpan remaining) => remaining.TotalHours >= 1
        ? $"{(int)remaining.TotalHours}:{remaining.Minutes:00}"
        : $"0:{Math.Max(1, (int)Math.Ceiling(remaining.TotalMinutes)):00}";

    private void _raiseAlertAt(PrayerTime prayer, PrayerAlertMoment moment, DateTimeOffset alertTime, DateTimeOffset now)
    {
        alertTime = alertTime.ToUniversalTime();
        now = now.ToUniversalTime();
        if (alertTime > now)
        {
            _considerDeadline(alertTime);
            return;
        }
        if ((_reminderNotBeforeUtc is { } resumedUtc && alertTime < resumedUtc)
            || alertTime.Year != now.Year || alertTime.Month != now.Month || alertTime.Day != now.Day
            || alertTime.Hour != now.Hour || alertTime.Minute != now.Minute) return;

        var key = $"{_location.Id}:{prayer.Prayer}:{moment}:{alertTime.ToString("yyyyMMddHHmm", CultureInfo.InvariantCulture)}";
        if (!_raisedAlertKeys.Add(key)) return;
        // Persist before dispatch so restarting in this UTC minute cannot repeat the same reminder.
        _settings.RecentPrayerAlerts.Add(key);
        while (_settings.RecentPrayerAlerts.Count > 128)
        {
            _raisedAlertKeys.Remove(_settings.RecentPrayerAlerts[0]);
            _settings.RecentPrayerAlerts.RemoveAt(0);
        }
        _settingsService.Save(_settings);

        var audioPath = _getPrayerAudioPath(prayer.Prayer, moment);
        var alert = _createPrayerAlert(prayer, moment, audioPath);
        if (audioPath is not null)
            _ = _audioPlayer.PlayAsync(audioPath, _settings.AudioVolume);
        _movementPrayerRaisedThisTick = true;
        DismissMovementBreak(interruptedByReminder: true);
        PrayerDue?.Invoke(this, alert);
        _logger.LogInformation("Raised {Moment} reminder for {Prayer}", moment, prayer.Prayer);
    }

    private string? _getPrayerAudioPath(Prayer prayer, PrayerAlertMoment moment)
    {
        var notification = _settings.PrayerNotifications[prayer];
        return moment == PrayerAlertMoment.AtTime && _settings.PrayerAudioEnabled && notification.AudioEnabled
            ? BundledAudio.Resolve(string.IsNullOrWhiteSpace(notification.AudioPath) ? "bundled:adhan" : notification.AudioPath)
            : null;
    }

    private PrayerAlert _createPrayerAlert(PrayerTime prayer, PrayerAlertMoment moment, string? audioPath)
    {
        var prayerName = _prayerName(prayer.Prayer);
        var notification = _settings.PrayerNotifications[prayer.Prayer];
        var minutes = moment == PrayerAlertMoment.Before ? notification.MinutesBefore : notification.MinutesAfter;
        // Share delivery/history identities while keeping sunrise separate in user-facing wording.
        var sunrise = prayer.Prayer == Prayer.Sunrise;
        var messageKey = moment switch
        {
            PrayerAlertMoment.Before => sunrise ? "BeforeSunriseMessage" : "BeforePrayerMessage",
            PrayerAlertMoment.After => sunrise ? "AfterSunriseMessage" : "AfterPrayerMessage",
            _ => sunrise ? "AtSunriseMessage" : "AtPrayerMessage"
        };
        var message = moment == PrayerAlertMoment.AtTime
            ? string.Format(_culture(), _t(messageKey), prayerName)
            : string.Format(_culture(), _t(messageKey), prayerName, minutes);
        return new PrayerAlert(moment, _t(sunrise ? "SunriseReminder" : "PrayerReminder"), message, prayerName,
            prayer.LocalTime.ToString(_clockFormat, _culture()),
            LocationName, _t("OK"), AudioPlayer.IsSupportedFile(audioPath));
    }

    private void _updateSearchResults()
    {
        if (_disposed) return;
        _searchTimer?.Stop();
        var revision = ++_searchRevision;
        var query = _searchText;
        var language = _settings.Language;
        if (query.Trim().Length < 2)
        {
            _pendingSearch = null;
            SearchResults = [];
            _onPropertyChanged(nameof(ShowNoResults));
            return;
        }
        _pendingSearch = (revision, query, language);
        if (_searchTask.IsCompleted) _searchTask = _searchLocationsAsync();
    }

    // UI-owned state and captured dispatcher context keep one query active and only the latest request pending.
    // A running SQLite call finishes/disposes normally; clearing/disposal discards its output and pending work.
    private async Task _searchLocationsAsync()
    {
        // Publish the owned task before a fast query can finish or a result binding can request another search.
        await Task.Yield();
        while (!_disposed && _pendingSearch is { } request)
        {
            _pendingSearch = null;
            try
            {
                var results = await Task.Run(() => _locationRepository.Search(request.Query, request.Language)
                    .Select(x => new LocationResult(x, x.Name(request.Language),
                        $"{x.CountryName(request.Language)}  ·  {x.Latitude:0.####}, {x.Longitude:0.####}"))
                    .ToArray());
                if (_disposed || request.Revision != _searchRevision) continue;
                SearchResults = results;
                _onPropertyChanged(nameof(ShowNoResults));
            }
            catch (Exception exception)
            {
                _logger.LogError("Offline location search failed ({ErrorType})", exception.GetType().Name);
            }
        }
    }

    private void _onSearchTimer(object? sender, EventArgs args)
    {
        _searchTimer?.Stop();
        _updateSearchResults();
    }

    private int _adjustment(Prayer prayer) => _settings.MinuteAdjustments.GetValueOrDefault(prayer);

    private void _setAdjustment(Prayer prayer, int value)
    {
        value = Math.Clamp(value, -60, 60);
        if (_adjustment(prayer) == value) return;
        if (value == 0) _settings.MinuteAdjustments.Remove(prayer);
        else _settings.MinuteAdjustments[prayer] = value;
        _storeLocationAdjustments();
        _saveAndRefresh();
    }

    private void _loadLocationAdjustments()
    {
        // Old profiles have one correction map. It belongs only to their selected location.
        if (_settings.LocationMinuteAdjustments.Count == 0)
            _storeLocationAdjustments();
        _settings.MinuteAdjustments = _settings.LocationMinuteAdjustments.TryGetValue(_location.Id, out var values)
            ? new(values) : [];
    }

    private void _storeLocationAdjustments() =>
        _settings.LocationMinuteAdjustments[_settings.LocationId] = new(_settings.MinuteAdjustments);

    private bool _set<T>(ref T field, T value, [CallerMemberName] string? property = null)
    {
        if (field is string first && value is string second
            ? first.Equals(second, StringComparison.OrdinalIgnoreCase)
            : EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        _onPropertyChanged(property);
        return true;
    }

    private void _onPropertyChanged([CallerMemberName] string? property = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
}
