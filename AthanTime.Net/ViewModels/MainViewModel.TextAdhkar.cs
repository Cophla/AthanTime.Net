using AthanTime.Net.Models;
using AthanTime.Net.Services;
using Microsoft.Extensions.Logging;

namespace AthanTime.Net.ViewModels;

/// <summary>JSON-backed text Adhkar editing and timed popup state.</summary>
public sealed partial class MainViewModel
{
    private readonly TextAdhkarScheduler _textAdhkarScheduler;
    private string _adhkarTextDraft = string.Empty;
    private string? _selectedAdhkarText;
    private SelectOption<AdhkarCategory>? _selectedAdhkarCategory;
    private int _adhkarMinute = -1;
    private int _activeAdhkarCategories = -1;
    private IReadOnlyList<string> _scheduledAdhkarTexts = [];
    private bool _isMorningAdhkarExpanded;
    private bool _isEveningAdhkarExpanded;
    private bool _isGeneralAdhkarExpanded;
    private bool _isPersonalizedAdhkarExpanded;
    private string? _morningAdhkarReading;
    private string? _eveningAdhkarReading;
    private string? _generalAdhkarReading;

    /// <summary>A non-null text opens the small reading window; null closes it.</summary>
    public event EventHandler<string?>? TextAdhkarChanged;

    public IReadOnlyList<SelectOption<AdhkarCategory>> AdhkarCategories { get; } =
    [
        new(AdhkarCategory.General, string.Empty),
        new(AdhkarCategory.Morning, string.Empty),
        new(AdhkarCategory.Evening, string.Empty),
        new(AdhkarCategory.Personalized, string.Empty)
    ];
    public SelectOption<AdhkarCategory> SelectedAdhkarCategory
    {
        get => _selectedAdhkarCategory ?? AdhkarCategories[0];
        set
        {
            if (value is null || value == SelectedAdhkarCategory || !AdhkarCategories.Contains(value)) return;
            _selectedAdhkarCategory = value;
            SelectedAdhkarText = null;
            AdhkarTextDraft = string.Empty;
            _onPropertyChanged();
            _onPropertyChanged(nameof(AdhkarTexts));
            _onPropertyChanged(nameof(AdhkarCategoryEnabled));
            _onPropertyChanged(nameof(AdhkarStartTime));
            _onPropertyChanged(nameof(AdhkarEndTime));
            _onPropertyChanged(nameof(IsPersonalizedAdhkarSelected));
        }
    }

    private AdhkarCategorySettings SelectedAdhkarSchedule => _settings.TextAdhkar.Categories[SelectedAdhkarCategory.Value];
    public bool IsPersonalizedAdhkarSelected => SelectedAdhkarCategory.Value == AdhkarCategory.Personalized;
    public IReadOnlyList<string> AdhkarTexts => SelectedAdhkarSchedule.Texts;
    public bool AdhkarCategoryEnabled
    {
        get => SelectedAdhkarSchedule.Enabled;
        set
        {
            if (value == AdhkarCategoryEnabled) return;
            SelectedAdhkarSchedule.Enabled = value;
            _saveTextAdhkar();
            _onPropertyChanged();
        }
    }
    public TimeSpan? AdhkarStartTime
    {
        get => SelectedAdhkarSchedule.Start.ToTimeSpan();
        set => _saveAdhkarTime(value, isStart: true);
    }
    public TimeSpan? AdhkarEndTime
    {
        get => SelectedAdhkarSchedule.End.ToTimeSpan();
        set => _saveAdhkarTime(value, isStart: false);
    }

