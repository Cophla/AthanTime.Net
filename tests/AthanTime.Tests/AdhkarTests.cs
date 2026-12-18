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
            accent.GetType().GetMethod("Advance", System.Reflection.BindingFlags.Instance |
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
