using AthanTime.Net.Models;
using AthanTime.Net.Services;
using AthanTime.Net.ViewModels;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace AthanTime.Tests;

/// <summary>Exercises the real calculator through date navigation across automatic daylight-saving changes.</summary>
[Collection("UI")]
public sealed class DateNavigationTests(UiTestHost ui, ViewModelHarness harness, IPrayerCalculator calculator)
{
    [Theory]
    [InlineData(true, "HH:mm:ss")]
    [InlineData(false, "h:mm:ss tt")]
    public Task SidonMaghribShowsCalculatedSecondsAndFiresAtThatSecond(bool use24HourClock, string format) => ui.Run(() =>
    {
        var location = new LocationInfo("sidon-seconds", "Sidon", "LB", 33.5631, 35.3689, "Asia/Beirut");
        var settings = harness.Settings.Value;
        settings.LocationId = location.Id;
        settings.SavedLocations = [location];
        settings.LocationNeedsConfirmation = false;
        settings.UseAutomaticConvention = false;
        settings.MethodId = "Egypt";
        settings.Use24HourClock = use24HourClock;
        settings.NotificationsEnabled = true;
        settings.PrayerAudioEnabled = false;
        foreach (var pair in settings.PrayerNotifications)
        {
            pair.Value.NotifyBefore = false;
            pair.Value.NotifyAtTime = pair.Key == Prayer.Maghrib;
            pair.Value.NotifyAfter = false;
        }
        var day = calculator.Calculate(new DateOnly(2026, 9, 20), location, CalculationMethod.Find("Egypt"),
            settings.AsrJuristic, settings.HighLatitudeRule);
        var maghrib = day.Times.Single(item => item.Prayer == Prayer.Maghrib);
        Assert.NotEqual(0, maghrib.LocalTime.Second);
        var expected = maghrib.LocalTime.ToString(format, System.Globalization.CultureInfo.GetCultureInfo(settings.Language));
        var due = maghrib.UtcTime!.Value;
        harness.Clock.Now = due.AddSeconds(-1);
        using var vm = harness.Create(calculator: calculator);
        var alerts = new List<PrayerAlert>();
        vm.PrayerDue += (_, alert) => alerts.Add(alert);
        vm.Tick();
        Assert.Equal(expected, vm.NextPrayerTime);
        Assert.Equal(expected, vm.PrayerRows.Single(row => row.Name == vm["Maghrib"]).Time);
        Assert.Equal("0:01", vm.Countdown);
        Assert.Empty(alerts);
        harness.Clock.Now = due;
        vm.Tick();
        Assert.Equal(expected, Assert.Single(alerts).Time);
    });

    [Fact]
    public Task PcDateJumpRefreshesSidonNextAthanAndRenderedCountdown() => ui.Run(() =>
    {
        var location = new LocationInfo("sidon-clock", "Sidon", "LB", 33.56, 35.37, "Asia/Beirut");
        harness.Clock.Now = new DateTimeOffset(2026, 11, 15, 12, 0, 0, TimeSpan.Zero);
        harness.Settings.Value.LocationId = location.Id;
        harness.Settings.Value.SavedLocations = [location];
        harness.Settings.Value.Use24HourClock = true;
        using var vm = harness.Create(calculator: calculator);
        var window = new AthanTime.Net.MainWindow { DataContext = vm, ForceClose = true };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            vm.Tick();
            var notifications = new List<string?>();
            vm.PropertyChanged += (_, change) => notifications.Add(change.PropertyName);
            var previousCountdown = vm.Countdown;
            harness.Clock.Now = new DateTimeOffset(2026, 6, 15, 12, 0, 0, TimeSpan.Zero);
            vm.Tick();
            Dispatcher.UIThread.RunJobs();
            Assert.NotEqual(previousCountdown, vm.Countdown);
            Assert.Contains(nameof(vm.Countdown), notifications);
            var texts = window.GetVisualDescendants().OfType<TextBlock>().Select(text => text.Text).ToArray();
            Assert.Contains(vm.Countdown, texts);
            Assert.Contains(vm.NextPrayerTime, texts);
            Assert.True(vm.HasDaylightValue);
            Assert.Contains(vm.DaylightValue, texts);
            Assert.DoesNotContain(previousCountdown, texts);
        }
        finally { window.Close(); }
    });

    [Theory]
    [InlineData("Asia/Beirut", 33.56, 35.37, 3, 28, 60)]
    [InlineData("Asia/Beirut", 33.56, 35.37, 10, 24, -60)]
    [InlineData("Europe/London", 51.5074, -0.1278, 3, 28, 60)]
    [InlineData("Europe/London", 51.5074, -0.1278, 10, 24, -60)]
    public Task AutomaticTimesFollowTheBrowsedDateAndReturnFromTheCache(string zone, double latitude,
        double longitude, int month, int day, int offsetChange) => ui.Run(() =>
    {
        var date = new DateOnly(2026, month, day);
        var location = new LocationInfo("dst-test", "DST test", "", latitude, longitude, zone);
        harness.Clock.Now = new DateTimeOffset(2026, month, day, 12, 0, 0, TimeSpan.Zero);
        harness.Settings.Value.LocationId = location.Id;
        harness.Settings.Value.SavedLocations = [location];
        harness.Settings.Value.MethodId = "MWL";
        harness.Settings.Value.Use24HourClock = true;
        using var vm = harness.Create(calculator: calculator);
        var before = vm.PrayerRows.Select(row => row.Time).ToArray();
        vm.NextDay();
        var expected = calculator.Calculate(date.AddDays(1), location, CalculationMethod.Find("MWL"),
            harness.Settings.Value.AsrJuristic, harness.Settings.Value.HighLatitudeRule);
        Assert.Equal(expected.Times.Select(time => time.LocalTime.ToString("HH:mm:ss")), vm.PrayerRows.Select(row => row.Time));
        Assert.Equal(expected.DaylightDuration?.ToString(@"h\:mm\:ss"), vm.DaylightValue);
        var standard = calculator.Calculate(date.AddDays(1), location, CalculationMethod.Find("MWL"),
            harness.Settings.Value.AsrJuristic, harness.Settings.Value.HighLatitudeRule,
            summerTime: new() { Automatic = false });
        var nextSavings = offsetChange > 0 ? 60 : 0;
        Assert.All(expected.Times.Zip(standard.Times), pair =>
            Assert.Equal(TimeSpan.FromMinutes(nextSavings), pair.First.LocalTime - pair.Second.LocalTime));
        var after = vm.PrayerRows.Select(row => row.Time).ToArray();
        Assert.NotEqual(before[2], after[2]);
        vm.PreviousDay();
        Assert.Equal(before, vm.PrayerRows.Select(row => row.Time));
        vm.NextDay();
        vm.Tick();
        Assert.Equal(after, vm.PrayerRows.Select(row => row.Time));
        vm.Today();
        Assert.Equal(before, vm.PrayerRows.Select(row => row.Time));
    });
}
