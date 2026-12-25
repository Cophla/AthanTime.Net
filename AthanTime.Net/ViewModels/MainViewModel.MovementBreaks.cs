using AthanTime.Net.Services;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace AthanTime.Net.ViewModels;

/// <summary>Edits per-user movement ideas in SQLite and caches only the current language for the app clock.</summary>
public sealed partial class MainViewModel
{
    private readonly IMovementBreakRepository _movementRepository;
    private readonly MovementBreakScheduler _movementScheduler;
    private MovementBreakPreferences _movementPreferences = new();
    private IReadOnlyList<string> _movementTexts = [];
    private IReadOnlyList<SelectOption<string>> _movementPractices = [];
    private SelectOption<string>? _selectedMovementPractice;
    private LanguageOption _movementEditorLanguage = LocalizationService.Languages[0];
    private string _movementTextDraft = "";
    private bool _movementStorageFailed;
    private bool _movementLoaded;
    private bool _movementPrayerVisible;
    private bool _movementPrayerRaisedThisTick;

    /// <summary>A non-null instruction opens the movement popup; null closes it.</summary>
    public event EventHandler<string?>? MovementBreakChanged;

    public IReadOnlyList<SelectOption<string>> MovementPractices => _movementPractices;
    public bool MovementStorageFailed => _movementStorageFailed;
    public bool MovementSettingsLoaded => _movementLoaded;
    public string MovementStatus => _movementStorageFailed ? _t("MovementStorageError")
        : _movementPreferences.Practices.Count == 0 ? _t("MovementEmpty") : "";
    public string MovementTextDraft { get => _movementTextDraft; set => _set(ref _movementTextDraft, value); }
    public SelectOption<string>? SelectedMovementPractice
    {
        get => _selectedMovementPractice;
        set { if (_set(ref _selectedMovementPractice, value)) _loadMovementDraft(); }
    }
    public LanguageOption MovementEditorLanguage
    {
        get => _movementEditorLanguage;
        set
        {
            if (value is null || !_set(ref _movementEditorLanguage, value)) return;
            _onPropertyChanged(nameof(MovementInstructionDirection));
            _loadMovementDraft();
        }
    }
    /// <summary>Selects instruction text for reminders independently of the editor and app language.</summary>
    public LanguageOption SelectedMovementReminderLanguage
    {
        get => Languages.FirstOrDefault(language => language.Code.Equals(_movementPreferences.Language,
            StringComparison.OrdinalIgnoreCase)) ?? SelectedLanguage;
        set
        {
            if (!_movementLoaded || value is null || !Languages.Contains(value)
                || value.Code == _movementPreferences.Language) return;
            _movementPreferences.Language = value.Code;
            _saveMovementBreaks(languageChanged: true);
        }
    }

    public Avalonia.Media.FlowDirection MovementInstructionDirection => MovementEditorLanguage.IsRightToLeft
        ? Avalonia.Media.FlowDirection.RightToLeft : Avalonia.Media.FlowDirection.LeftToRight;
    public bool MovementBreaksEnabled
    {
        get => _movementPreferences.Enabled;
        set { if (_movementLoaded && value != MovementBreaksEnabled) { _movementPreferences.Enabled = value; _saveMovementBreaks(); } }
    }
    public int MovementIntervalMinutes
    {
        get => _movementPreferences.IntervalMinutes;
        set
        {
            value = Math.Clamp(value, 1, 1440);
            if (_movementLoaded && value != MovementIntervalMinutes) { _movementPreferences.IntervalMinutes = value; _saveMovementBreaks(); }
        }
    }
    public int MovementDisplaySeconds
    {
        get => _movementPreferences.DisplaySeconds;
        set
        {
            value = Math.Clamp(value, 5, 600);
            if (_movementLoaded && value != MovementDisplaySeconds) { _movementPreferences.DisplaySeconds = value; _saveMovementBreaks(); }
        }
    }

    /// <summary>Explicitly reloads the saved database after a storage failure; never retries disk access on every tick.</summary>
    public void ReloadMovementBreaks() => _reloadMovementBreaks(startup: false);

    private void _reloadMovementBreaks(bool startup)
    {
        try
        {
            _movementPreferences = startup ? _movementRepository.LoadForStartup() : _movementRepository.Load();
            _movementLoaded = true;
            _movementStorageFailed = false;
        }
        catch (Exception exception) when (_movementStorageException(exception))
        {
            _movementLoaded = false;
            _movementStorageFailed = true;
            _logger.LogWarning("Movement preferences could not be loaded ({ErrorType})", exception.GetType().Name);
        }
        _resetMovementBreaks();
        _refreshMovementTexts();
        if (_movementLoaded) _loadMovementDraft();
    }

