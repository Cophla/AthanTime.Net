using System.Collections.ObjectModel;
using Avalonia.Threading;
using AthanTime.Net.Models;
using AthanTime.Net.Services;
using Microsoft.Extensions.Logging;

namespace AthanTime.Net.ViewModels;

/// <summary>Manual-location and local-audio settings, separated from the prayer clock for readability.</summary>
public sealed partial class MainViewModel
{
    private readonly ManualLocationService _manualLocations;
    private readonly IAudioPlayer _audioPlayer;
    private readonly AdhkarRecordingFolder? _adhkarFolder;
    private readonly AdhkarScheduler _adhkarScheduler;
    private DispatcherTimer? _searchTimer;
    private string _manualName = "";
    private string _manualCountry = "";
    private readonly Lazy<string?> _computerTimeZone;
    private string? _manualTimeZone;
    private bool _isPickingManualTimeZone;
    private decimal? _manualLatitude;
    private decimal? _manualLongitude;
    private string _locationErrorKey = "";
    private string _audioStatusKey = "AudioStopped";
    private LocationInfo? _selectedSavedLocation;
    private string? _selectedAdhkarFile;
    private int _summerYear;
    private string _summerZoneId = "";
    private IReadOnlyList<SummerTimeTransition> _summerTransitions = [];
    private SummerTimeSettings _summerDraft = new();
    private string _summerDraftZone = "";
    private readonly IReadOnlyList<SelectOption<SummerTimeMode>> _summerModes = Enum.GetValues<SummerTimeMode>()
        .Select(mode => new SelectOption<SummerTimeMode>(mode, "")).ToArray();

    /// <summary>Stable mode choices, translated without replacing the selection.</summary>
    public IReadOnlyList<SelectOption<SummerTimeMode>> SummerTimeModes => _summerModes;
    /// <summary>Uses automatic rules by default, a custom annual schedule, or an explicitly forced state.</summary>
    public SelectOption<SummerTimeMode> SelectedSummerTimeMode
    {
        get => _summerModes.Single(item => item.Value == (AutomaticSummerTime ? SummerTimeMode.Automatic
            : SummerDraft.UseCustomSchedule ? SummerTimeMode.CustomDates : SummerTimeMode.Manual));
        set
        {
            if (value is null || value.Value == SelectedSummerTimeMode.Value) return;
            if (AutomaticSummerTime && value.Value == SummerTimeMode.Manual)
            {
                var minutes = AutomaticSummerMinutes;
                SummerDraft.Enabled = minutes != 0;
                if (minutes != 0) SummerDraft.AdjustmentMinutes = minutes;
            }
            SummerDraft.Automatic = value.Value == SummerTimeMode.Automatic;
            SummerDraft.UseCustomSchedule = value.Value == SummerTimeMode.CustomDates;
            _summerDraftChanged();
        }
    }

    /// <summary>Reusable start rule; changing language or city preserves this editor and its choices.</summary>
    public SummerTimeRuleEditor SummerTimeStartEditor { get; }
    /// <summary>Reusable end rule, interpreted using the clock before ending the seasonal adjustment.</summary>
    public SummerTimeRuleEditor SummerTimeEndEditor { get; }
    /// <summary>Only custom-date mode shows annual rule editors.</summary>
    public bool CustomSummerTime => !AutomaticSummerTime && SummerDraft.UseCustomSchedule;
    /// <summary>Only manual on/off mode permits forcing the current active checkbox.</summary>
    public bool ForceSummerTime => ManualSummerTime && !CustomSummerTime;
    /// <summary>Invalid draft seasons cannot replace the active rules or silently fall back to automatic.</summary>
    public string SummerTimeError => CustomSummerTime && !_timeZones.IsCustomScheduleValid(_selectedDate.Year, _timeZone, SummerDraft)
        ? _t("SummerInvalidDates") : "";