    public bool IsMorningAdhkarExpanded
    {
        get => _isMorningAdhkarExpanded;
        set => _setBundledReadingExpanded(ref _isMorningAdhkarExpanded, ref _morningAdhkarReading, value, nameof(MorningAdhkarReading));
    }
    public bool IsEveningAdhkarExpanded
    {
        get => _isEveningAdhkarExpanded;
        set => _setBundledReadingExpanded(ref _isEveningAdhkarExpanded, ref _eveningAdhkarReading, value, nameof(EveningAdhkarReading));
    }
    public bool IsGeneralAdhkarExpanded
    {
        get => _isGeneralAdhkarExpanded;
        set => _setBundledReadingExpanded(ref _isGeneralAdhkarExpanded, ref _generalAdhkarReading, value, nameof(GeneralAdhkarReading));
    }
    public bool IsPersonalizedAdhkarExpanded
    {
        get => _isPersonalizedAdhkarExpanded;
        set
        {
            if (_set(ref _isPersonalizedAdhkarExpanded, value)) _onPropertyChanged(nameof(PersonalizedAdhkarReadings));
        }
    }
    public IReadOnlyList<string> PersonalizedAdhkarReadings => IsPersonalizedAdhkarExpanded
        ? _settings.TextAdhkar.Categories[AdhkarCategory.Personalized].Texts : [];
    public string MorningAdhkarReading => IsMorningAdhkarExpanded
        ? _morningAdhkarReading ??= _bundledReading(AdhkarCategory.Morning) : string.Empty;
    public string EveningAdhkarReading => IsEveningAdhkarExpanded
        ? _eveningAdhkarReading ??= _bundledReading(AdhkarCategory.Evening) : string.Empty;
    public string GeneralAdhkarReading => IsGeneralAdhkarExpanded
        ? _generalAdhkarReading ??= _bundledReading(AdhkarCategory.General) : string.Empty;

    private void _setBundledReadingExpanded(ref bool expanded, ref string? reading, bool value, string readingProperty,
        [System.Runtime.CompilerServices.CallerMemberName] string? property = null)
    {
        if (!value) reading = null;
        if (_set(ref expanded, value, property)) _onPropertyChanged(readingProperty);
    }

    // Keep formatted text only while its section is open and its translation is current.
    private void _clearBundledReadings() =>
        _morningAdhkarReading = _eveningAdhkarReading = _generalAdhkarReading = null;

    private string _bundledReading(AdhkarCategory category) =>
        string.Join("\n\n", _defaultAdhkar.GetTexts(_settings.Language, category, includeReadingDetails: true));
    public string AdhkarTextDraft { get => _adhkarTextDraft; set => _set(ref _adhkarTextDraft, value); }
    public string? SelectedAdhkarText
    {
        get => _selectedAdhkarText;
        set
        {
            if (!_set(ref _selectedAdhkarText, value)) return;
            if (value is not null) AdhkarTextDraft = value;
        }
    }
    public bool TextAdhkarEnabled
    {
        get => _settings.TextAdhkar.Enabled;
        set
        {
            if (value == TextAdhkarEnabled) return;
            _settings.TextAdhkar.Enabled = value;
            _saveTextAdhkar();
            _logger.LogInformation("Automatic text Adhkar {State}", value ? "enabled" : "disabled");
        }
    }
    public int TextAdhkarDisplaySeconds
    {
        get => _settings.TextAdhkar.DisplaySeconds;
        set
        {
            value = Math.Clamp(value, 5, 600);
            if (value == TextAdhkarDisplaySeconds) return;
            _settings.TextAdhkar.DisplaySeconds = value;
            _saveTextAdhkar();
        }
    }
    public int TextAdhkarPauseMinutes
    {
        get => _settings.TextAdhkar.PauseMinutes;
        set
        {
            value = Math.Clamp(value, 1, 1440);
            if (value == TextAdhkarPauseMinutes) return;
            _settings.TextAdhkar.PauseMinutes = value;
            _saveTextAdhkar();
        }
    }

    /// <summary>Adds one complete text; line breaks are preserved and comparisons ignore case.</summary>
    public void AddAdhkarText()
    {
        var text = AdhkarTextDraft.Trim();
        if (text.Length == 0 || AdhkarTexts.Contains(text, StringComparer.OrdinalIgnoreCase)) return;
        SelectedAdhkarSchedule.Texts = [.. AdhkarTexts, text];
        AdhkarTextDraft = string.Empty;
        _saveTextAdhkar();
    }

    /// <summary>Replaces the selected text while preserving list order.</summary>
    public void UpdateAdhkarText()
    {
        var text = AdhkarTextDraft.Trim();
        var index = SelectedAdhkarSchedule.Texts.FindIndex(item => item.Equals(SelectedAdhkarText, StringComparison.OrdinalIgnoreCase));
        if (index < 0 || text.Length == 0) return;
        if (AdhkarTexts.Where((_, i) => i != index).Contains(text, StringComparer.OrdinalIgnoreCase)) return;
        List<string> updated = [.. AdhkarTexts];
        updated[index] = text;
        SelectedAdhkarSchedule.Texts = updated;
        _selectedAdhkarText = text;
        _saveTextAdhkar();
    }

