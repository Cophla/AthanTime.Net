using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia;
using Avalonia.Threading;
using Avalonia.Controls.ApplicationLifetimes;
using AthanTime.Net.Models;
using AthanTime.Net.ViewModels;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using AthanTime.Net.Services;

namespace AthanTime.Net;

/// <summary>Main desktop window with device-local placement, work-area fitting and UI-only event handlers.</summary>
public partial class MainWindow : Window
{
    private ILogger<MainWindow> _logger = NullLogger<MainWindow>.Instance;
    private bool _exitDialogOpen;
    private SupportService? _support;
    private FileLogSink? _fileLogs;
    private readonly Func<DirectoryInfo, Task<bool>>? _openLogDirectory;
    private bool _emailBusy;
    private bool _settingsTransferBusy;
    private Window? _updateNotice;
    private readonly UserProfileCleanup? _profileCleanup;
    private readonly SingleInstanceGuard? _instance;
    private bool _profileReset;
    private readonly WindowPositionService? _windowPositions;
    private WindowPosition? _normalPosition;
    private WindowPosition? _savedPosition;
    private bool _positionOpened;
    private bool _positionCapturePending;
    private readonly Size _preferredMinimumSize;
    private bool _windowFitPending;
    private bool _fittingWindow;
    private bool _interactiveMoveResize;
    private const uint _WM_ENTER_SIZE_MOVE = 0x0231;
    private const uint _WM_EXIT_SIZE_MOVE = 0x0232;

    /// <summary>Creates the parameterless instance required by the Avalonia XAML loader.</summary>
    public MainWindow()
    {
        InitializeComponent();
        Icon = App.CreateDesktopIcon();
        _preferredMinimumSize = new Size(MinWidth, MinHeight);
        PositionChanged += (_, _) => _queuePositionCapture();
        Deactivated += (_, _) => _saveWindowPosition();
        ScalingChanged += (_, _) => _queueWindowFit();
        Screens.Changed += _onScreensChanged;
        Closed += (_, _) => _updateNotice?.Close();
        if (OperatingSystem.IsWindows()) Win32Properties.AddWndProcHookCallback(this, ObserveWindowsMoveResize);
    }

    /// <summary>Creates the main window from dependencies supplied by the host.</summary>
    public MainWindow(MainViewModel viewModel, ILogger<MainWindow> logger) : this()
    {
        ViewModel = viewModel;
        _logger = logger;
        DataContext = ViewModel;
        Activated += (_, _) => ViewModel.RefreshAdhkarRecordings();
    }

