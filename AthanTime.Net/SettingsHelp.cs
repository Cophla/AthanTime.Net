using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using AthanTime.Net.ViewModels;

namespace AthanTime.Net;

/// <summary>A keyboard-accessible question mark with a localized, wrapping tooltip.</summary>
public sealed class SettingHelp : Button
{
    /// <summary>The localized explanation and example.</summary>
    public static readonly StyledProperty<string> ExplanationProperty =
        AvaloniaProperty.Register<SettingHelp, string>(nameof(Explanation), string.Empty);

    /// <summary>Gets or sets the tooltip text.</summary>
    public string Explanation { get => GetValue(ExplanationProperty); set => SetValue(ExplanationProperty, value); }

    protected override Type StyleKeyOverride => typeof(Button);

    /// <summary>Uses the application button theme and exposes the tip to screen readers.</summary>
    public SettingHelp()
    {
        Classes.Add("setting-help");
        Content = "?";
        var text = new TextBlock { MaxWidth = 320, TextWrapping = TextWrapping.Wrap };
        text.Bind(TextBlock.TextProperty, new Binding(nameof(Explanation)) { Source = this });
        text.Bind(FlowDirectionProperty, new Binding(nameof(FlowDirection)) { Source = this });
        Bind(AutomationProperties.NameProperty, new Binding(nameof(Explanation)) { Source = this });
        ToolTip.SetTip(this, text);
    }

    protected override void OnClick()
    {
        base.OnClick();
        // A click should also leave an already-hovered tooltip visible.
        ToolTip.SetIsOpen(this, true);
    }
}

/// <summary>Shows the offline task guide with one screenshot loaded at a time.</summary>
internal sealed class UserGuideWindow : AppWindow
{
    private static readonly (string Title, string Screenshot, (string Label, string Tip)[] Settings)[] _topics =
    [
        ("Location", "location",
            [("SearchPlace", "Search"), ("LocationName", "PlaceName"), ("Latitude", "Latitude"),
            ("Longitude", "Longitude"), ("TimeZone", "Zone"), ("CountryCode", "Country"),
            ("SavedLocations", "SavedPlaces")]),
        ("Today", "today", []),
        ("General", "general",
            [("SettingsTransfer", "Backup"), ("ReadingHighlightSpeed", "Highlight"), ("DarkMode", "Theme"),
            ("EnableLogging", "Logs"), ("DebugLogging", "DebugLogs"), ("LogCleanupIntervalDays", "LogCleanup"),
            ("LogRetentionDays", "LogRetention"), ("CloseToTray", "Tray"), ("StartMinimized", "Minimize"),
            ("StartOnLogin", "Login"), ("NotifyAboutUpdates", "Updates")]),
        ("PrayerClock", "prayer-clock",
            [("AutomaticConvention", "Convention"), ("Method", "Method"), ("Asr", "Asr"),
            ("HighLatitude", "HighLatitude"), ("Clock", "Clock"), ("SummerTimeMode", "SummerMode"),
            ("SummerTimeEnabled", "SummerForced"), ("SummerTimeMinutes", "SummerOffset"),
            ("SummerTimeStart", "SummerRule"), ("SummerTimeEnd", "SummerTimeOfDay"),
            ("NotificationPauseMinutes", "Pause"), ("Adjustments", "PrayerOffset"), ("HijriAdjustment", "Hijri")]),
        ("NotificationSettings", "reminders",
            [("Notifications", "Notifications"), ("NotifyBefore", "Before"), ("NotifyAtTime", "AtTime"),
            ("NotifyAfter", "After"), ("PrayerAudioSwitch", "PrayerAudio"), ("AudioEnabled", "RowAudio"),
            ("Volume", "Volume")]),
        ("Adhkar", "recordings",
            [("EnableAdhkar", "AudioIntervalEnabled"), ("RandomOrder", "AudioShuffle"),
            ("IntervalMinutes", "AudioInterval"), ("Adhkar", "Playlist")]),
        ("TextAdhkar", "readings",
            [("AdhkarLanguage", "TextLanguage"), ("EnableTextAdhkar", "TextEnabled"), ("DisplaySeconds", "TextDuration"),
            ("PauseMinutes", "TextPause"), ("AdhkarCategory", "Category"), ("AdhkarCategoryEnabled", "CategoryEnabled"),
            ("AdhkarScheduleStart", "ScheduleStart"), ("AdhkarScheduleEnd", "ScheduleEnd"), ("PersonalizedAdhkar", "CustomText")]),
        ("MovementBreaks", "movement",
            [("MovementBreaksEnabled", "MovementEnabled"), ("MovementIntervalMinutes", "MovementInterval"),
            ("MovementDisplaySeconds", "MovementDuration"), ("MovementReminderLanguage", "MovementLanguage"),
            ("MovementPracticeList", "MovementPractice"), ("MovementTranslationLanguage", "MovementEditorLanguage"),
            ("MovementPracticeText", "MovementText")])
    ];