    /// <summary>Indicates that the preview differs from the active clock preference.</summary>
    public bool SummerTimeHasChanges => !_sameSummerTime(SummerDraft, SummerTime);
    /// <summary>Invalid drafts cannot replace the active clock rules.</summary>
    public bool CanApplySummerTime => (SummerTimeHasChanges
        || _settingsService.StatusKey.Equals("SettingsSaveFailed", StringComparison.OrdinalIgnoreCase)) && SummerTimeError.Length == 0;
    /// <summary>Actual active clock status, unaffected by unapplied edits.</summary>
    public bool ActiveSummerTimeEnabled => EffectiveSummerMinutes != 0;
    /// <summary>Separates draft preview from the current prayer clock.</summary>
    public string SummerTimeEditStatus => _t(SummerTimeHasChanges ? "SummerDraftPending"
        : _settingsService.StatusKey.Equals("SettingsSaveFailed", StringComparison.OrdinalIgnoreCase) ? "SettingsSaveFailed" : "SummerDraftSaved");
    /// <summary>Shows the committed seasonal contribution separately from the editor preview.</summary>
    public string ActiveSummerTimeDescription => string.Format(_culture(), _t("SummerActiveClock"), EffectiveSummerMinutes);

    /// <summary>Commits a valid preview or retries a failed save, then refreshes the prayer display.</summary>
    public void ApplySummerTimeChanges()
    {
        if (!CanApplySummerTime) return;
        var oldToday = DateOnly.FromDateTime(_locationNow());
        _settings.SummerTimeOverrides[_timeZone.Id] = _copySummerTime(SummerDraft);
        _saveSummerTime(oldToday);
    }

    /// <summary>Discards uncommitted edits and restores the active preference.</summary>
    public void CancelSummerTimeChanges()
    {
        _summerDraftZone = "";
        _refreshSummerTimeEditors();
        _raiseAll();
    }

    /// <summary>Previews automatic offline rules; Apply is still required.</summary>
    public void RestoreAutomaticSummerTime() => SelectedSummerTimeMode = _summerModes[0];

    private void _refreshSummerTimeEditors()
    {
        _ = SummerDraft;
        foreach (var option in _summerModes) option.Translate(_t("SummerMode" + option.Value));
        SummerTimeStartEditor.Refresh(_culture());
        SummerTimeEndEditor.Refresh(_culture());
    }

    private void _changeSummerRule(Action assign)
    {
        assign();
        _summerDraftChanged();
    }

    private void _summerDraftChanged()
    {
        _refreshSummerTimeEditors();
        _raiseAll();
    }

    private SummerTimeSettings SummerDraft
    {
        get
        {
            if (!_summerDraftZone.Equals(_timeZone.Id, StringComparison.OrdinalIgnoreCase))
            {
                _summerDraft = _copySummerTime(SummerTime);
                _summerDraftZone = _timeZone.Id;
            }
            return _summerDraft;
        }
    }

    private static SummerTimeSettings _copySummerTime(SummerTimeSettings value) => new()
    {
        Automatic = value.Automatic, Enabled = value.Enabled, AdjustmentMinutes = value.AdjustmentMinutes,
        UseCustomSchedule = value.UseCustomSchedule, Start = _copySummerRule(value.Start), End = _copySummerRule(value.End)
    };

    private static SummerTimeRule _copySummerRule(SummerTimeRule value) => new()
    {
        Month = value.Month, UseWeekday = value.UseWeekday, Day = value.Day, Occurrence = value.Occurrence,
        Weekday = value.Weekday, Hour = value.Hour, Minute = value.Minute
    };

    private static bool _sameSummerTime(SummerTimeSettings left, SummerTimeSettings right) =>
        left.Automatic == right.Automatic && left.Enabled == right.Enabled && left.AdjustmentMinutes == right.AdjustmentMinutes
        && left.UseCustomSchedule == right.UseCustomSchedule && _sameSummerRule(left.Start, right.Start) && _sameSummerRule(left.End, right.End);

    private static bool _sameSummerRule(SummerTimeRule left, SummerTimeRule right) =>
        left.Month == right.Month && left.UseWeekday == right.UseWeekday && left.Day == right.Day
        && left.Occurrence == right.Occurrence && left.Weekday == right.Weekday && left.Hour == right.Hour && left.Minute == right.Minute;

    private SummerTimeSettings SummerTime
    {
        get
        {
            if (!_settings.SummerTimeOverrides.TryGetValue(_timeZone.Id, out var value))
                _settings.SummerTimeOverrides[_timeZone.Id] = value = new();
            return value;
        }
    }

    private int AutomaticSummerMinutes => _selectedDate == DateOnly.FromDateTime(_locationNow())
        ? _timeZones.SavingsAt(_timeProvider.GetUtcNow(), _timeZone)
        : _timeZones.SavingsAtNoon(_selectedDate, _timeZone);

