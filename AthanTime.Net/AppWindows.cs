using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Threading;
using AthanTime.Net.Models;
using AthanTime.Net.Services;
using AthanTime.Net.ViewModels;
using Microsoft.Extensions.Logging;

namespace AthanTime.Net;

/// <summary>Shares the main window's live appearance, icon and card surface with secondary windows.</summary>
public closed class AppWindow : Window
{
    /// <summary>Connects a secondary window to the application's selected theme and reading direction.</summary>
    protected AppWindow(MainViewModel viewModel)
    {
        DataContext = viewModel;
        this.Bind(RequestedThemeVariantProperty, new Binding(nameof(viewModel.SelectedTheme)));
        this.Bind(FlowDirectionProperty, new Binding(nameof(viewModel.FlowDirection)));
        Icon = App.CreateDesktopIcon();
    }

    protected void _SetBody(Control body, bool scroll = true)
    {
        var card = new Border { Classes = { "card" }, Margin = new Thickness(12), Child = body };
        Content = scroll ? new ScrollViewer { HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled, Content = card } : card;
    }

    /// <summary>Keeps the reading scrollable and its action buttons visible.</summary>
    protected void _SetReadingBody(Control reading, Control actions, double spacing)
    {
        var panel = new Grid { RowDefinitions = RowDefinitions.Parse("*,Auto"), RowSpacing = spacing };
        panel.Children.Add(new ScrollViewer { Content = reading });
        Grid.SetRow(actions, 1);
        panel.Children.Add(actions);
        _SetBody(panel, scroll: false);
    }
}

/// <summary>Hosts an owner-centered confirmation or information dialog in the shared card.</summary>
internal sealed class AppDialogWindow : AppWindow
{
    public AppDialogWindow(MainViewModel viewModel, Control body) : base(viewModel)
    {
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        _SetBody(body);
    }
}

/// <summary>Shows a release notice without taking focus from the current activity.</summary>
internal sealed class ReleaseNoticeWindow : AppWindow
{
    public ReleaseNoticeWindow(MainViewModel viewModel, PublishedUpdate release, Func<string, Task> openLink) : base(viewModel)
    {
        Width = 400;
        SizeToContent = SizeToContent.Height;
        ShowActivated = false;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Title = viewModel["UpdatesTitle"];
        var message = new TextBlock
        {
            Text = string.Format(viewModel["NewVersionAvailable"], release.Version),
            TextWrapping = TextWrapping.Wrap
        };
        var view = new Button { Content = viewModel["ViewUpdate"], Margin = new Thickness(0, 4, 8, 4) };
        view.Click += async (_, _) =>
        {
            Close();
            await openLink(release.Url);
        };
        var dismiss = new Button { Content = viewModel.OkLabel, Margin = new Thickness(0, 4, 8, 4) };
        dismiss.Click += (_, _) => Close();
        var buttons = new WrapPanel { Children = { view, dismiss } };
        _SetBody(new StackPanel { Spacing = 12, Children = { message, buttons } }, scroll: false);
    }
}

/// <summary>Summarizes the app with explicit browser links and the shared window appearance.</summary>
public sealed class AboutWindow : AppWindow
{
    /// <summary>Uses the owner's browser action so link failures follow the existing localized error path.</summary>
    public AboutWindow(MainViewModel viewModel, Func<string, Task> openLink) : base(viewModel)
    {
        this.Bind(TitleProperty, new Binding(nameof(viewModel.AboutLabel)));
        Width = 560;
        Height = 600;
        MinWidth = 360;
        MinHeight = 300;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var summary = new TextBlock { Name = "AboutSummary", TextWrapping = TextWrapping.Wrap };
        summary.Bind(TextBlock.TextProperty, new Binding(nameof(viewModel.AboutText)));
        var panel = new StackPanel { Spacing = 14 };
        panel.Children.Add(summary);
        var version = new TextBlock { Name = "AboutVersion", FlowDirection = FlowDirection.LeftToRight };
        version.Bind(TextBlock.TextProperty, new Binding(nameof(viewModel.AppVersion)));
        panel.Children.Add(version);
        panel.Children.Add(new TextBlock
        {
            Name = "AboutRuntime",
            FlowDirection = FlowDirection.LeftToRight,
            TextWrapping = TextWrapping.Wrap,
            Text = $"{RuntimeInformation.FrameworkDescription} · {RuntimeInformation.RuntimeIdentifier}\n{RuntimeInformation.OSDescription}"
        });
        AddLink("AboutProjectLink", "ProjectPage", App.ProjectUrl);
        AddLink("AboutReleasesLink", "ReleasesPage", App.ReleasesUrl);
        var close = new Button { HorizontalAlignment = HorizontalAlignment.Right };
        close.Bind(ContentControl.ContentProperty, new Binding(nameof(viewModel.OkLabel)));
        close.Click += (_, _) => Close();
        panel.Children.Add(close);
        _SetBody(panel);

        void AddLink(string name, string captionKey, string url)
        {
            var caption = new TextBlock { Classes = { "caption" } };
            caption.Bind(TextBlock.TextProperty, new Binding($"[{captionKey}]"));
            var link = new Button
            {
                Name = name, HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Content = new TextBlock
                {
                    Text = url, TextWrapping = TextWrapping.Wrap, FlowDirection = FlowDirection.LeftToRight,
                    TextDecorations = new TextDecorationCollection
                    {
                        new TextDecoration { Location = TextDecorationLocation.Underline }
                    }
                }
            };
            link.Click += async (_, _) => await openLink(url);
            panel.Children.Add(caption);
            panel.Children.Add(link);
        }
    }
}