    private Bitmap? _screenshot;

    public UserGuideWindow(MainViewModel viewModel) : base(viewModel)
    {
        Title = viewModel["UserGuide"];
        Width = 960;
        Height = 760;
        MinWidth = 520;
        MinHeight = 400;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var topics = new ComboBox { ItemsSource = _topics.Select(topic => viewModel[topic.Title]).ToArray() };
        AutomationProperties.SetName(topics, viewModel["UserGuide"]);
        var overview = new TextBlock { Name = "GuideOverview", TextWrapping = TextWrapping.Wrap };
        var definitions = new StackPanel { Spacing = 12, Margin = new Thickness(8) };
        var settings = new Expander { Name = "GuideSettings", Header = viewModel["GuideSettingsExplained"], Content = definitions };
        var steps = new TextBlock { TextWrapping = TextWrapping.Wrap, LineHeight = 24 };
        var screenshot = new Image { Stretch = Stretch.Uniform, MaxWidth = 880 };
        topics.SelectionChanged += (_, _) =>
        {
            if (topics.SelectedIndex < 0) return;
            var topic = _topics[topics.SelectedIndex];
            overview.Text = viewModel["GuideBenefit" + topic.Title];
            settings.IsVisible = topic.Settings.Length > 0;
            settings.IsExpanded = false;
            definitions.Children.Clear();
            foreach (var (label, tip) in topic.Settings)
            {
                definitions.Children.Add(new StackPanel { Spacing = 3, Children =
                {
                    new TextBlock { Text = viewModel[label], TextWrapping = TextWrapping.Wrap, FontWeight = FontWeight.SemiBold },
                    new TextBlock { Text = viewModel["Tip" + tip], TextWrapping = TextWrapping.Wrap }
                } });
            }
            steps.Text = viewModel["Guide" + topic.Title];
            AutomationProperties.SetName(screenshot, viewModel[topic.Title]);
            screenshot.Source = null;
            _screenshot?.Dispose();
            var uri = new Uri($"avares://AthanTime.Net/Assets/Guide/{topic.Screenshot}.png");
            _screenshot = AssetLoader.Exists(uri) ? _loadScreenshot(uri) : null;
            screenshot.Source = _screenshot;
        };
        topics.SelectedIndex = 0;

        var body = new StackPanel { Spacing = 12, Children =
        {
            new TextBlock { Text = viewModel["GuideIntro"], TextWrapping = TextWrapping.Wrap },
            topics, overview, settings,
            new TextBlock { Text = viewModel["GuideStepsHeading"], FontWeight = FontWeight.SemiBold },
            steps, screenshot
        } };
        var close = new Button { Content = viewModel["GuideClose"], HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right };
        close.Click += (_, _) => Close();
        _SetReadingBody(new ScrollViewer { Content = body }, close, 12);
        Closed += (_, _) =>
        {
            screenshot.Source = null;
            _screenshot?.Dispose();
        };
    }

    private static Bitmap _loadScreenshot(Uri uri)
    {
        using var stream = AssetLoader.Open(uri);
        return new Bitmap(stream);
    }
}