    private int EffectiveSummerMinutes => _selectedDate == DateOnly.FromDateTime(_locationNow())
        ? _timeZones.EffectiveSavingsAt(_timeProvider.GetUtcNow(), _timeZone, SummerTime)
        : _timeZones.EffectiveSavingsAtNoon(_selectedDate, _timeZone, SummerTime);

    /// <summary>Uses the bundled IANA rules; this is the default for every location.</summary>
    public bool AutomaticSummerTime
    {
        get => SummerDraft.Automatic;
        set
        {
            if (value == SummerDraft.Automatic) return;
            SelectedSummerTimeMode = _summerModes.Single(option => option.Value ==
                (value ? SummerTimeMode.Automatic : SummerTimeMode.Manual));
        }
    }

    /// <summary>Whether the seasonal adjustment applies; editable only in manual on/off mode.</summary>
    public bool SummerTimeEnabled
    {
        get => (_selectedDate == DateOnly.FromDateTime(_locationNow())
            ? _timeZones.EffectiveSavingsAt(_timeProvider.GetUtcNow(), _timeZone, SummerDraft)
            : _timeZones.EffectiveSavingsAtNoon(_selectedDate, _timeZone, SummerDraft)) != 0;
        set
        {
            if (!ForceSummerTime || value == SummerDraft.Enabled) return;
            SummerDraft.Enabled = value;
            _summerDraftChanged();
        }
    }

    /// <summary>Manual controls remain independent of the display language.</summary>
    public bool ManualSummerTime => !AutomaticSummerTime;

    /// <summary>Explicit manual seasonal offset; supports half-hour and negative adjustments.</summary>
    public int SummerTimeMinutes
    {
        get => SummerDraft.AdjustmentMinutes;
        set
        {
            value = Math.Clamp(value, -180, 180);
            if (value == SummerDraft.AdjustmentMinutes) return;
            SummerDraft.AdjustmentMinutes = value;
            _summerDraftChanged();
        }
    }

    /// <summary>All rule-derived changes for the displayed year, not hard-coded dates or country-wide assumptions.</summary>
    public string SummerTimeRules
    {
        get
        {
            if (CustomSummerTime)
            {
                if (SummerTimeError.Length > 0) return "";
                return _t("SummerModeCustomDates") + " · " + _timeZone.Id + " · " + _selectedDate.Year + "\n"
                    + _formatSummerTransitions(_timeZones.CustomTransitions(_selectedDate.Year, SummerDraft));
            }
            if (_summerYear != _selectedDate.Year || !_summerZoneId.Equals(_timeZone.Id, StringComparison.OrdinalIgnoreCase))
            {
                _summerYear = _selectedDate.Year;
                _summerZoneId = _timeZone.Id;
                _summerTransitions = _timeZones.Transitions(_summerYear, _timeZone);
            }
            var heading = $"{_timeZone.Id} · {_summerYear} · {_timeZones.Version}";
            if (_summerTransitions.Count == 0) return heading + "\n" + _t("SummerTimeNoChanges");
            return heading + "\n" + _formatSummerTransitions(_summerTransitions);
        }
    }

    private string _formatSummerTransitions(IReadOnlyList<SummerTimeTransition> changes) => string.Join("\n", changes.Select(change =>
                _t(change.SavingsBeforeMinutes == 0 ? "SummerTimeStart" : change.SavingsAfterMinutes == 0
                    ? "SummerTimeEnd" : "SummerTimeChange") + ": \u2068" + change.Before.ToString("ddd d MMM yyyy HH:mm", _culture())
                + "\u2069" + (SelectedLanguage.IsRightToLeft ? " ← " : " → ")
                + "\u2068" + change.After.ToString("ddd d MMM yyyy HH:mm", _culture()) + "\u2069"
                // Isolate numerical offsets so RTL never reverses a sign or the before/after sequence.
                + $"\n\u2066({change.SavingsBeforeMinutes:+0;-0;0} → {change.SavingsAfterMinutes:+0;-0;0} {_t("Minutes")})\u2069"));

