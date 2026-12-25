using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AthanTime.Net;
using Microsoft.Extensions.Logging;

namespace AthanTime.Tests;

/// <summary>Checks localized setting help and the bundled offline guide.</summary>
[Collection("UI")]
public sealed class SettingsGuideTests(UiTestHost ui, ViewModelHarness harness, ILogger<MainWindow> logger)
{
    /// <summary>Click and keyboard activation open the tooltip without closing a visible hover tip.</summary>
    [Fact]
    public Task QuestionMarkOpensItsTooltipEvenIfAlreadyVisible() => ui.Run(() =>
    {
        var help = new SettingHelp { Explanation = "Setting example" };
        var window = new Window { Width = 240, Height = 160, Content = help };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            var center = new Point(help.Bounds.Width / 2, help.Bounds.Height / 2);
            var icon = Assert.IsType<PathIcon>(help.Content);
            var iconCenter = icon.TranslatePoint(new Point(icon.Bounds.Width / 2, icon.Bounds.Height / 2), help)!.Value;
            Assert.InRange(Math.Abs(iconCenter.X - center.X), 0, 0.5);
            Assert.InRange(Math.Abs(iconCenter.Y - center.Y), 0, 0.5);
            var pointer = help.TranslatePoint(center, window)!.Value;
            window.MouseMove(pointer);
            window.MouseDown(pointer, MouseButton.Left);
            window.MouseUp(pointer, MouseButton.Left);
            Assert.True(ToolTip.GetIsOpen(help));

            window.MouseDown(pointer, MouseButton.Left);
            window.MouseUp(pointer, MouseButton.Left);
            Assert.True(ToolTip.GetIsOpen(help));

            ToolTip.SetIsOpen(help, false);
            Assert.True(help.Focus());
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Assert.True(ToolTip.GetIsOpen(help));
        }
        finally { window.Close(); }
    });

    /// <summary>Exercises the settings panes and optionally regenerates guide screenshots.</summary>
    [Fact]
    public Task SettingHelpAndIllustratedGuideRender() => ui.Run(() =>
    {
        var captureDirectory = Environment.GetEnvironmentVariable("ATHANTIME_GUIDE_CAPTURE_DIRECTORY");
        using var vm = harness.Create();
        var window = new MainWindow(vm, logger) { ForceClose = true, Width = 1180, Height = 1080 };
        try
        {
            vm.SelectedLanguage = vm.Languages.Single(language => language.Code == "en");
            vm.UseDarkMode = true;
            window.Show();
            var mainPages = window.FindControl<TabControl>("MainPages")!;
            var settingsPages = window.FindControl<TabControl>("SettingsPages")!;
            _capture("today");
            mainPages.SelectedIndex = 1;
            for (var section = 0; section < settingsPages.ItemCount; section++)
            {
                settingsPages.SelectedIndex = section;
                if (section != 3)
                {
                    _capture(section switch
                    {
                        0 => "general", 1 => "location", 2 => "prayer-clock", _ => "movement"
                    });
                    continue;
                }
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                var audioPages = window.FindControl<TabControl>("AudioPages")!;
                string[] audioTopics = ["reminders", "recordings", "readings"];
                for (var page = 0; page < audioTopics.Length; page++)
                {
                    audioPages.SelectedIndex = page;
                    _capture(audioTopics[page]);
                }
            }

            settingsPages.SelectedIndex = 0;
            foreach (var language in vm.Languages)
            {
                vm.SelectedLanguage = language;
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                var help = window.GetVisualDescendants().OfType<SettingHelp>()
                    .First(button => button.Explanation == vm["TipTheme"]);
                var tip = Assert.IsType<TextBlock>(ToolTip.GetTip(help));
                Assert.Equal(vm["TipTheme"], tip.Text);
                Assert.True(help.Focusable);
                Assert.NotEqual("TipTheme", tip.Text);
            }

            window.FindControl<Button>("UserGuideButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var guide = Assert.Single(window.OwnedWindows);
            Assert.Equal(vm["UserGuide"], guide.Title);
            var topics = Assert.Single(guide.GetVisualDescendants().OfType<ComboBox>());
            string[] topicKeys = ["Location", "Today", "General", "PrayerClock", "NotificationSettings",
                "Adhkar", "TextAdhkar", "MovementBreaks"];
            Assert.Equal(topicKeys.Length, topics.ItemCount);
            for (var topic = 0; topic < topics.ItemCount; topic++)
            {
                topics.SelectedIndex = topic;
                Dispatcher.UIThread.RunJobs();
                guide.UpdateLayout();
                var overview = Assert.Single(guide.GetVisualDescendants().OfType<TextBlock>(), item => item.Name == "GuideOverview");
                Assert.Equal(vm["GuideBenefit" + topicKeys[topic]], overview.Text);
                Assert.NotEqual("GuideBenefit" + topicKeys[topic], overview.Text);
                var settings = Assert.Single(guide.GetVisualDescendants().OfType<Expander>(), item => item.Name == "GuideSettings");
                Assert.Equal(topicKeys[topic] != "Today", settings.IsVisible);
                if (settings.IsVisible)
                {
                    Assert.Equal(vm["GuideSettingsExplained"], settings.Header);
                    var definitions = Assert.IsType<StackPanel>(settings.Content);
                    Assert.True(definitions.Children.Count >= 4);
                    foreach (var setting in definitions.Children.OfType<StackPanel>())
                    {
                        var explanation = Assert.IsType<TextBlock>(setting.Children[1]).Text;
                        Assert.NotNull(explanation);
                        Assert.DoesNotMatch("^Tip[A-Za-z]+$", explanation);
                    }
                }
                if (captureDirectory is null)
                    Assert.NotNull(Assert.Single(guide.GetVisualDescendants().OfType<Image>()).Source);
            }
            guide.Close();

            void _capture(string name)
            {
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                if (captureDirectory is null)
                {
                    Assert.True(AssetLoader.Exists(new Uri($"avares://AthanTime.Net/Assets/Guide/{name}.png")));
                    return;
                }
                Directory.CreateDirectory(captureDirectory);
                using var frame = window.CaptureRenderedFrame();
                Assert.NotNull(frame);
                frame.Save(Path.Combine(captureDirectory, $"{name}.png"), PngBitmapEncoderOptions.Default);
            }
        }
        finally
        {
            foreach (var child in window.OwnedWindows.ToArray()) child.Close();
            window.Close();
        }
    });
}