    /// <summary>Exports the current movement configuration and all translations to a local JSON file.</summary>
    public bool ExportMovementBreaks(string path)
    {
        if (!_movementLoaded) return false;
        try
        {
            _movementRepository.Export(_movementPreferences, path);
            _logger.LogInformation("Exported movement reminders");
            return true;
        }
        catch (Exception exception) when (_movementStorageException(exception))
        {
            _logger.LogWarning("Movement reminder export failed ({ErrorType})", exception.GetType().Name);
            return false;
        }
    }

    /// <summary>Validates a movement JSON file without changing the active database or reminders.</summary>
    public MovementBreakPreferences? ReadMovementBreaksImport(string path)
    {
        try
        {
            var imported = _movementRepository.ReadImport(path);
            _logger.LogInformation("Validated movement reminder import");
            return imported;
        }
        catch (Exception exception) when (_movementStorageException(exception))
        {
            _logger.LogWarning("Movement reminder import was rejected ({ErrorType})", exception.GetType().Name);
            return null;
        }
    }

    /// <summary>Replaces movement preferences only after the caller has confirmed a validated import.</summary>
    public bool ApplyImportedMovementBreaks(MovementBreakPreferences imported)
    {
        if (!_movementLoaded) return false;
        try
        {
            _movementRepository.Save(imported);
            _movementPreferences = imported;
            _movementStorageFailed = false;
            _resetMovementBreaks();
            _refreshMovementTexts();
            SelectedMovementPractice = MovementPractices.FirstOrDefault();
            _logger.LogInformation("Applied movement reminder import with {PracticeCount} ideas", imported.Practices.Count);
            return true;
        }
        catch (Exception exception) when (_movementStorageException(exception))
        {
            _movementStorageFailed = true;
            _resetMovementBreaks();
            _refreshMovementTexts();
            _logger.LogWarning("Imported movement reminders could not be saved ({ErrorType})", exception.GetType().Name);
            return false;
        }
    }

    /// <summary>Adds an original instruction in the selected editor language without online translation.</summary>
    public void AddMovementPractice()
    {
        if (!_movementLoaded) return;
        var text = MovementTextDraft.Trim();
        if (text.Length is < 1 or > 1000 || _movementPreferences.Practices.Count >= 100) return;
        var practice = new MovementPractice("custom-" + Guid.NewGuid().ToString("N"),
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { [MovementEditorLanguage.Code] = text });
        _movementPreferences.Practices.Add(practice);
        _saveMovementBreaks();
        SelectedMovementPractice = MovementPractices.First(item => item.Value == practice.Id);
    }

    /// <summary>Saves just the selected language of an idea, retaining its other translations.</summary>
    public void UpdateMovementPractice()
    {
        if (!_movementLoaded) return;
        var index = _movementPreferences.Practices.FindIndex(item => item.Id == SelectedMovementPractice?.Value);
        var text = MovementTextDraft.Trim();
        if (index < 0 || text.Length is < 1 or > 1000) return;
        var practice = _movementPreferences.Practices[index];
        var translations = new Dictionary<string, string>(practice.Texts, StringComparer.OrdinalIgnoreCase)
        { [MovementEditorLanguage.Code] = text };
        _movementPreferences.Practices[index] = new MovementPractice(practice.Id, translations);
        _saveMovementBreaks();
    }

    /// <summary>Removes one complete idea and its translations; an empty saved list stays empty.</summary>
    public void RemoveMovementPractice()
    {
        if (!_movementLoaded) return;
        if (SelectedMovementPractice is null) return;
        _movementPreferences.Practices.RemoveAll(item => item.Id == SelectedMovementPractice.Value);
        _selectedMovementPractice = null;
        MovementTextDraft = "";
        _saveMovementBreaks();
    }

    /// <summary>Previews an idea without enabling reminders, writing settings or advancing automatic rotation.</summary>
    public void TestMovementBreak()
    {
        if (_movementStorageFailed || MovementBusy) return;
        var text = _movementPreferences.Practices.FirstOrDefault(item => item.Id == SelectedMovementPractice?.Value)
            ?.GetText(SelectedMovementReminderLanguage.Code) ?? _movementTexts.FirstOrDefault();
        if (string.IsNullOrWhiteSpace(text)) return;
        _movementScheduler.Preview(text, _movementPreferences.DisplaySeconds, _timeProvider.GetUtcNow());
        _nextReminderUtc = null;
        _logger.LogDebug("Showing movement break preview for {DisplaySeconds} seconds", MovementDisplaySeconds);
        MovementBreakChanged?.Invoke(this, text);
    }

    /// <summary>Closes the idea and starts the configured full pause.</summary>
    public void DismissMovementBreak(bool interruptedByReminder = false)
    {
        if (_movementScheduler.CurrentText is not null)
            _logger.LogDebug("Closed movement break early ({Reason})",
                interruptedByReminder ? "higher-priority reminder" : "dismissed");
        _movementScheduler.Dismiss(_timeProvider.GetUtcNow(), MovementIntervalMinutes);
        _considerDeadline(_movementScheduler.NextDeadline);
        MovementBreakChanged?.Invoke(this, null);
    }