    private void _saveSummerTime(DateOnly oldToday)
    {
        if (_selectedDate == oldToday) _selectedDate = DateOnly.FromDateTime(_locationNow());
        _saveAndRefresh();
        _logger.LogInformation("Seasonal clock preference for {Zone}: mode {Mode}, enabled {Enabled}, manual minutes {Minutes}, start {@Start}, end {@End}",
            _timeZone.Id, SelectedSummerTimeMode.Value, SummerTime.Enabled, SummerTime.AdjustmentMinutes, SummerTime.Start, SummerTime.End);
    }

    public string ManualName { get => _manualName; set => _set(ref _manualName, value); }
    public string ManualCountry { get => _manualCountry; set => _set(ref _manualCountry, value); }
    /// <summary>The custom location's proposed IANA zone, initially mapped from this computer.</summary>
    public string ManualTimeZone
    {
        get => _manualTimeZone ?? _computerTimeZone.Value ?? "";
        set
        {
            if (!_set(ref _manualTimeZone, value ?? "")) return;
            _onPropertyChanged(nameof(ManualTimeZoneLabel));
            if (_locationErrorKey != "InvalidTimeZone") return;
            _locationErrorKey = "";
            _onPropertyChanged(nameof(LocationError));
        }
    }

    /// <summary>Shows the current zone independently of the custom location draft.</summary>
    public string LocationTimeZoneLabel => _formatTimeZone(_timeZone.Id);

    /// <summary>Shows the proposed zone or explains how to choose one if detection fails.</summary>
    public string ManualTimeZoneLabel => string.IsNullOrWhiteSpace(ManualTimeZone)
        ? _t("ChooseManualTimeZone") : _formatTimeZone(ManualTimeZone);

    /// <summary>Routes the shared city search to the custom form while choosing a zone.</summary>
    public bool IsPickingManualTimeZone
    {
        get => _isPickingManualTimeZone;
        private set => _set(ref _isPickingManualTimeZone, value);
    }

    private string _formatTimeZone(string id)
    {
        // Etc/GMT IDs use the opposite sign from ordinary GMT offset labels.
        if (id.StartsWith("Etc/GMT+", StringComparison.OrdinalIgnoreCase)
            || id.StartsWith("Etc/GMT-", StringComparison.OrdinalIgnoreCase))
            return string.Format(_t("TimeZoneName"), id);
        var name = id[(id.LastIndexOf('/') + 1)..].Replace('_', ' ');
        return string.Format(_t("TimeZoneName"), name);
    }

    /// <summary>Uses the existing catalog search to pick a zone without changing the active location.</summary>
    public void BeginPickingManualTimeZone() => IsPickingManualTimeZone = true;

    /// <summary>Restores normal city selection and preserves the custom form's draft.</summary>
    public void CancelPickingManualTimeZone()
    {
        if (!IsPickingManualTimeZone) return;
        IsPickingManualTimeZone = false;
        SearchText = "";
    }

    /// <summary>Uses the catalog city's zone only, preserving the coordinates the user entered.</summary>
    public void PickManualTimeZone(LocationResult result)
    {
        ManualTimeZone = result.Location.TimeZoneId;
        CancelPickingManualTimeZone();
    }

    /// <summary>Resets the proposed zone to the computer's detected time zone.</summary>
    public void UseComputerTimeZone()
    {
        ManualTimeZone = _timeZones.GetSystemZoneId() ?? "";
        CancelPickingManualTimeZone();
    }
    public decimal? ManualLatitude { get => _manualLatitude; set => _set(ref _manualLatitude, value); }
    public decimal? ManualLongitude { get => _manualLongitude; set => _set(ref _manualLongitude, value); }
    public IReadOnlyList<string> TimeZones => _manualLocations.TimeZones;
    public IReadOnlyList<LocationInfo> SavedLocations => _settings.SavedLocations;
    public string LocationError => _t(_locationErrorKey);
    public string AudioStatus => _t(_audioStatusKey);
    public IReadOnlyList<string> AdhkarFiles => _settings.Adhkar.AudioFiles;
    /// <summary>Filename and scheduled playback switch for each recording.</summary>
    public IReadOnlyList<AdhkarAudioRow> AdhkarAudioRows => AdhkarFiles
        .Select(path => new AdhkarAudioRow(path, _settings.Adhkar.DisabledAudioFiles, _saveAdhkarSwitch)).ToArray();
    public string? SelectedAdhkarFile
    {
        get => _selectedAdhkarFile;
        set
        {
            _set(ref _selectedAdhkarFile, value);
            _onPropertyChanged(nameof(CanRemoveAdhkarFile));
        }
    }

