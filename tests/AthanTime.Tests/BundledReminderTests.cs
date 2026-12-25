using AthanTime.Net.Models;
using AthanTime.Net.Services;
using AthanTime.Net.ViewModels;
using Serilog.Core;
using Serilog.Events;

namespace AthanTime.Tests;

/// <summary>Checks offline defaults and the global reminder pause without native audio.</summary>
[Collection("UI")]
public sealed class BundledReminderTests(DefaultAdhkarRepository defaults, UiTestHost ui, ViewModelHarness harness,
    LoggingLevelSwitch levelSwitch)
{
    [Fact]
    public Task SuggestedCityCannotSendPrayerRemindersBeforeConfirmationOrReplayPastOnes() => ui.Run(() =>
    {
        harness.Settings.Value.LocationNeedsConfirmation = true;
        foreach (var row in harness.Settings.Value.PrayerNotifications.Values)
        { row.NotifyBefore = false; row.NotifyAfter = false; }
        var dhuhr = harness.Settings.Value.PrayerNotifications[AthanTime.Net.Models.Prayer.Dhuhr];
        dhuhr.NotifyAfter = true; dhuhr.MinutesAfter = 1;
        harness.Clock.Now = new DateTimeOffset(2026, 9, 26, 11, 59, 58, TimeSpan.Zero);
        using var vm = harness.Create();
        var alerts = new List<PrayerAlert>();
        vm.PrayerDue += (_, alert) => alerts.Add(alert);
        vm.Tick();
        _advanceSeconds(vm, 3);
        Assert.Empty(alerts);
        vm.ConfirmLocation();
        var saves = harness.Settings.Saves;
        vm.ConfirmLocation();
        Assert.Equal(saves, harness.Settings.Saves);
        vm.Tick();
        Assert.Empty(alerts);
        _advanceSeconds(vm, 59);
        Assert.Single(alerts);
        Assert.Equal(PrayerAlertMoment.After, alerts[0].Moment);
        Assert.False(harness.Settings.Value.LocationNeedsConfirmation);
    });

    [Fact]
    public void BundledRecordingsAreLocalOggFiles()
    {
        Assert.True(AudioPlayer.IsSupportedFile(BundledAudio.Athan));
        Assert.True(AudioPlayer.IsSupportedFile(BundledAudio.Takbeer));
    }

    [Theory]
    [InlineData("BUNDLED:ADHAN", "adhan.ogg")]
    [InlineData("Bundled:Takbeer", "takbeer.ogg")]
    public void BundledIdentifiersResolveToInstallationLocalRecordings(string id, string fileName) =>
        Assert.Equal(Path.Combine(AppContext.BaseDirectory, "Assets", "Audio", fileName), BundledAudio.Resolve(id));

    [Fact]
    public void CustomPathsAndUnknownIdentifiersAreNotRewritten()
    {
        var path = Path.Combine(Path.GetTempPath(), "custom.ogg");
        Assert.Equal(path, BundledAudio.Resolve(path));
        Assert.Equal("bundled:unknown", BundledAudio.Resolve("bundled:unknown"));
    }

    [Fact]
    public void BundledCitationsUseReadablePunctuation()
    {
        var readings = defaults.GetTexts("en", AdhkarCategory.Morning, includeReadingDetails: true)
            .Concat(defaults.GetTexts("en", AdhkarCategory.Evening, includeReadingDetails: true))
            .Concat(defaults.GetTexts("en", AdhkarCategory.General, includeReadingDetails: true));
        var sources = readings.Select(text => text[(text.LastIndexOf('\n') + 1)..]).ToArray();
        Assert.Contains("Qur’an 2:255", sources);
        Assert.Contains("Qur’an 112–114 · Abu Dawud 5082", sources);
        Assert.Contains("Ahmad 3/406–407", sources);
        Assert.All(sources, source => Assert.DoesNotMatch("[\u00E2\u0622\uFFFD]", source));
    }

    [Theory]
    [InlineData("en")]
    [InlineData("ar")]
    [InlineData("fr")]
    [InlineData("es")]
    [InlineData("tr")]
    [InlineData("de")]
    [InlineData("id")]
    [InlineData("ur")]
    public void HisnulMuslimReadingsRetainOrderCountsAndLocalizedMeanings(string language)
    {
        var morning = defaults.GetTexts(language.ToUpperInvariant(), AdhkarCategory.Morning).ToArray();
        var evening = defaults.GetTexts(language, AdhkarCategory.Evening).ToArray();
        var general = defaults.GetTexts(language, AdhkarCategory.General).ToArray();
        Assert.Equal(24, morning.Length);
        Assert.Equal(22, evening.Length);
        Assert.Equal(10, general.Length);
        using var stream = typeof(DefaultAdhkarRepository).Assembly.GetManifestResourceStream("AthanTime.Net.Data.default-adhkar.json")!;
        using var catalog = System.Text.Json.JsonDocument.Parse(stream);
        var entries = catalog.RootElement.GetProperty("entries").EnumerateArray().ToArray();
        foreach (var entry in entries)
        {
            Assert.False(string.IsNullOrWhiteSpace(entry.GetProperty("source").GetString()));
            var meanings = entry.GetProperty("meanings");
            Assert.Equal(new[] { "ar", "de", "en", "es", "fr", "id", "tr", "ur" },
                meanings.EnumerateObject().Select(meaning => meaning.Name).Order(StringComparer.Ordinal));
            Assert.All(meanings.EnumerateObject(), meaning => Assert.False(string.IsNullOrWhiteSpace(meaning.Value.GetString())));
        }
        // Distinct Arabic variants can share the same translated meaning.
        if (language == "ar") Assert.Equal(15, morning.Intersect(evening, StringComparer.Ordinal).Count());
        if (language == "ar") Assert.Contains("وَإِلَيْكَ النُّشُورُ", morning[4]);
        if (language == "ar") Assert.Contains("وَإِلَيْكَ المَصِيرُ", evening[4]);
        Assert.EndsWith("×3", morning[2]);
        Assert.EndsWith("×100", evening[17]);
        if (language == "ar") Assert.Contains("أَعُوذُ بِكَلِمَاتِ اللَّهِ", evening[^2]);
        if (language == "ar") Assert.Contains("أَسْتَغْفِرُ اللَّهَ العَظِيمَ", general[4]);
        if (language == "ar") Assert.Contains("لَا حَوْلَ وَلَا قُوَّةَ إِلَّا بِاللَّهِ", general[7]);
        if (language == "ar") Assert.Contains("وَعَافِنِي وَارْزُقْنِي", general[8]);
        if (language == "ar")
        {
            Assert.Equal(10, general.Distinct(StringComparer.Ordinal).Count());
            Assert.Empty(general.Intersect(morning.Concat(evening), StringComparer.Ordinal));
        }
        Assert.Empty(defaults.GetTexts(language, AdhkarCategory.Travel));
        checkOrder("morning", morning);
        checkOrder("evening", evening);
        checkOrder("any", general);

        void checkOrder(string period, string[] readings)
        {
            var expected = entries.Where(entry =>
            {
                var value = entry.GetProperty("period").GetString();
                return value == period || (period != "any" && value == "daily");
            }).Select(entry =>
            {
                var text = language == "ar" ? entry.GetProperty("arabic").GetString()
                    : entry.GetProperty("meanings").GetProperty(language).GetString();
                return entry.TryGetProperty("repeats", out var repeats) && repeats.GetInt32() > 1
                    ? text + FormattableString.Invariant($"\n×{repeats.GetInt32()}") : text;
            });
            Assert.Equal(expected, readings);
        }
    }

    [Fact]
    public Task PauseSuppressesTextAndResumesAfterItsOwnInterval() => ui.Run(() =>
    {
        using var vm = harness.Create();
        vm.TextAdhkarEnabled = true;
        vm.TextAdhkarPauseMinutes = 1;
        vm.NotificationPauseMinutes = 2;
        var shown = new List<string?>();
        vm.TextAdhkarChanged += (_, text) => shown.Add(text);
        vm.ToggleNotificationsPause();
        Assert.True(vm.NotificationsPaused);
        // Ordinary timer ticks preserve intervals; a sleep-sized gap intentionally restarts them.
        vm.Tick();
        _advanceSeconds(vm, 60);
        Assert.DoesNotContain(shown, text => text is not null);
        _advanceSeconds(vm, 60);
        Assert.False(vm.NotificationsPaused);
        Assert.Null(harness.Settings.Value.NotificationsPausedUntilUtc);
        _advanceSeconds(vm, 60);
        Assert.Contains(shown, text => text is not null);
    });

    [Fact]
    public Task DefaultPrayerAudioAndDiagnosticSwitchUseSavedSettings() => ui.Run(() =>
    {
        harness.Calculator.Fajr = new TimeOnly(10, 0);
        harness.Settings.Value.PrayerNotifications[AthanTime.Net.Models.Prayer.Fajr].AudioEnabled = true;
        using var vm = harness.Create();
        vm.Tick();
        Assert.Contains(BundledAudio.Athan, harness.Audio.Played);
        vm.DebugLoggingEnabled = true;
        Assert.Equal(LogEventLevel.Debug, levelSwitch.MinimumLevel);
        Assert.True(harness.Settings.Value.DebugLoggingEnabled);
        vm.DebugLoggingEnabled = false;
        Assert.Equal(LogEventLevel.Information, levelSwitch.MinimumLevel);
    });

    private void _advanceSeconds(MainViewModel vm, int seconds)
    {
        for (var second = 0; second < seconds; second++)
        {
            harness.Clock.Now = harness.Clock.Now.AddSeconds(1);
            vm.Tick();
        }
    }
}
