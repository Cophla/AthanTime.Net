using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AthanTime.Net;
using AthanTime.Net.Models;
using AthanTime.Net.Services;
using AthanTime.Net.ViewModels;

namespace AthanTime.Tests;

/// <summary>Verifies reading duration, hidden intervals, editing and RTL text independently of the clock's UI.</summary>
[Collection("UI")]
public sealed class TextAdhkarTests(UiTestHost ui, ViewModelHarness harness, TextAdhkarScheduler timer)
{
    /// <summary>Legacy copies retain switches, and missing files alone leave the playlist.</summary>
    [Fact]
    public Task CustomRecordingsMigrateAndMissingCopiesAreRemoved() => ui.Run(() =>
    {
        var temp = Directory.CreateTempSubdirectory();
        try
        {
            var profile = temp.CreateSubdirectory("profile");
            var source = Path.Combine(profile.CreateSubdirectory("Adhkar").FullName, "custom.ogg");
            File.Copy(BundledAudio.Takbeer, source);
            var folder = new AdhkarRecordingFolder(profile.FullName);
            Assert.Equal(Path.Combine(profile.FullName, "AdhkarAudio"), folder.DirectoryPath);
            var copy = folder.Add(source);
            harness.Settings.Value.Adhkar.AudioFiles.Add(source);
            harness.Settings.Value.Adhkar.DisabledAudioFiles.Add(source);
            using var vm = harness.Create(adhkarFolder: folder);
            Assert.Contains(copy, vm.AdhkarFiles);
            Assert.Contains(copy, harness.Settings.Value.Adhkar.DisabledAudioFiles);
            Assert.DoesNotContain(source, vm.AdhkarFiles);

            var renamedFolder = folder.DirectoryPath + ".moved";
            Directory.Move(folder.DirectoryPath, renamedFolder);
            File.WriteAllText(folder.DirectoryPath, "Folder path is temporarily occupied");
            vm.RefreshAdhkarRecordings();
            Assert.Contains(copy, vm.AdhkarFiles);
            File.Delete(folder.DirectoryPath);
            Directory.Move(renamedFolder, folder.DirectoryPath);

            File.Delete(copy);
            vm.RefreshAdhkarRecordings();
            Assert.Equal(BundledAudio.AdhkarFiles, vm.AdhkarFiles);
            Assert.Empty(harness.Settings.Value.Adhkar.DisabledAudioFiles);
            Assert.True(File.Exists(source));
        }
        finally { temp.Delete(recursive: true); }
    });

    /// <summary>Custom imports reject bad audio and case-insensitive duplicate names without overwriting files.</summary>
    [Fact]
    public void RecordingFolderCopiesValidAudioAndLeavesNoPartialFiles()
    {
        var temp = Directory.CreateTempSubdirectory();
        try
        {
            var folder = new AdhkarRecordingFolder(Path.Combine(temp.FullName, "profile"));
            var source = Path.Combine(temp.CreateSubdirectory("first").FullName, "custom.ogg");
            File.Copy(BundledAudio.Takbeer, source);
            var copy = folder.Add(source);
            Assert.Equal(Path.Combine(folder.DirectoryPath, "custom.ogg"), copy);
            Assert.Equal(File.ReadAllBytes(source), File.ReadAllBytes(copy));

            var duplicate = Path.Combine(temp.CreateSubdirectory("second").FullName, "CUSTOM.ogg");
            File.Copy(BundledAudio.Athan, duplicate);
            Assert.Throws<IOException>(() => folder.Add(duplicate));
            var invalid = Path.Combine(temp.FullName, "invalid.ogg");
            File.WriteAllText(invalid, "not an Ogg Vorbis recording");
            Assert.ThrowsAny<Exception>(() => folder.Add(invalid));
            Assert.Equal(copy, Assert.Single(Directory.GetFiles(folder.DirectoryPath)));
            Assert.Equal(File.ReadAllBytes(source), File.ReadAllBytes(copy));
            Assert.Throws<InvalidDataException>(() => folder.Delete(source));
            Assert.True(File.Exists(source));
        }
        finally { temp.Delete(recursive: true); }
    }