    /// <summary>Only custom playlist entries can be removed.</summary>
    public bool CanRemoveAdhkarFile => SelectedAdhkarFile is { } path && _adhkarFolder?.Owns(path) == true;

    public LocationInfo? SelectedSavedLocation
    {
        get => _selectedSavedLocation;
        set
        {
            if (value is null || !_set(ref _selectedSavedLocation, value)) return;
            SelectLocation(new LocationResult(value, value.City, value.CountryCode));
        }
    }

    public int AudioVolume
    {
        get => _settings.AudioVolume;
        set
        {
            value = Math.Clamp(value, 0, 100);
            // Preserve immediate saves for actual edits without rewriting the profile for repeated slider values.
            if (value == _settings.AudioVolume) return;
            _settings.AudioVolume = value;
            _saveNotificationSettings();
            _onPropertyChanged();
        }
    }
    public bool AdhkarEnabled
    {
        get => _settings.Adhkar.Enabled;
        set
        {
            if (value == AdhkarEnabled) return;
            _settings.Adhkar.Enabled = value;
            _saveAdhkar();
            _logger.LogInformation("Automatic Adhkar audio {State}", value ? "enabled" : "disabled");
        }
    }
    public bool AdhkarRandomOrder
    {
        get => _settings.Adhkar.RandomOrder;
        set { if (value == AdhkarRandomOrder) return; _settings.Adhkar.RandomOrder = value; _saveAdhkar(); }
    }
    public int AdhkarIntervalMinutes
    {
        get => _settings.Adhkar.IntervalMinutes;
        set
        {
            value = Math.Clamp(value, 1, 1440);
            if (value == AdhkarIntervalMinutes) return;
            _settings.Adhkar.IntervalMinutes = value;
            _saveAdhkar();
        }
    }

    /// <summary>Validates and saves a named coordinate location, then selects it.</summary>
    public void AddManualLocation()
    {
        var result = _manualLocations.Create(ManualName, (double?)ManualLatitude ?? double.NaN,
            (double?)ManualLongitude ?? double.NaN, ManualTimeZone, ManualCountry);
        switch (result)
        {
            case LocationInfo location:
                _locationErrorKey = "";
                _settings.SavedLocations = [.. _settings.SavedLocations, location];
                _selectedSavedLocation = location;
                SelectLocation(new LocationResult(location, location.City, location.CountryCode));
                _onPropertyChanged(nameof(SavedLocations));
                _onPropertyChanged(nameof(SelectedSavedLocation));
                _onPropertyChanged(nameof(LocationError));
                _logger.LogInformation("Saved manual location {Id}", location.Id);
                break;
            case string errorKey:
                _locationErrorKey = errorKey;
                _onPropertyChanged(nameof(LocationError));
                _logger.LogWarning("Manual location validation failed: {Reason}", errorKey);
                break;
        }
    }

    /// <summary>Removes only the selected saved entry; recordings and bundled locations are never deleted.</summary>
    public void RemoveSavedLocation()
    {
        if (_selectedSavedLocation is null) return;
        var removed = _selectedSavedLocation;
        _settings.SavedLocations = _settings.SavedLocations.Where(item => !item.Id.Equals(removed.Id, StringComparison.OrdinalIgnoreCase)).ToList();
        _selectedSavedLocation = null;
        if (_location.Id.Equals(removed.Id, StringComparison.OrdinalIgnoreCase))
        {
            var fallback = _locationRepository.Get("geonames-276781");
            SelectLocation(new LocationResult(fallback, fallback.City, fallback.CountryCode));
        }
        _saveNotificationSettings();
        _onPropertyChanged(nameof(SavedLocations));
        _onPropertyChanged(nameof(SelectedSavedLocation));
        _logger.LogInformation("Removed saved location {Id}", removed.Id);
    }

    /// <summary>Assigns a local Ogg file to a prayer or sunrise; its at-time reminder must be enabled.</summary>
    public void SetPrayerAudio(PrayerNotificationRow row, string path)
    {
        if (!AudioPlayer.IsSupportedFile(path)) { _setAudioStatus("AudioFileError"); return; }
        row.AudioPath = path;
        row.AudioEnabled = true;
    }