/// <summary>Displays prayer/sunrise reminder text with the main window's card, typography and buttons.</summary>
public sealed class PrayerNotificationWindow : AppWindow
{
    /// <summary>Builds a localized reminder without changing reminder dispatch or expiry.</summary>
    public PrayerNotificationWindow(MainViewModel viewModel, PrayerAlert alert) : base(viewModel)
    {
        Title = alert.Title;
        Width = 460;
        Height = 320;
        CanResize = false;
        Topmost = true;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        var heading = new TextBlock { Text = alert.Title, Classes = { "caption" } };
        var message = new TextBlock { Text = alert.Message, FontSize = 22, FontWeight = FontWeight.Bold };
        var location = new TextBlock { Text = $"{alert.Time} · {alert.LocationName}", Classes = { "caption" } };
        var buttons = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
        if (alert.HasAudio)
        {
            var stop = new Button { Margin = new Thickness(4) };
            stop.Bind(ContentControl.ContentProperty, new Binding("[StopAudio]"));
            stop.Click += async (_, _) => await viewModel.StopAudioAsync();
            buttons.Children.Add(stop);
        }
        var dismiss = new Button { Content = alert.DismissLabel, Margin = new Thickness(4) };
        dismiss.Click += (_, _) => Close();
        buttons.Children.Add(dismiss);
        _SetBody(new StackPanel { Spacing = 12, Children = { heading, message, location, buttons } });
    }
}

/// <summary>A non-activating movement suggestion with the shared theme and app-clock lifetime.</summary>
public sealed class MovementBreakWindow : AppWindow
{
    /// <summary>Shows one original or user-written instruction with a reading accent.</summary>
    public MovementBreakWindow(MainViewModel viewModel, string text) : base(viewModel)
    {
        Width = 440; Height = 340; MinWidth = 260; MinHeight = 220;
        ShowActivated = false; ShowInTaskbar = false; Topmost = true;
        this.Bind(TitleProperty, new Binding("[MovementPopupTitle]"));
        var title = new TextBlock { Classes = { "section" } };
        title.Bind(TextBlock.TextProperty, new Binding("[MovementPopupTitle]"));
        var instruction = new ReadingHighlight(this, text, 22, "MovementText", viewModel.ReadingHighlightSpeed);
        var safety = new TextBlock { Classes = { "caption" }, TextWrapping = TextWrapping.Wrap };
        safety.Bind(TextBlock.TextProperty, new Binding("[MovementSafety]"));
        var done = new Button { Name = "MovementDoneButton", Margin = new Thickness(0, 4, 8, 4) };
        done.Bind(ContentControl.ContentProperty, new Binding("[MovementDismiss]"));
        done.Click += (_, _) => { viewModel.DismissMovementBreak(); Close(); };
        var snooze = new Button { Name = "MovementSnoozeButton", Margin = new Thickness(0, 4, 8, 4) };
        snooze.Bind(ContentControl.ContentProperty, new Binding("[MovementSnooze]"));
        snooze.Click += (_, _) => { viewModel.SnoozeMovementBreak(); Close(); };
        var content = new StackPanel { Spacing = 12, Children = { title, instruction, safety } };
        _SetReadingBody(content, new WrapPanel { Children = { done, snooze } }, spacing: 10);
        Opened += (_, _) =>
        {
            if (Screens.ScreenFromWindow(this) is not { } screen) return;
            var area = screen.WorkingArea;
            var scale = DesktopScaling > 0 ? DesktopScaling : 1;
            // Leave room for native decorations; fit rather than force a minimum off-screen.
            var width = Math.Max(1, area.Width / scale - 40);
            var height = Math.Max(1, area.Height / scale - 80);
            MinWidth = Math.Min(MinWidth, width); MinHeight = Math.Min(MinHeight, height);
            Width = Math.Min(Width, width); Height = Math.Min(Height, height);
            Position = new PixelPoint(area.Right - (int)((Width + 20) * scale),
                area.Bottom - (int)((Height + 60) * scale));
        };
    }
}

