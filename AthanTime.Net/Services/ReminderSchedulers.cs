using AthanTime.Net.Models;

namespace AthanTime.Net.Services;

/// <summary>A small interval clock: one recording per interval, never a catch-up queue after sleep.</summary>
public sealed class AdhkarScheduler(Random random)
{
    internal DateTimeOffset? NextDeadline => _next;
    private readonly Random _random = random;
    private DateTimeOffset? _next;
    private int _index;

    /// <summary>Restarts the interval when playlist settings change, not when the UI language changes.</summary>
    public void Reset() { _next = null; _index = 0; }

    /// <summary>Returns a due file, skipping occupied intervals so Athan always has priority.</summary>
    public string? TakeDue(AdhkarSettings settings, DateTimeOffset now, bool audioBusy)
    {
        if (!settings.Enabled || settings.AudioFiles.Count == settings.DisabledAudioFiles.Count) { _next = null; return null; }
        var interval = TimeSpan.FromMinutes(Math.Clamp(settings.IntervalMinutes, 1, 1440));
        _next ??= now + interval;
        if (now < _next) return null;
        _next = now + interval;
        if (audioBusy) return null;
        IReadOnlyList<string> enabled = settings.DisabledAudioFiles.Count == 0
            ? settings.AudioFiles
            : settings.AudioFiles.Where(path => !settings.DisabledAudioFiles.Contains(path)).ToArray();
        if (enabled.Count == 0) return null;
        var index = settings.RandomOrder ? _random.Next(enabled.Count) : _index++ % enabled.Count;
        _index %= enabled.Count;
        return enabled[index];
    }
}

/// <summary>Tracks reading and pause deadlines using the app clock.</summary>
public sealed class TextAdhkarScheduler
{
    internal DateTimeOffset? NextDeadline => _hideAt ?? _next;
    internal DateTimeOffset? HideAt => _hideAt;
    private DateTimeOffset? _next;
    private DateTimeOffset? _hideAt;
    private int _index;
    public string? CurrentText { get; private set; }
    /// <summary>Explicit previews can finish while automatic readings are disabled or paused.</summary>
    public bool IsPreview { get; private set; }

    /// <summary>Shows a manual reading without advancing the automatic text index.</summary>
    public void Preview(string text, TextAdhkarSettings settings, DateTimeOffset now,
        int readingSpeed = AppSettings.DefaultReadingHighlightSpeed)
    {
        CurrentText = text;
        IsPreview = true;
        _hideAt = now + ReadingPace.DisplayDuration(text, settings.DisplaySeconds, readingSpeed);
    }

    /// <summary>Clears the current text and restarts at the beginning after a settings change.</summary>
    public void Reset() { CurrentText = null; _next = null; _hideAt = null; _index = 0; IsPreview = false; }

    /// <summary>Updates the visible text. Returns true only when a window must open or close.</summary>
    public bool Tick(TextAdhkarSettings settings, DateTimeOffset now, IReadOnlyList<string> texts,
        int readingSpeed = AppSettings.DefaultReadingHighlightSpeed)
    {
        if (IsPreview) return Expire(settings, now);
        if (!settings.Enabled)
        {
            var wasVisible = CurrentText is not null;
            Reset();
            return wasVisible;
        }
        if (CurrentText is not null) return Expire(settings, now);
        if (texts.Count == 0)
        {
            _next = null;
            _index = 0;
            return false;
        }
        _next ??= now.AddMinutes(Math.Clamp(settings.PauseMinutes, 1, 1440));
        if (now < _next) return false;
        CurrentText = texts[_index % texts.Count];
        _index = (_index + 1) % texts.Count;
        _hideAt = now + ReadingPace.DisplayDuration(CurrentText, settings.DisplaySeconds, readingSpeed);
        return true;
    }

    /// <summary>Closes a due reading independently of whether a new reading can be shown.</summary>
    internal bool Expire(TextAdhkarSettings settings, DateTimeOffset now)
    {
        if (_hideAt is not { } deadline || now < deadline) return false;
        Dismiss(settings, now);
        return true;
    }