    /// <summary>Copies unique local Vorbis recordings into the per-user Adhkar folder.</summary>
    public void AddAdhkarFiles(IEnumerable<string> paths)
    {
        if (_adhkarFolder is null) return;
        RefreshAdhkarRecordings();
        var files = _settings.Adhkar.AudioFiles;
        var names = files.Select(BundledAudio.GetFileName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var previousCount = files.Count;
        foreach (var path in paths)
        {
            try
            {
                var name = BundledAudio.GetFileName(path);
                if (names.Contains(name)) { _setAudioStatus("DuplicateAdhkarAudioName"); continue; }
                files.Add(_adhkarFolder.Add(path));
                names.Add(name);
            }
            catch (Exception exception) when (_isRecordingFailure(exception))
            {
                _reportAdhkarFolderError(exception);
            }
        }
        if (files.Count != previousCount) _saveAdhkar();
    }

    /// <summary>Gets or creates the folder for the desktop file manager.</summary>
    public DirectoryInfo? OpenAdhkarFolder() => _adhkarFolder?.OpenFolder();

    /// <summary>Migrates older recordings and drops files confirmed missing, retaining entries on access errors.</summary>
    public void RefreshAdhkarRecordings()
    {
        if (_adhkarFolder is null || _settingsService.StatusKey is "SettingsRecovered" or "SettingsLoadFailed") return;
        var settings = _settings.Adhkar;
        var changed = false;
        for (var index = settings.AudioFiles.Count - 1; index >= 0; index--)
        {
            var path = settings.AudioFiles[index];
            if (BundledAudio.AdhkarFiles.Contains(path, StringComparer.OrdinalIgnoreCase)) continue;
            try
            {
                if (!_adhkarFolder.Exists(path))
                {
                    settings.AudioFiles.RemoveAt(index);
                    settings.DisabledAudioFiles.Remove(path);
                    changed = true;
                }
                else if (!_adhkarFolder.Owns(path))
                {
                    var copy = _adhkarFolder.Add(path, migrating: true);
                    settings.AudioFiles[index] = copy;
                    if (settings.DisabledAudioFiles.Remove(path)) settings.DisabledAudioFiles.Add(copy);
                    if (string.Equals(SelectedAdhkarFile, path, StringComparison.OrdinalIgnoreCase)) SelectedAdhkarFile = copy;
                    changed = true;
                }
            }
            catch (Exception exception) when (_isRecordingFailure(exception))
            {
                _reportAdhkarFolderError(exception);
            }
        }
        if (!changed) return;
        if (SelectedAdhkarFile is { } selected && !settings.AudioFiles.Contains(selected, StringComparer.OrdinalIgnoreCase))
            SelectedAdhkarFile = null;
        _saveAdhkar();
    }

    private bool _canPlayAdhkarFile(string path)
    {
        if (_adhkarFolder is null || BundledAudio.AdhkarFiles.Contains(path, StringComparer.OrdinalIgnoreCase)) return true;
        try
        {
            if (_adhkarFolder.Owns(path) && _adhkarFolder.Exists(path)) return true;
            RefreshAdhkarRecordings();
        }
        catch (Exception exception) when (_isRecordingFailure(exception))
        {
            _reportAdhkarFolderError(exception);
        }
        return false;
    }

    private static bool _isRecordingFailure(Exception exception) => exception is IOException or UnauthorizedAccessException
        or InvalidDataException or ArgumentException or NotSupportedException or OverflowException or System.Security.SecurityException;

    private void _reportAdhkarFolderError(Exception exception)
    {
        if (_audioStatusKey == "AdhkarFolderError") return;
        _logger.LogWarning("Could not access or import a custom Adhkar recording ({ErrorType})", exception.GetType().Name);
        _setAudioStatus("AdhkarFolderError");
    }

    /// <summary>Deletes the confirmed managed recording and removes it from the playlist.</summary>
    public bool RemoveAdhkarFile(string confirmedPath)
    {
        var files = _settings.Adhkar.AudioFiles;
        var index = files.FindIndex(path => path.Equals(confirmedPath, StringComparison.Ordinal));
        if (_adhkarFolder is null || index < 0) return false;
        try
        {
            _adhkarFolder.Delete(confirmedPath);
        }
        catch (Exception exception) when (_isRecordingFailure(exception))
        {
            _reportAdhkarFolderError(exception);
            return false;
        }
        files.RemoveAt(index);
        _settings.Adhkar.DisabledAudioFiles.Remove(confirmedPath);
        if (SelectedAdhkarFile == confirmedPath) SelectedAdhkarFile = null;
        _saveAdhkar();
        return true;
    }

    /// <summary>Moves the selected recording one position earlier in sequential playback order.</summary>
    public void MoveAdhkarUp()
    {
        var files = _settings.Adhkar.AudioFiles;
        var index = files.FindIndex(path => path.Equals(SelectedAdhkarFile, StringComparison.OrdinalIgnoreCase));
        if (index <= 0) return;
        (files[index - 1], files[index]) = (files[index], files[index - 1]);
        _saveAdhkar();
    }

    /// <summary>Tests the next actual prayer popup and configured audio without recording delivery or changing switches.</summary>
    public async Task TestPrayerReminderAsync()
    {
        var now = _timeProvider.GetUtcNow();
        var daily = _calculate(DateOnly.FromDateTime(_locationNow()));
        var prayer = _findCurrentAndNext(daily, now).Next
            ?? _calculate(daily.Date.AddDays(1)).Times.First(time => time.Prayer == Prayer.Fajr);
        DismissTextAdhkar(interruptedByPrayer: true);
        var audioPath = _getPrayerAudioPath(prayer.Prayer, PrayerAlertMoment.AtTime);
        PrayerDue?.Invoke(this, _createPrayerAlert(prayer, PrayerAlertMoment.AtTime, audioPath));
        if (audioPath is not null)
            await _audioPlayer.PlayAsync(audioPath, AudioVolume);
        _logger.LogDebug("Tested prayer reminder for {Prayer}", prayer.Prayer);
    }

    /// <summary>Tests the selected recording or the first enabled entry without changing the interval.</summary>
    public Task TestAdhkarAudioAsync() => _previewAdhkarAudioAsync(SelectedAdhkarFile
        ?? AdhkarFiles.FirstOrDefault(path => !_settings.Adhkar.DisabledAudioFiles.Contains(path)));

    /// <summary>Previews the selected Adhkar recording if its local file is available.</summary>
    public Task PreviewAdhkarAudioAsync() => _previewAdhkarAudioAsync(SelectedAdhkarFile);

    private Task _previewAdhkarAudioAsync(string? path) => path is not null && _canPlayAdhkarFile(path)
        ? PreviewAudioAsync(path) : Task.CompletedTask;

    /// <summary>Previews a selected local file using the same player as scheduled audio.</summary>
    public Task PreviewAudioAsync(string? path) => string.IsNullOrWhiteSpace(path)
        ? Task.CompletedTask : _audioPlayer.PlayAsync(BundledAudio.Resolve(path), AudioVolume);

    /// <summary>Stops current audio, including when the app is accessed through the tray.</summary>
    public Task StopAudioAsync() => _audioPlayer.StopAsync();

    private void _saveAdhkarSwitch() => _saveAdhkar(playlistChanged: false);

    private void _saveAdhkar(bool playlistChanged = true)
    {
        _adhkarScheduler.Reset();
        _saveNotificationSettings();
        if (playlistChanged) _onPropertyChanged(nameof(AdhkarAudioRows));
        _onPropertyChanged(nameof(AdhkarEnabled));
        _onPropertyChanged(nameof(AdhkarRandomOrder));
        _onPropertyChanged(nameof(AdhkarIntervalMinutes));
    }

    private void _onAudioStatusChanged(object? sender, string key) => Dispatcher.UIThread.Post(() =>
    {
        if (!_disposed) _setAudioStatus(key);
    });

    private void _setAudioStatus(string key)
    {
        _audioStatusKey = key;
        _onPropertyChanged(nameof(AudioStatus));
    }
}

/// <summary>One Adhkar recording and its scheduled playback preference.</summary>
public sealed class AdhkarAudioRow(string path, HashSet<string> disabled, Action save)
{
    public string Path { get; } = path;
    public string FileName { get; } = BundledAudio.GetFileName(path);

    /// <summary>Includes the recording in scheduled playback.</summary>
    public bool Enabled
    {
        get => !disabled.Contains(Path);
        set
        {
            if (value ? disabled.Remove(Path) : disabled.Add(Path)) save();
        }
    }
}