/// <summary>A small non-activating reading window; the view-model timer owns its lifetime.</summary>
public sealed class TextAdhkarWindow : AppWindow
{
    /// <summary>Builds a scrollable reading view with live UI language/theme bindings.</summary>
    public TextAdhkarWindow(MainViewModel viewModel, string text, Window? mainWindow = null, ILogger? logger = null) : base(viewModel)
    {
        Width = 400;
        SizeToContent = SizeToContent.Height;
        MinWidth = 280;
        MinHeight = 130;
        MaxHeight = 640;
        var hostScreen = mainWindow is { IsVisible: true, WindowState: not WindowState.Minimized }
            ? Screens.ScreenFromWindow(mainWindow) : null;
        if ((hostScreen ?? Screens.Primary) is { } screen)
        {
            var area = screen.WorkingArea;
            var scale = hostScreen is not null && mainWindow is not null ? mainWindow.DesktopScaling : DesktopScaling;
            Width = Math.Min(Width, Math.Max(1, area.Width / scale - 40));
            MinWidth = Math.Min(MinWidth, Width);
            MaxHeight = Math.Min(MaxHeight, Math.Max(1, area.Height / scale - 80));
            MinHeight = Math.Min(MinHeight, MaxHeight);
            // Start on the correct monitor so its scale is applied before the first layout.
            Position = WindowPositionService.BottomRight(area, PixelSize.FromSize(new Size(Width, MaxHeight), scale),
                (int)Math.Ceiling(20 * scale));
            Opened += (_, _) => Dispatcher.UIThread.Post(() =>
            {
                if (!IsVisible) return;
                var actualScale = DesktopScaling;
                var frame = PixelSize.FromSize(FrameSize ?? ClientSize, actualScale);
                Position = WindowPositionService.BottomRight(area, frame, (int)Math.Ceiling(20 * actualScale));
                logger?.LogDebug("Placed text Adhkar popup on {Monitor} at desktop scale {Scale}",
                    hostScreen is null ? "primary monitor" : "main window monitor", actualScale);
            }, DispatcherPriority.Loaded);
        }
        ShowActivated = false;
        ShowInTaskbar = false;
        Topmost = true;
        this.Bind(TitleProperty, new Binding("[TextAdhkar]"));
        var dismiss = new Button { Name = "SkipAdhkarButton", HorizontalAlignment = HorizontalAlignment.Right };
        dismiss.Bind(ContentControl.ContentProperty, new Binding("[SkipAdhkar]"));
        dismiss.Click += (_, _) => Close();
        var closesIn = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
        closesIn.Bind(TextBlock.TextProperty, new Binding("[AdhkarClosesIn]"));
        var countdown = new TextBlock { Name = "AdhkarCountdown", VerticalAlignment = VerticalAlignment.Center,
            FlowDirection = FlowDirection.LeftToRight };
        countdown.Bind(TextBlock.TextProperty, new Binding(nameof(viewModel.AdhkarCountdown)));
        var actions = new Grid { ColumnDefinitions = ColumnDefinitions.Parse("*,Auto,Auto"), ColumnSpacing = 8 };
        actions.Children.Add(closesIn);
        Grid.SetColumn(countdown, 1);
        actions.Children.Add(countdown);
        Grid.SetColumn(dismiss, 2);
        actions.Children.Add(dismiss);
        var reading = new ReadingHighlight(this, text, 24, "AdhkarReadingText", viewModel.ReadingHighlightSpeed)
            { VerticalAlignment = VerticalAlignment.Center };
        _SetReadingBody(reading, actions, spacing: 12);
    }

    /// <summary>Chooses paragraph direction from its first letter, independent of the UI language.</summary>
    public static FlowDirection ReadingDirection(string text)
    {
        var letter = text.FirstOrDefault(char.IsLetter);
        return letter is >= '\u0590' and <= '\u08ff' or >= '\ufb1d' and <= '\ufdff' or >= '\ufe70' and <= '\ufeff'
            ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
    }
}

/// <summary>Moves the reading highlight one whole word at a time.</summary>
internal sealed class ReadingHighlight : SelectableTextBlock
{
    private readonly DispatcherTimer _timer;
    private int _nextWordStart;

    public ReadingHighlight(Window window, string text, double size, string name, int speed)
    {
        _timer = new DispatcherTimer { Interval = ReadingPace.WordInterval(speed) };
        Text = text;
        Name = name;
        FontSize = size;
        TextWrapping = TextWrapping.Wrap;
        FlowDirection = TextAdhkarWindow.ReadingDirection(text);
        Focusable = false;
        IsHitTestVisible = false;
        SelectionBrush = Brushes.Transparent;
        this.Bind(SelectionForegroundBrushProperty, new DynamicResourceExtension("AccentTextBrush"));

        window.Opened += (_, _) =>
        {
            _timer.Start();
            _advance();
        };
        window.Closed += (_, _) => _timer.Stop();
        _timer.Tick += (_, _) => _advance();
    }

    private void _advance()
    {
        var text = Text!;
        if (!ReadingPace.TryReadWord(text, ref _nextWordStart, out var start))
        {
            ClearSelection();
            _timer.Stop();
            return;
        }

        SelectionStart = start;
        SelectionEnd = _nextWordStart;
    }
}