    /// <summary>Closes the idea and postpones the next automatic reminder by five minutes.</summary>
    public void SnoozeMovementBreak()
    {
        if (_movementScheduler.CurrentText is not null) _logger.LogDebug("Snoozed movement break for five minutes");
        _movementScheduler.Dismiss(_timeProvider.GetUtcNow(), 5);
        _nextReminderUtc = null;
        MovementBreakChanged?.Invoke(this, null);
    }

    /// <summary>Tracks actual silent prayer-popup visibility as well as audio priority.</summary>
    public void SetPrayerReminderVisible(bool visible)
    {
        _movementPrayerVisible = visible;
        if (visible) DismissMovementBreak(interruptedByReminder: true);
    }

    private bool MovementBusy => _movementPrayerVisible || _movementPrayerRaisedThisTick
        || _audioPlayer.IsBusy || _textAdhkarScheduler.CurrentText is not null;

    private void _tickMovementBreaks(DateTimeOffset now)
    {
        var blocked = MovementBusy;
        var previousDeadline = _movementScheduler.NextDeadline;
        if (!_movementScheduler.Tick(_movementPreferences, _movementTexts, now, blocked,
            NotificationsPaused || _movementStorageFailed)) return;
        var text = _movementScheduler.CurrentText;
        if (text is not null)
            _logger.LogDebug("Showing movement break reminder for {DisplaySeconds} seconds", MovementDisplaySeconds);
        else
            _logger.LogDebug("Movement break closed by scheduler ({Reason})", blocked ? "higher-priority reminder"
                : now >= previousDeadline ? "expired" : "schedule inactive");
        MovementBreakChanged?.Invoke(this, text);
    }

    private void _resetMovementBreaks()
    {
        _nextReminderUtc = null;
        _movementScheduler.Reset();
        MovementBreakChanged?.Invoke(this, null);
    }

    private void _loadMovementDraft()
    {
        var practice = _movementPreferences.Practices.FirstOrDefault(item => item.Id == SelectedMovementPractice?.Value);
        // Show only the stored translation, never quietly overwrite a fallback in another language.
        MovementTextDraft = practice?.Texts.GetValueOrDefault(MovementEditorLanguage.Code) ?? "";
    }

    private void _refreshMovementTexts()
    {
        var language = SelectedMovementReminderLanguage.Code;
        _movementTexts = _movementPreferences.Practices.Select(item => item.GetText(language)).ToArray();
        var selectedId = _selectedMovementPractice?.Value;
        var previous = _movementPractices.ToDictionary(item => item.Value, StringComparer.OrdinalIgnoreCase);
        _movementPractices = _movementPreferences.Practices.Select(item =>
        {
            var option = previous.GetValueOrDefault(item.Id) ?? new SelectOption<string>(item.Id, "");
            option.Translate(item.GetText(language));
            return option;
        }).ToArray();
        _selectedMovementPractice = _movementPractices.FirstOrDefault(item => item.Value == selectedId);
        _onPropertyChanged(nameof(MovementPractices));
        _onPropertyChanged(nameof(SelectedMovementPractice));
        _onPropertyChanged(nameof(MovementStatus));
        _onPropertyChanged(nameof(MovementStorageFailed));
        _onPropertyChanged(nameof(MovementSettingsLoaded));
        _onPropertyChanged(nameof(MovementBreaksEnabled));
        _onPropertyChanged(nameof(MovementIntervalMinutes));
        _onPropertyChanged(nameof(MovementDisplaySeconds));
        _onPropertyChanged(nameof(SelectedMovementReminderLanguage));
    }

    private void _saveMovementBreaks(bool languageChanged = false)
    {
        // A failed initial load must never turn the fallback empty object into saved user data.
        if (!_movementLoaded) return;
        try
        {
            _movementRepository.Save(_movementPreferences);
            _movementStorageFailed = false;
            if (languageChanged) _logger.LogInformation("Saved movement reminder language {Language}", _movementPreferences.Language);
            else _logger.LogDebug("Saved movement preferences with {PracticeCount} ideas", _movementPreferences.Practices.Count);
        }
        catch (Exception exception) when (_movementStorageException(exception))
        {
            // Keep the visible edits retryable, but never run unsaved automatic reminders.
            _movementStorageFailed = true;
            _logger.LogWarning("Movement preferences could not be saved ({ErrorType})", exception.GetType().Name);
        }
        _resetMovementBreaks();
        _refreshMovementTexts();
    }

    private static bool _movementStorageException(Exception exception) => exception is IOException or InvalidDataException
        or UnauthorizedAccessException or SqliteException or ArgumentException or System.Text.Json.JsonException
        or System.Security.SecurityException;
}