    /// <summary>One playlist supports custom removal, per-file switches and previews in any language.</summary>
    [Fact]
    public Task RecordingsHaveIndependentSwitchesAndOnlyCustomFilesCanBeRemoved() => ui.RunAsync(async () =>
    {
        var custom = Path.GetFullPath("custom-recording.ogg");
        harness.Settings.Value.Adhkar.AudioFiles = [custom, .. BundledAudio.AdhkarFiles];
        using var vm = harness.Create();
        vm.SelectedLanguage = vm.Languages.Single(language => language.Code == "ar");
        vm.SelectedAdhkarLanguage = vm.Languages.Single(language => language.Code == "fr");
        Assert.Equal(["custom-recording.ogg", "takbeer.ogg", "alhamdu-lillah.ogg", "astaghfirullah.ogg"],
            vm.AdhkarAudioRows.Select(row => row.FileName));
        Assert.All(vm.AdhkarAudioRows, row => Assert.True(row.Enabled));

        const string recording = "bundled:astaghfirullah";
        vm.AdhkarAudioRows.Single(row => row.Path == recording).Enabled = false;
        vm.AdhkarAudioRows.Single(row => row.Path == custom).Enabled = false;
        vm.SelectedAdhkarFile = recording;
        Assert.False(vm.RemoveAdhkarFile(recording));
        Assert.Contains(recording, vm.AdhkarFiles);
        Assert.Contains(recording, harness.Settings.Value.Adhkar.DisabledAudioFiles);
        await vm.TestAdhkarAudioAsync();
        Assert.Equal(BundledAudio.Resolve(recording), Assert.Single(harness.Audio.Played));

        vm.SelectedAdhkarFile = custom;
        Assert.False(vm.RemoveAdhkarFile(custom));
        Assert.Contains(custom, vm.AdhkarFiles);
    });

    /// <summary>Cancel preserves the recording; confirmation deletes the app copy and its saved switch.</summary>
    [Fact]
    public Task RemoveRecordingPromptsBeforeDeleting() => ui.Run(() =>
    {
        var temp = Directory.CreateTempSubdirectory();
        try
        {
            var original = Path.Combine(temp.FullName, "custom.ogg");
            File.Copy(BundledAudio.Takbeer, original);
            var folder = new AdhkarRecordingFolder(temp.FullName);
            var copy = folder.Add(original);
            harness.Settings.Value.Adhkar.AudioFiles.Add(copy);
            harness.Settings.Value.Adhkar.DisabledAudioFiles.Add(copy);
            using var vm = harness.Create(adhkarFolder: folder);
            var window = new MainWindow(vm, Microsoft.Extensions.Logging.Abstractions.NullLogger<MainWindow>.Instance)
                { ForceClose = true };
            try
            {
                window.Show();
                window.FindControl<TabControl>("MainPages")!.SelectedIndex = 1;
                window.FindControl<TabControl>("SettingsPages")!.SelectedIndex = 3;
                window.FindControl<TabControl>("AudioPages")!.SelectedIndex = 1;
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                vm.SelectedAdhkarFile = copy;
                var remove = window.FindControl<Button>("RemoveAdhkarAudioButton")!;
                remove.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.True(File.Exists(copy));
                Assert.Single(window.OwnedWindows).Close(false);
                Dispatcher.UIThread.RunJobs();
                Assert.Contains(copy, vm.AdhkarFiles);
                Assert.True(File.Exists(copy));

                remove.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Single(window.OwnedWindows).Close(true);
                Dispatcher.UIThread.RunJobs();
                Assert.DoesNotContain(copy, vm.AdhkarFiles);
                Assert.DoesNotContain(copy, harness.Settings.Value.Adhkar.DisabledAudioFiles);
                Assert.False(File.Exists(copy));
                Assert.True(File.Exists(original));
            }
            finally { window.Close(); }
        }
        finally { temp.Delete(recursive: true); }
    });

    [Fact]
    public Task CountdownDiagnosticsRecordEventsWithoutReadingText() => ui.Run(() =>
    {
        harness.Settings.Value.NotificationsEnabled = false;
        var logger = new RecordingLogger<MainViewModel>();
        using var vm = harness.Create(viewLogger: logger);
        vm.SelectedAdhkarLanguage = vm.Languages.Single(language => language.Code == "fr");
        vm.TextAdhkarDisplaySeconds = 5;
        const string privateText = "Personal reading for testing";
        vm.SelectedAdhkarText = privateText;
        vm.Tick();
        vm.TestTextAdhkar();
        _advanceSeconds(vm, 7);
        vm.TestTextAdhkar();
        vm.DismissTextAdhkar(interruptedByPrayer: true);

        Assert.Single(logger.Entries, entry => entry.Message == "Saved text Adhkar language fr");
        Assert.Equal(2, logger.Entries.Count(entry => entry.Message.StartsWith("Showing text Adhkar preview", StringComparison.Ordinal)));
        Assert.Single(logger.Entries, entry => entry.Message == "Text Adhkar countdown ended");
        Assert.Single(logger.Entries, entry => entry.Message == "Closed text Adhkar reminder early (prayer reminder)");
        Assert.DoesNotContain(logger.Entries, entry => entry.Message.Contains(privateText, StringComparison.Ordinal));
    });

