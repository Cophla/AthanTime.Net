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

    /// <summary>Raised once when an opted-in background check discovers a new version.</summary>
    public event EventHandler<PublishedUpdate>? NewReleaseAvailable;

    /// <summary>Controls whether the app checks GitHub in the background on this device.</summary>
    public bool NotifyAboutUpdates
    {
        get => _settings.NotifyAboutUpdates;
        set
        {
            if (_settings.NotifyAboutUpdates == value) return;
            _settings.NotifyAboutUpdates = value;
            if (!value && _automaticUpdateRequest) _updateRequest?.Cancel();
            _settingsService.Save(_settings);
            OnPropertyChanged();
        }
    }

    /// <summary>Whether an update check is in progress.</summary>
    public bool IsCheckingForUpdates => _updateRequest is not null;

    /// <summary>Shows the latest check result and refreshes when the app language changes.</summary>
    public string UpdateStatus => _availableUpdate is { } release
        ? string.Format(T("NewVersionAvailable"), release.Version) : T(_updateStatusKey);

    /// <summary>Shows the release link only when a newer compatible release is available.</summary>
    public bool HasAvailableUpdate => _availableUpdate is not null;

    /// <summary>The validated GitHub release page for the last update result.</summary>
    public string? AvailableUpdateUrl => _availableUpdate?.Url;

    /// <summary>Checks GitHub now on explicit user request.</summary>
    public Task CheckForUpdatesAsync() => CheckForUpdatesAsync(automatic: false);

    private async Task CheckForUpdatesAsync(bool automatic)
    {
        if (_disposed || _releaseChecker is null || IsCheckingForUpdates) return;
        using var request = new CancellationTokenSource();
        _automaticUpdateRequest = automatic;
        _updateRequest = request;
        OnPropertyChanged(nameof(IsCheckingForUpdates));
        SetUpdateStatus("CheckingForUpdates");
        try
        {
            // Save the attempt before sending it so restarting the app cannot bypass the daily limit.
            _settings.LastUpdateCheckUtc = _timeProvider.GetUtcNow();
            _settingsService.Save(_settings);
            var release = await _releaseChecker.FindNewerAsync(App.ReleaseVersion, request.Token);
            if (_disposed || request.IsCancellationRequested) return;
            SetUpdateStatus(release is null ? "NoUpdateAvailable" : "", release);
            if (release is null || !ReleaseChecker.IsNewerThan(release.Version, _settings.LastNotifiedUpdateVersion)) return;
            _settings.LastNotifiedUpdateVersion = release.Version;
            _settingsService.Save(_settings);
            if (automatic) NewReleaseAvailable?.Invoke(this, release);
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception exception) when (exception is HttpRequestException or IOException or JsonException
            or InvalidOperationException or OperationCanceledException)
        {
            _logger.LogDebug("GitHub release check could not complete: {ErrorType}", exception.GetType().Name);
            if (!_disposed) SetUpdateStatus("UpdateCheckUnavailable");
        }
        finally
        {
            _updateRequest = null;
            _automaticUpdateRequest = false;
            if (!_disposed)
            {
                if (request.IsCancellationRequested) SetUpdateStatus("");
                OnPropertyChanged(nameof(IsCheckingForUpdates));
            }
        }
    }

    private void SetUpdateStatus(string key, PublishedUpdate? release = null)
    {
        _updateStatusKey = key;
        _availableUpdate = release;
        OnPropertyChanged(nameof(UpdateStatus));
        OnPropertyChanged(nameof(HasAvailableUpdate));
    }
}
