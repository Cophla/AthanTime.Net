using AthanTime.Net.Services;
using Microsoft.Extensions.Logging;
using System.Text.Json;

namespace AthanTime.Net.ViewModels;

public sealed partial class MainViewModel
{
    private readonly ReleaseChecker? _releaseChecker;
    private DateTimeOffset? _backgroundUpdateStartUtc;
    private CancellationTokenSource? _updateRequest;
    private bool _automaticUpdateRequest;
    private string _updateStatusKey = "";
    private PublishedUpdate? _availableUpdate;

    /// <summary>Raised once when a background check discovers a new version.</summary>
    public event EventHandler<PublishedUpdate>? NewReleaseAvailable;

    /// <summary>Controls automatic GitHub checks on this device until the next app upgrade.</summary>
    public bool NotifyAboutUpdates
    {
        get => _settings.NotifyAboutUpdates;
        set
        {
            if (_settings.NotifyAboutUpdates == value) return;
            _settings.NotifyAboutUpdates = value;
            if (!value && _automaticUpdateRequest) _updateRequest?.Cancel();
            _settingsService.Save(_settings);
            if (_settingsService.StatusKey != "SettingsSaveFailed")
                _logger.LogInformation("Automatic update checks {State}", value ? "enabled" : "disabled");
            _onPropertyChanged();
        }
    }

    /// <summary>Whether an update check is in progress.</summary>
    public bool IsCheckingForUpdates => _updateRequest is not null;

    /// <summary>Shows the latest check result and refreshes when the app language changes.</summary>
    public string UpdateStatus => _availableUpdate is { } release
        ? string.Format(_t("NewVersionAvailable"), release.Version) : _t(_updateStatusKey);

    /// <summary>Shows the release link only when a newer compatible release is available.</summary>
    public bool HasAvailableUpdate => _availableUpdate is not null;

    /// <summary>The validated GitHub release page for the last update result.</summary>
    public string? AvailableUpdateUrl => _availableUpdate?.Url;

    /// <summary>Checks GitHub now on explicit user request.</summary>
    public Task CheckForUpdatesAsync() => _checkForUpdatesAsync(automatic: false);

    private async Task _checkForUpdatesAsync(bool automatic)
    {
        if (_disposed || _releaseChecker is null || IsCheckingForUpdates) return;
        using var request = new CancellationTokenSource();
        _automaticUpdateRequest = automatic;
        _updateRequest = request;
        _onPropertyChanged(nameof(IsCheckingForUpdates));
        _setUpdateStatus("CheckingForUpdates");
        try
        {
            // Save the attempt before sending it so restarting the app cannot bypass the daily limit.
            _settings.LastUpdateCheckUtc = _timeProvider.GetUtcNow();
            _settingsService.Save(_settings);
            var release = await _releaseChecker.FindNewerAsync(App.ReleaseVersion, request.Token);
            if (_disposed || request.IsCancellationRequested) return;
            _logger.LogDebug("Completed {Mode} update check; update available: {UpdateAvailable}",
                automatic ? "automatic" : "manual", release is not null);
            _setUpdateStatus(release is null ? "NoUpdateAvailable" : "", release);
            if (release is null || !ReleaseChecker.IsNewerThan(release.Version, _settings.LastNotifiedUpdateVersion)) return;
            _settings.LastNotifiedUpdateVersion = release.Version;
            _settingsService.Save(_settings);
            if (automatic) NewReleaseAvailable?.Invoke(this, release);
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception exception) when (exception is HttpRequestException or IOException or JsonException
            or InvalidOperationException or OperationCanceledException)
        {
            _logger.LogDebug("{Mode} update check could not complete: {ErrorType}",
                automatic ? "Automatic" : "Manual", exception.GetType().Name);
            if (!_disposed) _setUpdateStatus("UpdateCheckUnavailable");
        }
        finally
        {
            _updateRequest = null;
            _automaticUpdateRequest = false;
            if (!_disposed)
            {
                if (request.IsCancellationRequested) _setUpdateStatus("");
                _onPropertyChanged(nameof(IsCheckingForUpdates));
            }
        }
    }

    private void _setUpdateStatus(string key, PublishedUpdate? release = null)
    {
        _updateStatusKey = key;
        _availableUpdate = release;
        _onPropertyChanged(nameof(UpdateStatus));
        _onPropertyChanged(nameof(HasAvailableUpdate));
    }
}