    [Fact]
    public Task BundledReadingLanguageIsIndependentOfTheInterfaceAndAppliesToPreview() => ui.Run(() =>
    {
        using var vm = harness.Create();
        vm.SelectedLanguage = vm.Languages.Single(language => language.Code == "en");
        vm.IsGeneralAdhkarExpanded = true;
        var original = vm.GeneralAdhkarReading;
        vm.SelectedAdhkarLanguage = vm.Languages.Single(language => language.Code == "fr");
        var french = vm.GeneralAdhkarReading;
        Assert.NotEqual(original, french);
        Assert.Equal("en", vm.SelectedLanguage.Code);
        Assert.Equal("fr", harness.Settings.Value.TextAdhkar.Language);
        Assert.DoesNotMatch("[\u0600-\u06ff]", french);

        vm.SelectedLanguage = vm.Languages.Single(language => language.Code == "ar");
        Assert.Equal(french, vm.GeneralAdhkarReading);
        Assert.Equal(FlowDirection.LeftToRight, vm.AdhkarReadingFlowDirection);
        string? reading = null;
        vm.TextAdhkarChanged += (_, text) => reading = text;
        vm.TestTextAdhkar();
        Assert.NotNull(reading);
        Assert.StartsWith(reading, french, StringComparison.Ordinal);
    });

    [Theory]
    [InlineData(5)]
    [InlineData(60)]
    public Task VisibleReadingClosesAtZeroEvenWhenAutomaticSchedulingIsPaused(int pauseSeconds) => ui.Run(() =>
    {
        using var vm = harness.Create();
        vm.TextAdhkarEnabled = true;
        vm.TextAdhkarDisplaySeconds = 5;
        vm.TextAdhkarPauseMinutes = 1;
        harness.Settings.Value.NotificationsEnabled = false;
        harness.Settings.Value.TextAdhkar.Categories[AdhkarCategory.General].Texts = ["Short reading"];
        TextAdhkarWindow? popup = null;
        vm.TextAdhkarChanged += (_, text) =>
        {
            popup?.Close();
            popup = text is null ? null : new TextAdhkarWindow(vm, text);
            popup?.Show();
        };
        try
        {
            vm.Tick();
            _advanceSeconds(vm, 60);
            var shown = Assert.IsType<TextAdhkarWindow>(popup);
            harness.Settings.Value.NotificationsPausedUntilUtc = harness.Clock.Now.AddSeconds(pauseSeconds);
            _advanceSeconds(vm, 4);
            Assert.True(shown.IsVisible);
            Assert.Equal("0:01", vm.AdhkarCountdown);
            _advanceSeconds(vm, 1);
            Assert.False(shown.IsVisible);
            Assert.Null(popup);
            Assert.Equal("0:00", vm.AdhkarCountdown);
        }
        finally { popup?.Close(); }
    });