    /// <summary>Creates a window with device-local position restoration and centered first-run fallback.</summary>
    public MainWindow(MainViewModel viewModel, ILogger<MainWindow> logger, WindowPositionService positions) : this(viewModel, logger)
    {
        _windowPositions = positions;
        _savedPosition = positions.Load();
        if (_savedPosition is { } saved && _visiblePosition(new PixelPoint(saved.X, saved.Y)) is { } visible)
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Position = visible;
        }
    }

    /// <summary>Creates the runtime window with device-local placement, log export and email draft services.</summary>
    public MainWindow(MainViewModel viewModel, ILogger<MainWindow> logger, SupportService support,
        FileLogSink fileLogs, WindowPositionService positions, UserProfileCleanup profileCleanup,
        SingleInstanceGuard? instance = null, Func<DirectoryInfo, Task<bool>>? openLogDirectory = null) : this(viewModel, logger, positions)
    {
        _support = support;
        _fileLogs = fileLogs;
        _openLogDirectory = openLogDirectory;
        _profileCleanup = profileCleanup;
        _instance = instance;
    }

    /// <summary>Gets the dependency-injected main view model.</summary>
    public MainViewModel ViewModel { get; private set; } = null!;

    /// <summary>Gets or sets whether the next close should terminate instead of hiding.</summary>
    public bool ForceClose { get; set; }

    /// <summary>Only hide completely when the desktop can expose a tray icon.</summary>
    public bool CanHideToTray { get; set; }

    /// <summary>Applies minimized startup unless setup requests a visible window, without changing saved preferences.</summary>
    public void PrepareStartupVisibility(bool startMinimized, bool showWindow = false)
    {
        startMinimized &= !showWindow;
        if (!startMinimized) return;
        if (CanHideToTray && ViewModel.CloseToTray)
        {
            WindowState = WindowState.Minimized;
            Opened += _hideAfterStartup;
            return;
        }

        // X11/XWayland can ignore iconify before the window is shown. Keep its taskbar entry.
        ShowActivated = false;
        Opened += _minimizeAfterStartup;
    }

    private void _minimizeAfterStartup(object? sender, EventArgs args)
    {
        Opened -= _minimizeAfterStartup;
        WindowState = WindowState.Minimized;
        ShowActivated = true;
    }

    private void _hideAfterStartup(object? sender, EventArgs args)
    {
        // Opened also fires after a tray Show; consume startup hiding before the first Hide.
        Opened -= _hideAfterStartup;
        Hide();
    }

    /// <summary>Shows, restores and activates the existing window for tray or repeat-launch requests.</summary>
    public void ShowFromTray()
    {
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        _fitWindowOnScreen();
        _queueWindowFit();
        Activate();
    }

    /// <inheritdoc />
    protected override void OnOpened(EventArgs args)
    {
        _positionOpened = true;
        // The base updates native frame size before fitting; Opened may also apply one-time startup hiding.
        base.OnOpened(args);
        _fitWindowOnScreen();
        _queueWindowFit();
        _captureNormalPosition();
    }

    /// <inheritdoc />
    public override void Hide()
    {
        _saveWindowPosition();
        _interactiveMoveResize = false;
        base.Hide();
    }

    /// <inheritdoc />
    protected override void OnClosed(EventArgs args)
    {
        _saveWindowPosition();
        _positionOpened = false;
        _interactiveMoveResize = false;
        Screens.Changed -= _onScreensChanged;
        if (OperatingSystem.IsWindows()) Win32Properties.RemoveWndProcHookCallback(this, ObserveWindowsMoveResize);
        base.OnClosed(args);
    }

    private IntPtr ObserveWindowsMoveResize(IntPtr window, uint message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        // Observe only: Windows must retain its native title-bar/resize loop and DPI handling.
        if (message == _WM_ENTER_SIZE_MOVE) _interactiveMoveResize = true;
        else if (message == _WM_EXIT_SIZE_MOVE)
        {
            _interactiveMoveResize = false;
            _queueWindowFit();
        }
        return IntPtr.Zero;
    }

    private void _onScreensChanged(object? sender, EventArgs args)
    {
        _queueWindowFit();
    }

    /// <inheritdoc />
    protected override void OnResized(WindowResizedEventArgs args)
    {
        base.OnResized(args);
        _queueWindowFit();
    }

    /// <inheritdoc />
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == WindowStateProperty) _queueWindowFit();
    }

    private void _queueWindowFit()
    {
        if (!_positionOpened || !IsVisible || _windowFitPending) return;
        _windowFitPending = true;
        // DPI, state and native resize callbacks can describe intermediate geometry. Fit after they settle.
        Dispatcher.UIThread.Post(() =>
        {
            _windowFitPending = false;
            _fitWindowOnScreen();
            _captureNormalPosition();
        }, DispatcherPriority.Background);
    }

    private void _fitWindowOnScreen()
    {
        if (!_positionOpened || !IsVisible || _fittingWindow || _interactiveMoveResize || WindowState != WindowState.Normal) return;
        var client = ClientSize;
        var border = FrameSize is { Width: > 0, Height: > 0 } frame
            ? new Size(Math.Max(0, frame.Width - client.Width), Math.Max(0, frame.Height - client.Height))
            : new Size();
        var requested = Position;
        var frameSize = FrameSize ?? new Size(Width, Height);
        var bounds = new PixelRect(Position, PixelSize.FromSize(frameSize, DesktopScaling));
        var intersectsDisplay = Screens.All.Any(screen => screen.Bounds.Intersects(bounds));
        // The hosting monitor tracks the native window's DPI; its top-left corner can be on another monitor.
        var targetScreen = intersectsDisplay ? Screens.ScreenFromWindow(this) ?? Screens.Primary : Screens.Primary;
        if (!intersectsDisplay && _normalPosition is { } normal)
        {
            requested = new PixelPoint(normal.X, normal.Y);
            targetScreen = Screens.ScreenFromPoint(requested) ?? Screens.Primary;
        }
        if (targetScreen is null) return;
        var fit = WindowPositionService.Fit(requested, new Size(Width, Height), _preferredMinimumSize, border,
            DesktopScaling, [targetScreen.WorkingArea]);
        if (fit is not { } placement) return;
        _fittingWindow = true;
        try
        {
            if (Width != placement.ClientSize.Width || Height != placement.ClientSize.Height || Position != placement.Position)
                _logger.LogDebug("Adjusted main window to fit the work area at desktop scale {Scale}", DesktopScaling);
            // On unusually small work areas only, lower the minimum; restore it when more space is available.
            MinWidth = placement.MinimumSize.Width;
            MinHeight = placement.MinimumSize.Height;
            if (Width != placement.ClientSize.Width) Width = placement.ClientSize.Width;
            if (Height != placement.ClientSize.Height) Height = placement.ClientSize.Height;
            if (Position != placement.Position) Position = placement.Position;
        }
        finally { _fittingWindow = false; }
    }

    private PixelPoint? _visiblePosition(PixelPoint requested)
    {
        var frame = FrameSize is { Width: > 0, Height: > 0 } size ? size : new Size(Width, Height);
        return WindowPositionService.Constrain(requested, PixelSize.FromSize(frame, DesktopScaling),
            Screens.All.OrderByDescending(screen => screen.IsPrimary).Select(screen => screen.WorkingArea).ToArray());
    }

    private void _queuePositionCapture()
    {
        if (_positionCapturePending) return;
        _positionCapturePending = true;
        // Native move/state events can arrive together. Capture after a maximize/minimize transition settles.
        Dispatcher.UIThread.Post(() =>
        {
            _positionCapturePending = false;
            if (!_positionOpened || !IsVisible) return;
            _captureNormalPosition();
        }, DispatcherPriority.Background);
    }

    private void _captureNormalPosition()
    {
        // Ignore startup layout and native minimized/maximized coordinates, including Windows' hidden sentinel.
        if (_windowPositions is null || !_positionOpened || !IsVisible || _interactiveMoveResize || WindowState != WindowState.Normal
            || !Screens.All.Any(screen => screen.WorkingArea.Contains(Position))) return;
        _normalPosition = new WindowPosition(Position.X, Position.Y);
    }

    private void _saveWindowPosition()
    {
        if (_profileReset) return;
        _captureNormalPosition();
        if (_normalPosition is { } normal && normal != _savedPosition && _windowPositions!.Save(normal))
            _savedPosition = normal;
    }

    private async void OnExit(object? sender, RoutedEventArgs args) => await RequestExitAsync();

    private async void OnResetProfile(object? sender, RoutedEventArgs args)
    {
        if (_settingsTransferBusy || _exitDialogOpen || _emailBusy || _profileCleanup is null) return;
        _settingsTransferBusy = true;
        try
        {
            if (!await _confirmSettingsActionAsync("ResetProfile", "ResetProfileConfirm", "ResetProfile")) return;
            if (!_tryResetProfile())
            {
                await _showInformationAsync(ViewModel["ResetProfile"], ViewModel["ResetProfileFailed"]);
                return;
            }

            _profileReset = true;
            ForceClose = true;
            if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop) desktop.Shutdown();
            else Close();
        }
        finally { _settingsTransferBusy = false; }
    }

    private bool _tryResetProfile()
    {
        var restoreLogging = false;
        try
        {
            // Debug runs may coexist with Release. Refuse reset while Release owns the profile.
            using var lease = _instance is { HoldsLease: false } ? SingleInstanceGuard.TryAcquire() : null;
            if (_instance is { HoldsLease: false } && lease is null) return false;
            restoreLogging = _fileLogs?.Enabled == true;
            _fileLogs?.Dispose();
            if (_profileCleanup!.Remove() == UserProfileCleanupResult.Success) return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            _logger.LogWarning("Could not reset the current profile ({ErrorType})", exception.GetType().Name);
        }
        if (restoreLogging)
        {
            try { _fileLogs!.SetEnabled(true); }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            { _logger.LogWarning("Could not reopen the log after a reset failure ({ErrorType})", exception.GetType().Name); }
        }
        return false;
    }

    /// <summary>Asks before an explicit exit; a normal close-to-tray action does not exit.</summary>
    public async Task RequestExitAsync()
    {
        if (_exitDialogOpen) return;
        _exitDialogOpen = true;
        try
        {
            if (!IsVisible) Show();
            Activate();
            var message = new TextBlock { Text = ViewModel["ExitConfirmMessage"], TextWrapping = TextWrapping.Wrap };
            var confirm = new Button { Content = ViewModel.TrayExitLabel, MinWidth = 110 };
            var cancel = new Button { Content = ViewModel["Cancel"], MinWidth = 110 };
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12,
                HorizontalAlignment = HorizontalAlignment.Right };
            buttons.Children.Add(cancel);
            buttons.Children.Add(confirm);
            var content = new StackPanel { Spacing = 22 };
            content.Children.Add(message);
            content.Children.Add(buttons);
            var dialog = new AppDialogWindow(ViewModel, content)
            {
                Title = ViewModel["ExitConfirmTitle"], Width = 440, Height = 280, MinWidth = 360,
                CanResize = false,
            };
            cancel.Click += (_, _) => dialog.Close(false);
            confirm.Click += (_, _) => dialog.Close(true);
            if (!await dialog.ShowDialog<bool>(this)) return;
        }
        finally { _exitDialogOpen = false; }
        ForceClose = true;
        _logger.LogInformation("Exit confirmed by user");
        if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop) desktop.Shutdown();
        else Close();
    }

    private void OnAddLocation(object? sender, RoutedEventArgs args) => ViewModel.AddManualLocation();
    private void OnApplySummerTime(object? sender, RoutedEventArgs args) => ViewModel.ApplySummerTimeChanges();
    private void OnCancelSummerTime(object? sender, RoutedEventArgs args) => ViewModel.CancelSummerTimeChanges();
    private void OnRestoreAutomaticSummerTime(object? sender, RoutedEventArgs args) => ViewModel.RestoreAutomaticSummerTime();
    private void OnRemoveLocation(object? sender, RoutedEventArgs args) => ViewModel.RemoveSavedLocation();
    private async void OnRemoveAdhkar(object? sender, RoutedEventArgs args)
    {
        if (!ViewModel.CanRemoveAdhkarFile || ViewModel.SelectedAdhkarFile is not { } path) return;
        if (!await _confirmSettingsActionAsync("Remove", "DeleteAdhkarAudioConfirm", "Remove", BundledAudio.GetFileName(path))) return;
        if (!ViewModel.RemoveAdhkarFile(path))
            await _showInformationAsync(ViewModel["Remove"], ViewModel["DeleteAdhkarAudioError"]);
    }
    private void OnMoveAdhkarUp(object? sender, RoutedEventArgs args) => ViewModel.MoveAdhkarUp();
    private void OnManagePersonalizedAdhkar(object? sender, RoutedEventArgs args)
    {
        ViewModel.SelectedAdhkarCategory = ViewModel.AdhkarCategories.Single(option => option.Value == AdhkarCategory.Personalized);
        _focusAndReveal(AdhkarCategorySelector);
    }

    private void OnAddAdhkarText(object? sender, RoutedEventArgs args) => ViewModel.AddAdhkarText();
    private void OnUpdateAdhkarText(object? sender, RoutedEventArgs args) => ViewModel.UpdateAdhkarText();
    private void OnConfirmLocation(object? sender, RoutedEventArgs args) => ViewModel.ConfirmLocation();
    private void OnRemoveAdhkarText(object? sender, RoutedEventArgs args) => ViewModel.RemoveAdhkarText();
    private async void OnStopAudio(object? sender, RoutedEventArgs args) => await ViewModel.StopAudioAsync();
    private async void OnTestPrayerReminder(object? sender, RoutedEventArgs args) => await ViewModel.TestPrayerReminderAsync();
    private async void OnTestAdhkarAudio(object? sender, RoutedEventArgs args) => await ViewModel.TestAdhkarAudioAsync();
    private void OnTestTextAdhkar(object? sender, RoutedEventArgs args) => ViewModel.TestTextAdhkar();
    private void OnAddMovementPractice(object? sender, RoutedEventArgs args) => ViewModel.AddMovementPractice();
    private void OnUpdateMovementPractice(object? sender, RoutedEventArgs args) => ViewModel.UpdateMovementPractice();
    private void OnRemoveMovementPractice(object? sender, RoutedEventArgs args) => ViewModel.RemoveMovementPractice();
    private void OnTestMovementBreak(object? sender, RoutedEventArgs args) => ViewModel.TestMovementBreak();
    private void OnReloadMovementBreaks(object? sender, RoutedEventArgs args) => ViewModel.ReloadMovementBreaks();
    private async void OnPlayBundledAthan(object? sender, RoutedEventArgs args) =>
        await ViewModel.PreviewAudioAsync("bundled:adhan");
    private async void OnPreviewAdhkar(object? sender, RoutedEventArgs args) => await ViewModel.PreviewAdhkarAudioAsync();
    private async void OnPreviewPrayerAudio(object? sender, RoutedEventArgs args)
    {
        if (sender is Button { DataContext: PrayerNotificationRow row })
            await ViewModel.PreviewAudioAsync(string.IsNullOrWhiteSpace(row.AudioPath) ? "bundled:adhan" : row.AudioPath);
    }
    private void OnClearPrayerAudio(object? sender, RoutedEventArgs args)
    {
        if (sender is Button { DataContext: PrayerNotificationRow row }) { row.AudioPath = ""; row.AudioEnabled = true; }
    }
    private async void OnChoosePrayerAudio(object? sender, RoutedEventArgs args)
    {
        if (sender is not Button { DataContext: PrayerNotificationRow row }) return;
        var paths = await _pickAudioAsync(false);
        if (paths.Count > 0) ViewModel.SetPrayerAudio(row, paths[0]);
    }
    private async void OnAddAdhkarFiles(object? sender, RoutedEventArgs args) => ViewModel.AddAdhkarFiles(await _pickAudioAsync(true));

    private async void OnOpenAdhkarFolder(object? sender, RoutedEventArgs args)
    {
        ViewModel.RefreshAdhkarRecordings();
        try
        {
            if (ViewModel.OpenAdhkarFolder() is { } folder && await Launcher.LaunchDirectoryInfoAsync(folder)) return;
            _logger.LogWarning("The file manager did not accept the Adhkar folder request");
        }
        catch (Exception exception)
        {
            _logger.LogWarning("Could not open the Adhkar folder ({ErrorType})", exception.GetType().Name);
        }
        await _showInformationAsync(ViewModel["OpenAdhkarFolder"], ViewModel["AdhkarFolderError"]);
    }

    private async Task<IReadOnlyList<string>> _pickAudioAsync(bool multiple)
    {
        try
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = ViewModel["AudioPicker"], AllowMultiple = multiple,
                FileTypeFilter = [new FilePickerFileType("Ogg Vorbis") { Patterns = ["*.ogg", "*.OGG"],
                    MimeTypes = ["audio/ogg", "application/ogg"], AppleUniformTypeIdentifiers = ["org.xiph.ogg-audio"] }]
            });
            var paths = files.Select(file => file.TryGetLocalPath()).OfType<string>().ToArray();
            foreach (var file in files) file.Dispose();
            return paths;
        }
        catch (Exception exception)
        {
            _logger.LogError("The native audio picker failed ({ErrorType})", exception.GetType().Name);
            await _showInformationAsync(ViewModel["Audio"], ViewModel["AudioFileError"]);
            return [];
        }
    }

    /// <summary>Uses the clicked city as the active location or as the custom draft's time zone.</summary>
    private void OnLocationClicked(object? sender, RoutedEventArgs eventArgs)
    {
        if (sender is not Button { DataContext: LocationResult result }) return;
        if (ViewModel.IsPickingManualTimeZone)
        {
            ViewModel.PickManualTimeZone(result);
            _focusAndReveal(PickTimeZoneByCityButton);
        }
        else ViewModel.SelectLocation(result);
    }

    private void OnPickTimeZoneByCity(object? sender, RoutedEventArgs args)
    {
        ViewModel.BeginPickingManualTimeZone();
        _focusAndReveal(LocationSearchInput);
    }

    private void OnCancelPickTimeZone(object? sender, RoutedEventArgs args)
    {
        ViewModel.CancelPickingManualTimeZone();
        _focusAndReveal(PickTimeZoneByCityButton);
    }

    private void OnManualLocationCollapsing(object? sender, RoutedEventArgs args)
    {
        if (ReferenceEquals(args.Source, sender)) ViewModel.CancelPickingManualTimeZone();
    }

    private void OnUseComputerTimeZone(object? sender, RoutedEventArgs args) => ViewModel.UseComputerTimeZone();

    private static void _focusAndReveal(Control control)
    {
        control.Focus();
        control.BringIntoView();
    }

    /// <summary>Moves the displayed schedule to the previous day.</summary>
    private void OnPreviousDay(object? sender, RoutedEventArgs eventArgs) => ViewModel.PreviousDay();

    /// <summary>Moves the displayed schedule to the next day.</summary>
    private void OnNextDay(object? sender, RoutedEventArgs eventArgs) => ViewModel.NextDay();

    /// <summary>Returns the displayed schedule to the location's current day.</summary>
    private void OnToday(object? sender, RoutedEventArgs eventArgs) => ViewModel.Today();

    /// <summary>Pauses or resumes all automatic reminders from the settings panel.</summary>
    private void OnToggleNotificationsPause(object? sender, RoutedEventArgs eventArgs) => ViewModel.ToggleNotificationsPause();

    /// <summary>Opens the localized offline guide.</summary>
    private async void OnHelp(object? sender, RoutedEventArgs eventArgs) =>
        await new UserGuideWindow(ViewModel).ShowDialog(this);

    /// <summary>Shows application and version information.</summary>
    private async void OnAbout(object? sender, RoutedEventArgs eventArgs) =>
        await new AboutWindow(ViewModel, _openProjectPageAsync).ShowDialog(this);

    private async void OnSuggestion(object? sender, RoutedEventArgs args) => await _openEmailAsync(SupportMessage.Suggestion);
    private async void OnOpenProjectPage(object? sender, RoutedEventArgs args) => await _openProjectPageAsync(App.ProjectUrl);
    private async void OnOpenReleasesPage(object? sender, RoutedEventArgs args) => await _openProjectPageAsync(App.ReleasesUrl);

    private async void OnCheckForUpdates(object? sender, RoutedEventArgs args) => await ViewModel.CheckForUpdatesAsync();

    private async void OnViewUpdate(object? sender, RoutedEventArgs args)
    {
        if (ViewModel.AvailableUpdateUrl is { } url) await _openProjectPageAsync(url);
    }

    internal void ShowUpdateNotice(PublishedUpdate release)
    {
        _updateNotice?.Close();
        var notice = new ReleaseNoticeWindow(ViewModel, release, _openProjectPageAsync);
        _updateNotice = notice;
        notice.Closed += (_, _) => _updateNotice = null;
        notice.Show();
    }

    private async Task _openProjectPageAsync(string url)
    {
        try
        {
            if (!await Launcher.LaunchUriAsync(new Uri(url))) throw new InvalidOperationException("No browser accepted the project link.");
        }
        catch (Exception exception)
        {
            _logger.LogWarning("Could not open a project link ({ErrorType})", exception.GetType().Name);
            await _showInformationAsync(ViewModel["ProjectPage"], ViewModel["BrowserOpenError"] + "\n\n" + url);
        }
    }

    private async void OnComplaint(object? sender, RoutedEventArgs args) => await _openEmailAsync(SupportMessage.Complaint);

    private string SelectedBackupScope =>
        (this.FindControl<ComboBox>("SettingsBackupScope")?.SelectedItem as ComboBoxItem)?.Tag as string ?? "All";

    private async void OnExportSettings(object? sender, RoutedEventArgs args)
    {
        var section = SelectedBackupScope;
        if (_settingsTransferBusy) return;
        _settingsTransferBusy = true;
        try
        {
            using var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = ViewModel["ExportSettings"], SuggestedFileName = $"AthanTime-settings-{section}.json", DefaultExtension = "json",
                FileTypeChoices = [new FilePickerFileType("JSON") { Patterns = ["*.json"] }], ShowOverwritePrompt = true
            });
            if (file is null) return;
            var path = file.TryGetLocalPath() ?? throw new IOException("A local settings file is required.");
            var exported = section == "MovementBreaks" ? ViewModel.ExportMovementBreaks(path)
                : ViewModel.ExportSettingsBackup(section, path);
            await _showInformationAsync(ViewModel["ExportSettings"], ViewModel[exported ? "SettingsExported" : "SettingsExportFailed"]);
        }
        catch (Exception exception)
        {
            _logger.LogError("Settings export picker failed ({ErrorType})", exception.GetType().Name);
            await _showInformationAsync(ViewModel["ExportSettings"], ViewModel["SettingsExportFailed"]);
        }
        finally { _settingsTransferBusy = false; }
    }

    private async void OnImportSettings(object? sender, RoutedEventArgs args)
    {
        var section = SelectedBackupScope;
        if (_settingsTransferBusy) return;
        _settingsTransferBusy = true;
        try
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = ViewModel["ImportSettings"], AllowMultiple = false,
                FileTypeFilter = [new FilePickerFileType("JSON") { Patterns = ["*.json", "*.JSON"] }]
            });
            if (files.Count == 0) return;
            string? path;
            try { path = files[0].TryGetLocalPath(); }
            finally { foreach (var file in files) file.Dispose(); }
            if (path is null) throw new IOException("A local settings file is required.");
            if (section == "MovementBreaks")
            {
                var movement = ViewModel.ReadMovementBreaksImport(path);
                if (movement is null)
                    await _showInformationAsync(ViewModel["ImportSettings"], ViewModel["SettingsImportFailed"]);
                else if (await _confirmSettingsActionAsync("MovementBreaks", "MovementImportConfirm"))
                {
                    var restored = ViewModel.ApplyImportedMovementBreaks(movement);
                    await _showInformationAsync(ViewModel["ImportSettings"], ViewModel[restored ? "MovementImported" : "SettingsSaveFailed"]);
                }
                return;
            }
            var imported = ViewModel.ReadSettingsBackup(section, path);
            if (imported is null)
            {
                await _showInformationAsync(ViewModel["ImportSettings"], ViewModel["SettingsImportFailed"]);
                return;
            }
            var title = imported.Section switch { "All" => "SettingsAllBackup", "PrayerReminders" => "Notifications", _ => imported.Section };
            if (!await _confirmSettingsActionAsync(title, imported.Section == "All" ? "SettingsImportConfirm" : "SettingsSectionImportConfirm")) return;
            var applied = ViewModel.ApplySettingsBackup(imported);
            await _showInformationAsync(ViewModel["ImportSettings"], applied ? ViewModel.SettingsStatus : ViewModel["SettingsSaveFailed"]);
        }
        catch (Exception exception)
        {
            _logger.LogError("Settings import failed ({ErrorType})", exception.GetType().Name);
            await _showInformationAsync(ViewModel["ImportSettings"], ViewModel["SettingsImportFailed"]);
        }
        finally { _settingsTransferBusy = false; }
    }

    private Task<bool> _confirmSettingsActionAsync(string titleKey, string messageKey, string confirmKey = "ImportSettings",
        string? detail = null)
    {
        var cancel = new Button { Content = ViewModel["Cancel"], MinWidth = 110 };
        var apply = new Button { Content = ViewModel[confirmKey], MinWidth = 110 };
        var buttons = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
        cancel.Margin = new Thickness(6); apply.Margin = new Thickness(6);
        buttons.Children.Add(cancel); buttons.Children.Add(apply);
        var panel = new StackPanel { Spacing = 22 };
        panel.Children.Add(new TextBlock { Text = ViewModel[messageKey], TextWrapping = TextWrapping.Wrap });
        if (detail is not null)
            panel.Children.Add(new TextBlock { Text = detail, TextWrapping = TextWrapping.Wrap, FlowDirection = FlowDirection.LeftToRight });
        panel.Children.Add(buttons);
        var dialog = new AppDialogWindow(ViewModel, panel)
        {
            Title = ViewModel[titleKey], Width = 520, Height = 400,
        };
        cancel.Click += (_, _) => dialog.Close(false);
        apply.Click += (_, _) => dialog.Close(true);
        return dialog.ShowDialog<bool>(this);
    }

    private async void OnOpenLogsFolder(object? sender, RoutedEventArgs args)
    {
        var title = ViewModel["OpenLogsFolder"];
        try
        {
            if (_fileLogs?.GetLogDirectory() is not { } folder)
            {
                await _showInformationAsync(title, ViewModel["NoLogs"]);
                return;
            }
            var opened = await (_openLogDirectory?.Invoke(folder) ?? Launcher.LaunchDirectoryInfoAsync(folder));
            if (opened) return;
            _logger.LogWarning("The file manager did not accept the log folder request");
        }
        catch (Exception exception)
        {
            _logger.LogWarning("Could not open the log folder ({ErrorType})", exception.GetType().Name);
        }
        await _showInformationAsync(title, ViewModel["OpenLogsFolderError"]);
    }

    // mailto has no standard attachment field: export locally, then let the user review and attach the ZIP.
    private async void OnEmailLogs(object? sender, RoutedEventArgs args)
    {
        if (_emailBusy || _fileLogs is null) return;
        if (!_fileLogs.Enabled)
        {
            await _showInformationAsync(ViewModel["EmailLogs"], ViewModel["NoLogs"]);
            return;
        }
        _emailBusy = true;
        try
        {
            using var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = ViewModel["ExportLogs"], SuggestedFileName = "AthanTime-logs.zip", DefaultExtension = "zip",
                FileTypeChoices = [new FilePickerFileType("ZIP") { Patterns = ["*.zip"] }], ShowOverwritePrompt = true
            });
            if (file is null) return;
            bool exported;
            await using (var stream = await file.OpenWriteAsync())
            {
                stream.SetLength(0);
                exported = await Task.Run(() => _fileLogs.Export(stream));
            }
            if (!exported)
            {
                await _showInformationAsync(ViewModel["EmailLogs"], ViewModel["NoLogs"]);
                return;
            }
            _logger.LogInformation("User exported diagnostic logs");
            await _showInformationAsync(ViewModel["EmailLogs"], string.Format(
                System.Globalization.CultureInfo.CurrentCulture, ViewModel["AttachLogs"], file.Name));
            await _openEmailAsync(SupportMessage.DebugLogs, file.Name);
        }
        catch (Exception exception)
        {
            _logger.LogError("Diagnostic log export failed ({ErrorType})", exception.GetType().Name);
            await _showInformationAsync(ViewModel["EmailLogs"], ViewModel["ExportLogsError"]);
        }
        finally { _emailBusy = false; }
    }

    private async Task _openEmailAsync(SupportMessage message, string? attachmentName = null)
    {
        if (_support is null) return;
        try
        {
            var draft = _support.CreateDraft(message, ViewModel.SelectedLanguage.Code, attachmentName);
            if (!await Launcher.LaunchUriAsync(draft)) throw new InvalidOperationException("No mailto handler accepted the draft.");
            _logger.LogInformation("Opened user email draft for {MessageKind}", message);
        }
        catch (Exception exception)
        {
            _logger.LogWarning("Could not open the user's email application ({ErrorType})", exception.GetType().Name);
            await _showInformationAsync(ViewModel["Feedback"], ViewModel["EmailError"]);
        }
    }

    private async Task _showInformationAsync(string title, string message)
    {
        var close = new Button
        {
            Content = ViewModel.OkLabel,
            HorizontalAlignment = HorizontalAlignment.Right
        };
        var panel = new StackPanel { Spacing = 16 };
        panel.Children.Add(new TextBlock { Text = title, FontSize = 22, FontWeight = FontWeight.Bold });
        panel.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(close);
        var dialog = new AppDialogWindow(ViewModel, panel)
        {
            Title = title,
            Icon = Icon,
            Width = 520,
            Height = 500,
            MinWidth = 360,
            MinHeight = 250,
        };
        close.Click += (_, _) => dialog.Close();
        _logger.LogDebug("Showing {DialogTitle} dialog", title);
        await dialog.ShowDialog(this);
    }

    /// <summary>Preserves close-to-tray while allowing native Windows update/session shutdown.</summary>
    private void OnClosing(object? sender, WindowClosingEventArgs eventArgs)
    {
        _saveWindowPosition();
        // Restart Manager must finish the desktop lifetime, including tray-only operation.
        if (OperatingSystem.IsWindows() && !eventArgs.IsProgrammatic &&
            eventArgs.CloseReason is WindowCloseReason.ApplicationShutdown or WindowCloseReason.OSShutdown)
        {
            _logger.LogInformation("Accepting native Windows shutdown: {Reason}", eventArgs.CloseReason);
            return;
        }
        if (ViewModel is null) return;
        if (!ForceClose && ViewModel.CloseToTray)
        {
            eventArgs.Cancel = true;
            if (CanHideToTray) Hide();
            else WindowState = WindowState.Minimized;
            _logger.LogDebug("Main window hidden or minimized; tray available: {TrayAvailable}", CanHideToTray);
        }
        else if (!ForceClose && Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime)
        {
            eventArgs.Cancel = true;
            _ = RequestExitAsync();
        }
    }
}