    /// <summary>Removes just the selected text from the JSON list.</summary>
    public void RemoveAdhkarText()
    {
        if (SelectedAdhkarText is null) return;
        SelectedAdhkarSchedule.Texts = AdhkarTexts.Where(text =>
            !text.Equals(SelectedAdhkarText, StringComparison.OrdinalIgnoreCase)).ToList();
        SelectedAdhkarText = null;
        AdhkarTextDraft = string.Empty;
        _saveTextAdhkar();
    }

    /// <summary>Tests the selected category independently of its schedule.</summary>
    public void TestTextAdhkar()
    {
        var now = _timeProvider.GetUtcNow();
        var text = SelectedAdhkarText ?? AdhkarTexts.FirstOrDefault()
            ?? _defaultAdhkar.GetTexts(_settings.Language, SelectedAdhkarCategory.Value).FirstOrDefault();
        if (string.IsNullOrWhiteSpace(text)) return;
        _textAdhkarScheduler.Preview(text, _settings.TextAdhkar, now);
        _nextReminderUtc = null;
        TextAdhkarChanged?.Invoke(this, text);
        _logger.LogDebug("Tested text Adhkar popup");
    }

    /// <summary>Dismisses a reading early and waits the configured pause before continuing.</summary>
    public void DismissTextAdhkar()
    {
        _textAdhkarScheduler.Dismiss(_settings.TextAdhkar, _timeProvider.GetUtcNow());
        _nextReminderUtc = null;
        TextAdhkarChanged?.Invoke(this, null);
    }

    private void _saveTextAdhkar()
    {
        _invalidateAdhkarRotation();
        _textAdhkarScheduler.Reset();
        TextAdhkarChanged?.Invoke(this, null);
        _settingsService.Save(_settings);
        _onPropertyChanged(nameof(AdhkarTexts));
        _onPropertyChanged(nameof(PersonalizedAdhkarReadings));
        _onPropertyChanged(nameof(SelectedAdhkarText));
        _onPropertyChanged(nameof(TextAdhkarEnabled));
        _onPropertyChanged(nameof(TextAdhkarDisplaySeconds));
        _onPropertyChanged(nameof(TextAdhkarPauseMinutes));
        _logger.LogDebug("Saved text Adhkar preferences");
    }

    private void _saveAdhkarTime(TimeSpan? value, bool isStart)
    {
        if (value is not { } time || time < TimeSpan.Zero || time >= TimeSpan.FromDays(1)) return;
        var chosen = new TimeOnly(time.Hours, time.Minutes);
        var schedule = SelectedAdhkarSchedule;
        if (chosen == (isStart ? schedule.Start : schedule.End)) return;
        if (isStart) schedule.Start = chosen;
        else schedule.End = chosen;
        _saveTextAdhkar();
        _onPropertyChanged(isStart ? nameof(AdhkarStartTime) : nameof(AdhkarEndTime));
    }

    private void _invalidateAdhkarRotation()
    {
        _nextReminderUtc = null;
        _adhkarMinute = -1;
        _activeAdhkarCategories = -1;
    }

    private IReadOnlyList<string> _getScheduledAdhkarTexts(DateTime localNow)
    {
        var minute = localNow.Hour * 60 + localNow.Minute;
        if (minute == _adhkarMinute) return _scheduledAdhkarTexts;
        _adhkarMinute = minute;

        var time = new TimeOnly(localNow.Hour, localNow.Minute);
        var active = 0;
        var schedules = _settings.TextAdhkar.Categories;
        foreach (var option in AdhkarCategories)
        {
            var schedule = schedules[option.Value];
            if (schedule.IsActive(time) && (option.Value != AdhkarCategory.Personalized || schedule.Texts.Count > 0))
                active |= 1 << (int)option.Value;
        }
        if (active == _activeAdhkarCategories) return _scheduledAdhkarTexts;

        // Rebuild only when an enabled window opens/closes or preferences change.
        _activeAdhkarCategories = active;
        if (active == 0) return _scheduledAdhkarTexts = [];
        var texts = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var option in AdhkarCategories)
        {
            var category = option.Value;
            if ((active & (1 << (int)category)) == 0) continue;
            var custom = schedules[category].Texts;
            foreach (var text in custom.Count > 0 ? custom : _defaultAdhkar.GetTexts(_settings.Language, category))
                if (seen.Add(text)) texts.Add(text);
        }
        return _scheduledAdhkarTexts = texts;
    }
}