    /// <summary>Closes the current reading and starts a full pause, including after sleep or early dismissal.</summary>
    public void Dismiss(TextAdhkarSettings settings, DateTimeOffset now)
    {
        CurrentText = null;
        IsPreview = false;
        _hideAt = null;
        _next = now.AddMinutes(Math.Clamp(settings.PauseMinutes, 1, 1440));
    }
}

/// <summary>Shares word boundaries and timing between the reading highlight and the dismissal deadline.</summary>
internal static class ReadingPace
{
    // Keep the meaning of speeds saved by older versions. A speed of 8 is one word per second.
    public static TimeSpan WordInterval(int speed) => TimeSpan.FromSeconds(8.0 /
        Math.Clamp(speed, AppSettings.MinimumReadingHighlightSpeed, AppSettings.MaximumReadingHighlightSpeed));

    public static TimeSpan DisplayDuration(string text, int minimumSeconds, int speed)
    {
        var position = 0;
        var words = 0;
        while (TryReadWord(text, ref position, out _)) words++;
        var readingTime = WordInterval(speed) * words;
        var minimum = TimeSpan.FromSeconds(Math.Clamp(minimumSeconds, 5, 600));
        return readingTime > minimum ? readingTime : minimum;
    }

    public static bool TryReadWord(string text, ref int position, out int start)
    {
        while (position < text.Length && char.IsWhiteSpace(text[position])) position++;
        start = position;
        while (position < text.Length && !char.IsWhiteSpace(text[position])) position++;
        return start < position;
    }
}

/// <summary>A bounded, device-free movement reminder clock driven only by the existing application tick.</summary>
public sealed class MovementBreakScheduler
{
    internal DateTimeOffset? NextDeadline => _hideAt ?? _next;
    private DateTimeOffset? _next;
    private DateTimeOffset? _hideAt;
    private int _index;
    public string? CurrentText { get; private set; }
    public bool IsPreview { get; private set; }

    /// <summary>Restarts intervals after settings changes, pauses, sleep or clock discontinuities.</summary>
    public void Reset() { _next = null; _hideAt = null; _index = 0; CurrentText = null; IsPreview = false; }

    /// <summary>Shows a test without consuming the next automatic idea.</summary>
    public void Preview(string text, int displaySeconds, DateTimeOffset now)
    {
        CurrentText = text;
        IsPreview = true;
        _hideAt = now.AddSeconds(Math.Clamp(displaySeconds, 5, 600));
    }

    /// <summary>Hides an instruction and waits the chosen number of minutes, preserving rotation.</summary>
    public void Dismiss(DateTimeOffset now, int minutes)
    {
        CurrentText = null;
        IsPreview = false;
        _hideAt = null;
        _next = now.AddMinutes(Math.Clamp(minutes, 1, 1440));
    }

    /// <summary>Returns true only for a popup change; occupied deadlines are skipped, never queued.</summary>
    public bool Tick(MovementBreakPreferences settings, IReadOnlyList<string> texts, DateTimeOffset now,
        bool blocked = false, bool paused = false)
    {
        if (CurrentText is not null)
        {
            if (!blocked && (IsPreview || (settings.Enabled && !paused)) && now < _hideAt) return false;
            Dismiss(now, settings.IntervalMinutes);
            return true;
        }
        if (!settings.Enabled || paused || texts.Count == 0) { _next = null; return false; }
        _next ??= now.AddMinutes(Math.Clamp(settings.IntervalMinutes, 1, 1440));
        if (now < _next) return false;
        _next = now.AddMinutes(Math.Clamp(settings.IntervalMinutes, 1, 1440));
        if (blocked) return false;
        CurrentText = texts[_index % texts.Count];
        _index = (_index + 1) % texts.Count;
        _hideAt = now.AddSeconds(Math.Clamp(settings.DisplaySeconds, 5, 600));
        return true;
    }
}