    [Fact]
    public Task ReadingWindowGrowsForLongerTextAndKeepsItsControlsOnScreen() => ui.Run(() =>
    {
        using var vm = harness.Create();
        var shortWindow = new TextAdhkarWindow(vm, "Short reading");
        var longWindow = new TextAdhkarWindow(vm, string.Join(' ', Enumerable.Repeat("A longer reading.", 500)));
        shortWindow.Show();
        longWindow.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            Assert.True(longWindow.Bounds.Height > shortWindow.Bounds.Height);
            Assert.InRange(longWindow.Bounds.Height, longWindow.MinHeight, longWindow.MaxHeight);
            Assert.Contains(longWindow.GetVisualDescendants().OfType<Button>(), button =>
                button.Name == "SkipAdhkarButton" && button.IsVisible);
            var screen = Assert.IsType<Avalonia.Platform.Screen>(longWindow.Screens.Primary, exactMatch: false);
            var scale = longWindow.DesktopScaling;
            var frame = PixelSize.FromSize(longWindow.FrameSize ?? longWindow.ClientSize, scale);
            var area = screen.WorkingArea;
            var margin = (int)Math.Ceiling(20 * scale);
            Assert.Equal(area.Right - frame.Width - margin, longWindow.Position.X);
            Assert.Equal(area.Bottom - frame.Height - margin, longWindow.Position.Y);
        }
        finally { longWindow.Close(); shortWindow.Close(); }
    });

    [Theory]
    [InlineData(false, 8, 5, 12)]
    [InlineData(false, 16, 10, 10)]
    [InlineData(true, 8, 5, 12)]
    [InlineData(true, 16, 10, 10)]
    public void ReadingDeadlineUsesTheLongerOfMinimumAndWordDuration(bool preview, int speed, int minimum, int duration)
    {
        var now = new DateTimeOffset(2026, 9, 26, 10, 0, 0, TimeSpan.Zero);
        var settings = new TextAdhkarSettings { Enabled = true, PauseMinutes = 1, DisplaySeconds = minimum };
        const string text = " One two\tthree four five six seven eight nine ten eleven\n  twelve ";
        string[] texts = [text];
        if (preview) timer.Preview(text, settings, now, speed);
        else
        {
            Assert.False(timer.Tick(settings, now, texts, speed));
            now = now.AddMinutes(1);
            Assert.True(timer.Tick(settings, now, texts, speed));
        }
        Assert.False(timer.Tick(settings, now.AddSeconds(duration).AddTicks(-1), texts, speed));
        Assert.Equal(text, timer.CurrentText);
        Assert.True(timer.Tick(settings, now.AddSeconds(duration), texts, speed));
        Assert.Null(timer.CurrentText);
    }

    [Fact]
    public Task ReadingPopupCountsDownAndCanBeSkippedEarly() => ui.Run(() =>
    {
        using var vm = harness.Create();
        vm.ReadingHighlightSpeed = 8;
        vm.TextAdhkarDisplaySeconds = 5;
        const string text = "One two three four five six seven eight";
        vm.SelectedAdhkarText = text;
        vm.TestTextAdhkar();
        var popup = new TextAdhkarWindow(vm, text);
        popup.Closed += (_, _) => vm.DismissTextAdhkar();
        popup.Show();
        try
        {
            var countdown = popup.GetVisualDescendants().OfType<TextBlock>().Single(node => node.Name == "AdhkarCountdown");
            var skip = popup.GetVisualDescendants().OfType<Button>().Single(node => node.Name == "SkipAdhkarButton");
            Assert.Equal("0:08", countdown.Text);
            Assert.Equal(vm["SkipAdhkar"], skip.Content);
            _advanceSeconds(vm, 2);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("0:06", countdown.Text);
            skip.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.False(popup.IsVisible);
            Assert.Equal("0:00", vm.AdhkarCountdown);
        }
        finally { if (popup.IsVisible) popup.Close(); }
    });

    [Fact]
    public void Scheduler_ShowsClosesWaitsAndAdvancesWithoutCatchup()
    {
        var now = new DateTimeOffset(2026, 9, 26, 10, 0, 0, TimeSpan.Zero);
        var settings = new TextAdhkarSettings { Enabled = true, PauseMinutes = 1, DisplaySeconds = 10 };
        string[] texts = ["first", "second"];
        Assert.False(timer.Tick(settings, now, texts));
        Assert.True(timer.Tick(settings, now.AddMinutes(1), texts));
        Assert.Equal("first", timer.CurrentText);
        Assert.False(timer.Tick(settings, now.AddSeconds(69), texts));
        Assert.True(timer.Tick(settings, now.AddSeconds(70), texts));
        Assert.Null(timer.CurrentText);
        Assert.False(timer.Tick(settings, now.AddSeconds(129), texts));
        Assert.True(timer.Tick(settings, now.AddSeconds(130), texts));
        Assert.Equal("second", timer.CurrentText);
        Assert.True(timer.Tick(settings, now.AddDays(1), texts));
        Assert.Null(timer.CurrentText);
        Assert.False(timer.Tick(settings, now.AddDays(1).AddSeconds(1), texts));
        Assert.True(timer.Tick(settings, now.AddDays(1).AddMinutes(1), texts));
        Assert.Equal("first", timer.CurrentText);
    }

    [Fact]
    public void DismissDisableAndEmptyListCloseAndRestartThePause()
    {
        var now = DateTimeOffset.UtcNow;
        var settings = new TextAdhkarSettings { Enabled = true, PauseMinutes = 1, DisplaySeconds = 30 };
        string[] texts = ["first"];
        timer.Tick(settings, now, texts);
        timer.Tick(settings, now.AddMinutes(1), texts);
        timer.Dismiss(settings, now.AddMinutes(1));
        Assert.Null(timer.CurrentText);
        Assert.False(timer.Tick(settings, now.AddSeconds(61), texts));
        Assert.True(timer.Tick(settings, now.AddMinutes(2), texts));
        settings.Enabled = false;
        Assert.True(timer.Tick(settings, now.AddMinutes(2), texts));
        Assert.Null(timer.CurrentText);
        settings.Enabled = true;
        Assert.False(timer.Tick(settings, now.AddDays(1), []));
    }

    [Theory]
    [InlineData("سبحان الله", FlowDirection.RightToLeft)]
    [InlineData("123 — الحمد لله", FlowDirection.RightToLeft)]
    [InlineData("English text", FlowDirection.LeftToRight)]
    public void ReadingDirection_FollowsTextNotUiLanguage(string text, FlowDirection expected) =>
        Assert.Equal(expected, TextAdhkarWindow.ReadingDirection(text));

    [Fact]
    public Task EditingAndLanguageSwitchesPreserveTextAndTiming() => ui.Run(() =>
    {
        harness.Settings.Value.TextAdhkar.Categories[AdhkarCategory.General].Texts = ["سبحان الله", "الحمد لله", "الله أكبر"];
        using var vm = harness.Create();
        vm.AdhkarTextDraft = "A custom reminder\nSecond line";
        vm.AddAdhkarText();
        vm.AdhkarTextDraft = "a CUSTOM reminder\nSecond line";
        vm.AddAdhkarText();
        Assert.Equal(4, vm.AdhkarTexts.Count);
        vm.SelectedAdhkarText = vm.AdhkarTexts[^1];
        vm.AdhkarTextDraft = "Changed reminder";
        vm.UpdateAdhkarText();
        Assert.Equal("Changed reminder", vm.SelectedAdhkarText);
        vm.TextAdhkarEnabled = true;
        vm.TextAdhkarPauseMinutes = 1;
        vm.TextAdhkarDisplaySeconds = 10;
        var changes = new List<string?>();
        vm.TextAdhkarChanged += (_, text) => changes.Add(text);
        vm.Tick();
        // Exercise normal ticking, not sleep recovery, which starts a fresh hidden interval.
        _advanceSeconds(vm, 59);
        foreach (var language in vm.Languages) vm.SelectedLanguage = language;
        Assert.Empty(changes);
        _advanceSeconds(vm, 1);
        Assert.Equal("سبحان الله", Assert.Single(changes));
        _advanceSeconds(vm, 10);
        Assert.Null(changes[^1]);
        vm.RemoveAdhkarText();
        Assert.DoesNotContain("Changed reminder", vm.AdhkarTexts);
        Assert.Equal(3, vm.AdhkarTexts.Count);
    });

    [Theory]
    [InlineData(4, 0, 12, 0, 3, 59, false)]
    [InlineData(4, 0, 12, 0, 4, 0, true)]
    [InlineData(4, 0, 12, 0, 12, 0, false)]
    [InlineData(19, 30, 2, 15, 0, 0, true)]
    [InlineData(19, 30, 2, 15, 2, 15, false)]
    [InlineData(19, 30, 2, 15, 19, 29, false)]
    [InlineData(7, 0, 7, 0, 6, 0, true)]
    public void DailyWindowChecksMinuteBoundariesAndDisabledCategories(
        int startHour, int startMinute, int endHour, int endMinute, int hour, int minute, bool expected)
    {
        var schedule = new AdhkarCategorySettings { Start = new(startHour, startMinute), End = new(endHour, endMinute) };
        Assert.Equal(expected, schedule.IsActive(new(hour, minute)));
        schedule.Enabled = false;
        Assert.False(schedule.IsActive(new(hour, minute)));
    }

    [Fact]
    public Task OverlappingCategoriesShareOneRotationPauseAndPopup() => ui.Run(() =>
    {
        harness.Clock.Now = new(2026, 9, 26, 23, 58, 0, TimeSpan.Zero);
        harness.Settings.Value.NotificationsEnabled = false;
        var settings = harness.Settings.Value.TextAdhkar;
        settings.Enabled = true;
        settings.PauseMinutes = 1;
        settings.Categories[AdhkarCategory.General].Enabled = false;
        settings.Categories[AdhkarCategory.Morning] = new() { Start = new(23, 58), End = new(0, 3), Texts = ["first", "shared"] };
        settings.Categories[AdhkarCategory.Evening] = new() { Start = new(23, 58), End = new(0, 3), Texts = ["SHARED", "last"] };
        settings.Categories[AdhkarCategory.Travel] = new() { Texts = ["Archived reading"] };
        using var vm = harness.Create();
        var events = new List<string?>();
        vm.TextAdhkarChanged += (_, text) => events.Add(text);
        vm.Tick();
        _advanceSeconds(vm, 194);
        Assert.Equal(new string?[] { "first", null, "shared", null, "last" }, events);
        _advanceSeconds(vm, 150);
        Assert.Equal(new string?[] { "first", null, "shared", null, "last", null, "first", null }, events);
    });

    [Fact]
    public Task PersonalizedTextsUseTheirOwnDailyWindowAndCanBePreviewed() => ui.Run(() =>
    {
        harness.Clock.Now = new(2026, 9, 26, 9, 59, 59, TimeSpan.Zero);
        harness.Settings.Value.NotificationsEnabled = false;
        var settings = harness.Settings.Value.TextAdhkar;
        settings.Enabled = true;
        settings.PauseMinutes = 1;
        foreach (var category in settings.Categories.Values) category.Enabled = false;

        using var vm = harness.Create();
        vm.SelectedAdhkarCategory = vm.AdhkarCategories.Single(option => option.Value == AdhkarCategory.Personalized);
        vm.AdhkarStartTime = TimeSpan.FromHours(10);
        vm.AdhkarEndTime = new TimeSpan(10, 2, 0);
        vm.AdhkarCategoryEnabled = true;
        var events = new List<string?>();
        vm.TextAdhkarChanged += (_, text) => events.Add(text);
        vm.TestTextAdhkar();
        Assert.Empty(events);

        vm.AdhkarTextDraft = "My own reading";
        vm.AddAdhkarText();
        Assert.Empty(settings.Categories[AdhkarCategory.General].Texts);
        vm.TestTextAdhkar();
        Assert.Equal("My own reading", events.Last());
        vm.SelectedAdhkarText = "My own reading";
        vm.AdhkarTextDraft = "My edited reading";
        vm.UpdateAdhkarText();
        events.Clear();

        vm.Tick();
        Assert.Empty(events);
        _advanceSeconds(vm, 1);
        Assert.Empty(events);
        _advanceSeconds(vm, 60);
        Assert.Equal("My edited reading", Assert.Single(events));
        _advanceSeconds(vm, 120);
        Assert.Equal(new string?[] { "My edited reading", null }, events);

        vm.SelectedAdhkarText = "My edited reading";
        vm.RemoveAdhkarText();
        Assert.Empty(vm.AdhkarTexts);
    });

    [Fact]
    public Task StaggeredCategoryWindowsChangeTheQueueWithoutRestartingThePause() => ui.Run(() =>
    {
        var start = new DateTimeOffset(2026, 9, 26, 9, 57, 0, TimeSpan.Zero);
        harness.Clock.Now = start;
        harness.Settings.Value.NotificationsEnabled = false;
        var settings = harness.Settings.Value.TextAdhkar;
        settings.Enabled = true;
        settings.PauseMinutes = 1;
        settings.Categories[AdhkarCategory.General].Enabled = false;
        settings.Categories[AdhkarCategory.Morning] = new() { Start = new(9, 57), End = new(10, 1), Texts = ["Morning reading"] };
        settings.Categories[AdhkarCategory.Evening] = new() { Start = new(9, 59), End = new(10, 2), Texts = ["Evening reading"] };
        using var vm = harness.Create();
        var events = new List<(DateTimeOffset Time, string? Text)>();
        vm.TextAdhkarChanged += (_, text) => events.Add((harness.Clock.Now, text));

        vm.Tick();
        _advanceSeconds(vm, 360);

        Assert.Equal(new (DateTimeOffset Time, string? Text)[]
        {
            (start.AddSeconds(60), "Morning reading"),
            (start.AddSeconds(65), null),
            (start.AddSeconds(125), "Morning reading"),
            (start.AddSeconds(130), null),
            (start.AddSeconds(190), "Evening reading"),
            (start.AddSeconds(195), null),
            (start.AddSeconds(255), "Evening reading"),
            (start.AddSeconds(260), null)
        }, events);
    });

    [Fact]
    public Task SmallWindowDoesNotActivateAndFollowsThemeAndLanguage() => ui.Run(() =>
    {
        using var vm = harness.Create();
        var popup = new TextAdhkarWindow(vm, "سبحان الله");
        popup.Show();
        try
        {
            Assert.False(popup.ShowActivated);
            Assert.False(popup.ShowInTaskbar);
            Assert.Equal(400, popup.Width);
            vm.SelectedLanguage = vm.Languages.Single(language => language.Code == "ar");
            vm.UseDarkMode = true;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(FlowDirection.RightToLeft, popup.FlowDirection);
            Assert.Equal(vm.SelectedTheme, popup.RequestedThemeVariant);
            Assert.Equal(vm["TextAdhkar"], popup.Title);
        }
        finally { popup.Close(); }
    });

    [Theory]
    [InlineData(false, " \te\u0301lan,\n  calme ", "e\u0301lan,", "calme", 8, 1000)]
    [InlineData(true, "سُبحان\u00a0الله", "سُبحان", "الله", 4, 2000)]
    [InlineData(false, "Read slowly", "Read", "slowly", 16, 500)]
    public Task ReadingAccentHighlightsWholeWordsAtTheSelectedPace(
        bool movement, string text, string firstWord, string secondWord, int speed, int milliseconds) => ui.Run(() =>
    {
        using var vm = harness.Create();
        vm.ReadingHighlightSpeed = speed;
        Window popup = movement ? new MovementBreakWindow(vm, text) : new TextAdhkarWindow(vm, text);
        var name = movement ? "MovementText" : "AdhkarReadingText";
        popup.Show();
        try
        {
            var accent = popup.GetVisualDescendants().OfType<SelectableTextBlock>().Single(node => node.Name == name);
            var clock = Assert.IsType<DispatcherTimer>(accent.GetType().GetField("_timer",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(accent));
            Assert.True(clock.IsEnabled);
            Assert.Equal(TimeSpan.FromMilliseconds(milliseconds), clock.Interval);
            Assert.Equal(text, accent.Text);
            Assert.Equal(TextAdhkarWindow.ReadingDirection(text), accent.FlowDirection);
            Assert.IsAssignableFrom<IBrush>(accent.SelectionForegroundBrush);
            Assert.Equal(firstWord, accent.SelectedText);
            var width = accent.TextLayout.Width;
            accent.ClearSelection();
            Assert.Equal(width, accent.TextLayout.Width, 1);
            // Step the open popup without sleeping or depending on dispatcher timing.
            accent.GetType().GetMethod("_advance", System.Reflection.BindingFlags.Instance |
                System.Reflection.BindingFlags.NonPublic)!.Invoke(accent, null);
            Assert.Equal(secondWord, accent.SelectedText);
            popup.Close();
            Assert.False(clock.IsEnabled);
        }
        finally { if (popup.IsVisible) popup.Close(); }
    });

    [Fact]
    public Task ReadingSectionsRenderOnDemandAndPersonalizedPanelOpensTheSharedEditor() => ui.Run(() =>
    {
        using var vm = harness.Create();
        var window = new MainWindow(vm, Microsoft.Extensions.Logging.Abstractions.NullLogger<MainWindow>.Instance) { ForceClose = true };
        window.Show();
        try
        {
            window.FindControl<TabControl>("MainPages")!.SelectedIndex = 1;
            window.FindControl<TabControl>("SettingsPages")!.SelectedIndex = 3;
            window.FindControl<TabControl>("AudioPages")!.SelectedIndex = 2;
            var selector = window.FindControl<ComboBox>("AdhkarCategorySelector")!;
            var start = window.FindControl<TimePicker>("AdhkarStartPicker")!;
            var end = window.FindControl<TimePicker>("AdhkarEndPicker")!;
            var personalizedHelp = window.FindControl<TextBlock>("PersonalizedAdhkarHelp")!;
            var personalizedSection = window.FindControl<Expander>("PersonalizedAdhkarSection")!;
            var manage = window.FindControl<Button>("ManagePersonalizedAdhkarButton")!;
            var personalReadings = window.FindControl<ItemsControl>("PersonalizedAdhkarReadings")!;
            selector.SelectedItem = vm.AdhkarCategories.Single(item => item.Value == AdhkarCategory.Evening);
            Assert.Null(window.FindControl<Expander>("TravelAdhkarSection"));
            Assert.DoesNotContain(vm.AdhkarCategories, option => option.Value == AdhkarCategory.Travel);
            Assert.Empty(vm.MorningAdhkarReading);
            Assert.Empty(vm.EveningAdhkarReading);
            string[] captions = ["MorningAdhkar", "EveningAdhkar", "GeneralAdhkar"];
            foreach (var language in vm.Languages)
            foreach (var dark in new[] { false, true })
            {
                vm.SelectedLanguage = language;
                vm.UseDarkMode = dark;
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(AdhkarCategory.Evening, vm.SelectedAdhkarCategory.Value);
                Assert.Equal(vm["EveningAdhkar"], vm.SelectedAdhkarCategory.Label);
                Assert.Equal(TimeSpan.FromHours(16), start.SelectedTime);
                Assert.Equal(TimeSpan.Zero, end.SelectedTime);
                window.UpdateLayout();
                foreach (var picker in new[] { start, end })
                {
                    var values = picker.GetVisualDescendants().OfType<TextBlock>()
                        .Where(text => text.IsEffectivelyVisible && int.TryParse(text.Text, out _)).ToArray();
                    Assert.Equal(2, values.Length);
                    Assert.All(values, text =>
                    {
                        var center = text.TranslatePoint(new Point(0, text.Bounds.Height / 2), picker)!.Value;
                        Assert.InRange(Math.Abs(center.Y - picker.Bounds.Height / 2), 0, 1);
                    });
                }
                Assert.False(personalizedHelp.IsVisible);
                var personalized = vm.AdhkarCategories.Single(option => option.Value == AdhkarCategory.Personalized);
                Assert.Equal(vm["PersonalizedAdhkar"], personalized.Label);
                Assert.NotEqual("PersonalizedAdhkar", personalized.Label);
                Assert.Empty(vm.PersonalizedAdhkarReadings);
                personalizedSection.IsExpanded = true;
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                Assert.Equal(personalized.Label, personalizedSection.Header);
                Assert.Equal(vm["ManagePersonalizedAdhkar"], manage.Content);
                Assert.True(manage.IsEffectivelyVisible);
                manage.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Dispatcher.UIThread.RunJobs();
                Assert.Same(personalized, selector.SelectedItem);
                Assert.True(selector.IsFocused);
                Assert.True(personalizedHelp.IsVisible);
                Assert.Equal(vm["PersonalizedAdhkarHelp"], personalizedHelp.Text);
                if (vm.AdhkarTexts.Count == 0)
                {
                    Assert.Empty(personalReadings.Items);
                    vm.AdhkarTextDraft = "My personal reading";
                    vm.AddAdhkarText();
                }
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                Assert.Contains(personalReadings.GetVisualDescendants().OfType<TextBlock>(),
                    block => block.Text == "My personal reading" && block.IsEffectivelyVisible);
                personalizedSection.IsExpanded = false;
                selector.SelectedItem = vm.AdhkarCategories.Single(option => option.Value == AdhkarCategory.Evening);
                for (var index = 0; index < captions.Length; index++)
                {
                    var caption = captions[index];
                    var section = window.FindControl<Expander>(caption + "Section")!;
                    section.IsExpanded = true;
                    Dispatcher.UIThread.RunJobs();
                    window.UpdateLayout();
                    Assert.Equal(vm[caption], section.Header);
                    var reading = index switch
                    {
                        0 => vm.MorningAdhkarReading,
                        1 => vm.EveningAdhkarReading,
                        _ => vm.GeneralAdhkarReading
                    };
                    Assert.NotEmpty(reading);
                    var rendered = section.GetVisualDescendants().OfType<TextBlock>()
                        .Single(block => block.Text == reading);
                    Assert.True(rendered.IsEffectivelyVisible);
                    section.IsExpanded = false;
                }
            }
            vm.SelectedLanguage = vm.Languages.Single(language => language.Code == "ar");
            Assert.Equal("أذكار الصباح", vm["MorningAdhkar"]);
            Assert.Equal("أذكار المساء", vm["EveningAdhkar"]);
            start.SelectedTime = new TimeSpan(19, 30, 0);
            end.SelectedTime = new TimeSpan(2, 15, 0);
            Dispatcher.UIThread.RunJobs();
            var evening = harness.Settings.Value.TextAdhkar.Categories[AdhkarCategory.Evening];
            Assert.Equal(new TimeOnly(19, 30), evening.Start);
            Assert.Equal(new TimeOnly(2, 15), evening.End);
        }
        finally { window.Close(); }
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

/// <summary>Checks interval semantics, no overlap and no catch-up storms after suspension.</summary>
public sealed class AdhkarSchedulerTests(AdhkarScheduler timer)
{
    /// <summary>Disabled tracks are skipped in both playback orders and an unchecked list has no deadline.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ScheduledPlaybackOnlyUsesEnabledFiles(bool randomOrder)
    {
        var settings = new AdhkarSettings { Enabled = true, RandomOrder = randomOrder, IntervalMinutes = 1,
            AudioFiles = ["disabled.ogg", "enabled.ogg"], DisabledAudioFiles = ["disabled.ogg"] };
        Assert.Null(timer.TakeDue(settings, _start, false));
        Assert.Equal("enabled.ogg", timer.TakeDue(settings, _start.AddMinutes(1), false));
        settings.DisabledAudioFiles.Add("enabled.ogg");
        timer.Reset();
        Assert.Null(timer.TakeDue(settings, _start.AddMinutes(2), false));
        settings.DisabledAudioFiles.Remove("enabled.ogg");
        Assert.Null(timer.TakeDue(settings, _start.AddMinutes(3), false));
        Assert.Equal("enabled.ogg", timer.TakeDue(settings, _start.AddMinutes(4), false));
    }

    private static readonly DateTimeOffset _start = new(2026, 9, 26, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public void SequentialPlaylist_PlaysOnePerIntervalAndWraps()
    {
        var settings = new AdhkarSettings { Enabled = true, IntervalMinutes = 1, AudioFiles = ["a", "b"] };
        Assert.Null(timer.TakeDue(settings, _start, false));
        Assert.Null(timer.TakeDue(settings, _start.AddSeconds(59), false));
        Assert.Equal("a", timer.TakeDue(settings, _start.AddMinutes(1), false));
        Assert.Null(timer.TakeDue(settings, _start.AddMinutes(1), false));
        Assert.Equal("b", timer.TakeDue(settings, _start.AddMinutes(2), false));
        Assert.Equal("a", timer.TakeDue(settings, _start.AddMinutes(3), false));
    }

    [Fact]
    public void BusyIntervalsAreSkippedAndResumeDoesNotQueue()
    {
        var settings = new AdhkarSettings { Enabled = true, IntervalMinutes = 1, AudioFiles = ["a", "b"] };
        timer.TakeDue(settings, _start, false);
        Assert.Null(timer.TakeDue(settings, _start.AddMinutes(1), true));
        Assert.Null(timer.TakeDue(settings, _start.AddMinutes(1).AddSeconds(1), false));
        Assert.Equal("a", timer.TakeDue(settings, _start.AddDays(1), false));
        Assert.Null(timer.TakeDue(settings, _start.AddDays(1).AddSeconds(1), false));
    }

    [Fact]
    public void RandomModeOnlySelectsPlaylistEntriesAndResetRestartsWait()
    {
        var settings = new AdhkarSettings { Enabled = true, RandomOrder = true, IntervalMinutes = 1, AudioFiles = ["a", "b", "c"] };
        timer.TakeDue(settings, _start, false);
        for (var minute = 1; minute <= 100; minute++)
            Assert.Contains(timer.TakeDue(settings, _start.AddMinutes(minute), false), settings.AudioFiles);
        timer.Reset();
        Assert.Null(timer.TakeDue(settings, _start.AddDays(1), false));
        settings.Enabled = false;
        Assert.Null(timer.TakeDue(settings, _start.AddDays(2), false));
        settings.Enabled = true;
        settings.AudioFiles.Clear();
        Assert.Null(timer.TakeDue(settings, _start.AddDays(3), false));
    }
}
