using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Reflection;
using AthanTime.Net.Models;
using Microsoft.Extensions.Logging;

namespace AthanTime.Net.Services;

/// <summary>A validated settings backup awaiting user confirmation.</summary>
public sealed record SettingsBackup(AppSettings Settings, MovementBreakPreferences? Movement, string Section);

/// <summary>Loads and saves user settings as JSON in the platform application-data folder.</summary>
public interface ISettingsService
{
    /// <summary>Culture-neutral key for an unresolved profile warning, otherwise the latest transfer result.</summary>
    string StatusKey { get; }

    /// <summary>Notifies the UI when the storage status changes.</summary>
    event EventHandler? StatusChanged;

    /// <summary>Loads settings or returns safe defaults when the file is unavailable.</summary>
    AppSettings Load();

    /// <summary>Persists settings as formatted JSON.</summary>
    void Save(AppSettings settings);

    /// <summary>Exports a named settings section or the full portable backup.</summary>
    bool ExportBackup(AppSettings settings, MovementBreakPreferences? movement, string section, string path);

    /// <summary>Validates a backup and stages it against the current preferences.</summary>
    SettingsBackup? ReadBackup(AppSettings current, string section, string path);
}

/// <inheritdoc />
public sealed class SettingsService(ILogger<SettingsService> logger, ManualLocationService manualLocations,
    string settingsPath, Action<AppSettings>? initializeFirstRun = null, string? installedVersion = null) : ISettingsService
{
    private const string _DEFAULT_RESOURCE_NAME = "AthanTime.Net.Data.default-settings.json";
    private const int _CURRENT_SCHEMA_VERSION = 6;
    private union ProfileReadResult(AppSettings, ProfileReadFailure);
    private enum ProfileReadFailure { Missing, Unreadable, NewerVersion }
    private static readonly JsonSerializerOptions _jsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };
    private const string _BACKUP_FORMAT = "AthanTime.SettingsBackup";
    private const int _BACKUP_SIZE_LIMIT = 16 * 1024 * 1024;
    private static readonly Dictionary<string, string[]> _backupSections = new(StringComparer.Ordinal)
    {
        ["Location"] = [nameof(AppSettings.LocationId), nameof(AppSettings.LocationNeedsConfirmation), nameof(AppSettings.SavedLocations)],
        ["PrayerClock"] = [nameof(AppSettings.UseAutomaticConvention), nameof(AppSettings.MethodId), nameof(AppSettings.AsrJuristic),
            nameof(AppSettings.HighLatitudeRule), nameof(AppSettings.Use24HourClock), nameof(AppSettings.SummerTimeOverrides), nameof(AppSettings.HijriAdjustment),
            nameof(AppSettings.LocationMinuteAdjustments), nameof(AppSettings.NotificationsEnabled), nameof(AppSettings.NotificationPauseMinutes)],
        ["AudioAdhkar"] = [nameof(AppSettings.PrayerAudioEnabled), nameof(AppSettings.AudioVolume), nameof(AppSettings.PrayerNotifications), nameof(AppSettings.Adhkar), nameof(AppSettings.TextAdhkar)],
        ["PrayerReminders"] = [nameof(AppSettings.PrayerNotifications)],
        ["Adhkar"] = [nameof(AppSettings.Adhkar)],
        ["TextAdhkar"] = [nameof(AppSettings.TextAdhkar)],
        ["General"] = [nameof(AppSettings.Language), nameof(AppSettings.UseDarkMode), nameof(AppSettings.StartMinimized),
            nameof(AppSettings.CloseToTray), nameof(AppSettings.ReadingHighlightSpeed)]
    };

    private readonly string _path = Path.GetFullPath(settingsPath);
    private readonly ILogger<SettingsService> _logger = logger;
    private readonly ManualLocationService _manualLocations = manualLocations;
    private readonly string _installedVersion = installedVersion ?? App.ReleaseVersion;
    private string _profileStatusKey = "";
    private string _transferStatusKey = "";

    /// <inheritdoc />
    public string StatusKey => _profileStatusKey.Length > 0 ? _profileStatusKey : _transferStatusKey;

    /// <inheritdoc />
    public event EventHandler? StatusChanged;

    /// <inheritdoc />
    public AppSettings Load()
    {
        _setStatus("", profile: true, clearTransfer: true);
        var primary = _readProfile(_path);
        if (primary is AppSettings settings)
        {
            _logger.LogDebug("Loaded user settings");
            return _applyUpdateCheckDefaults(settings);
        }

        var firstRun = primary is ProfileReadFailure.Missing;
        // A newer app's profile must not be replaced by an older backup or defaults.
        if (primary is not ProfileReadFailure.NewerVersion)
        {
            var backup = _readProfile(_path + ".bak");
            if (backup is AppSettings recovered)
            {
                _logger.LogWarning("Recovered user settings from the last-known-good backup");
                _setStatus("SettingsRecovered", profile: true);
                return _applyUpdateCheckDefaults(recovered);
            }
            firstRun &= backup is ProfileReadFailure.Missing;
        }

        if (!firstRun)
            _setStatus("SettingsLoadFailed", profile: true);
        else
            _logger.LogInformation("No user settings file exists; defaults are used");
        var defaults = _normalize(_loadDefaults());
        // Never re-detect preferences after corruption, recovery or a schema mismatch.
        if (firstRun) initializeFirstRun?.Invoke(defaults);
        return _applyUpdateCheckDefaults(defaults);
    }

    private AppSettings _applyUpdateCheckDefaults(AppSettings settings)
    {
        if (!ReleaseChecker.IsNewerThan(_installedVersion, settings.UpdateCheckDefaultsVersion)) return settings;
        if (!settings.NotifyAboutUpdates)
            _logger.LogInformation("Enabled automatic update checks after an app upgrade");
        settings.NotifyAboutUpdates = true;
        settings.UpdateCheckDefaultsVersion = _installedVersion;
        return settings;
    }

    /// <inheritdoc />
    public void Save(AppSettings settings)
    {
        try
        {
            var primary = _readProfile(_path);
            if (primary is ProfileReadFailure.NewerVersion || settings.SchemaVersion > _CURRENT_SCHEMA_VERSION)
                throw new JsonException("A newer settings schema cannot be overwritten by this application version.");

            // Only a successfully read primary can become the last-known-good backup.
            AppSettings? previousSettings = primary switch
            {
                AppSettings previous => previous,
                ProfileReadFailure => null
            };
            if (previousSettings is not null) _writeAtomic(_path + ".bak", JsonSerializer.Serialize(previousSettings, _jsonOptions));
            settings.LocationMinuteAdjustments ??= new(StringComparer.OrdinalIgnoreCase);
            settings.LocationMinuteAdjustments[settings.LocationId] = _normalizeAdjustments(settings.MinuteAdjustments);
            var json = JsonSerializer.Serialize(settings, _jsonOptions);
            _writeAtomic(_path, json);
            if (previousSettings is null && _readProfile(_path + ".bak") is not AppSettings) _writeAtomic(_path + ".bak", json);
            if (string.Equals(_profileStatusKey, "SettingsSaveFailed", StringComparison.OrdinalIgnoreCase)
                || string.Equals(_profileStatusKey, "SettingsLoadFailed", StringComparison.OrdinalIgnoreCase))
                _setStatus("", profile: true);
            _logger.LogDebug("Saved user settings");
        }
        catch (Exception exception) when (_isStorageFailure(exception))
        {
            _logger.LogError("User settings could not be saved ({ErrorType})", exception.GetType().Name);
            _setStatus("SettingsSaveFailed", profile: true);
        }
    }

    /// <inheritdoc />
    public bool ExportBackup(AppSettings settings, MovementBreakPreferences? movement, string section, string path)
    {
        try
        {
            var destination = Path.GetFullPath(path);
            if (_isProfilePath(destination)
                || destination.Equals(Path.Combine(Path.GetDirectoryName(_path)!, "window-position.json"), StringComparison.OrdinalIgnoreCase)
                || !Path.GetExtension(destination).Equals(".json", StringComparison.OrdinalIgnoreCase))
                throw new IOException("Select a JSON backup path outside the active profile files.");
            if (settings.SchemaVersion > _CURRENT_SCHEMA_VERSION) throw new JsonException("Unsupported settings version.");
            var values = JsonSerializer.SerializeToNode(settings, _jsonOptions)!.AsObject();
            if (section is "All" or "PrayerClock")
            {
                var snapshot = _normalize(values.Deserialize<AppSettings>(_jsonOptions)!);
                snapshot.MinuteAdjustments = _normalizeAdjustments(settings.MinuteAdjustments);
                snapshot.LocationMinuteAdjustments[snapshot.LocationId] = snapshot.MinuteAdjustments;
                values = JsonSerializer.SerializeToNode(snapshot, _jsonOptions)!.AsObject();
            }
            if (section == "All")
            {
                if (movement is null) throw new InvalidDataException("Movement preferences are unavailable.");
                movement = MovementBreakRepository.Normalize(movement);
                foreach (var key in new[] { nameof(AppSettings.StartOnLogin), nameof(AppSettings.LoggingEnabled), nameof(AppSettings.DebugLoggingEnabled),
                    nameof(AppSettings.NotifyAboutUpdates), nameof(AppSettings.UpdateCheckDefaultsVersion),
                    nameof(AppSettings.LastUpdateCheckUtc), nameof(AppSettings.LastNotifiedUpdateVersion),
                    nameof(AppSettings.LogCleanupIntervalDays), nameof(AppSettings.LogRetentionDays),
                    nameof(AppSettings.RecentPrayerAlerts), nameof(AppSettings.NotificationsPausedUntilUtc) }) values.Remove(key);
            }
            else
            {
                var sectionKeys = _getBackupKeys(section);
                values = new JsonObject(sectionKeys.Select(key =>
                    new KeyValuePair<string, JsonNode?>(key, values[key]?.DeepClone())));
            }
            var json = JsonSerializer.Serialize(new BackupDocument(_BACKUP_FORMAT, 1, section, values, movement), _jsonOptions);
            if (System.Text.Encoding.UTF8.GetByteCount(json) > _BACKUP_SIZE_LIMIT)
                throw new InvalidDataException("The settings backup exceeds the size limit.");
            _writeAtomic(destination, json);
            _setStatus("SettingsExported");
            _logger.LogInformation("Exported a settings backup for {Section}", section);
            return true;
        }
        catch (Exception exception) when (_isStorageFailure(exception) || exception is InvalidDataException or InvalidOperationException)
        {
            _logger.LogWarning("Could not export settings backup for {Section} ({ErrorType})", section, exception.GetType().Name);
            _setStatus("SettingsExportFailed");
            return false;
        }
    }

    /// <inheritdoc />
    public SettingsBackup? ReadBackup(AppSettings current, string section, string path)
    {
        try
        {
            using var file = File.OpenRead(path);
            if (file.Length > _BACKUP_SIZE_LIMIT) throw new InvalidDataException("Settings backup is too large.");
            var root = JsonNode.Parse(file) as JsonObject ?? throw new JsonException("Expected a JSON object.");
            var legacy = !root.ContainsKey("Format") && section == "All";
            var document = legacy
                ? new BackupDocument(_BACKUP_FORMAT, 1, section, root, null)
                : root.Deserialize<BackupDocument>(_jsonOptions);
            if (document is null || document.Format != _BACKUP_FORMAT || document.Version != 1
                || document.Values is null)
                throw new JsonException("This file is for another section or backup version.");
            // The three older audio subsection backups still restore through their parent scope.
            if (document.Section != section && !(section == "AudioAdhkar"
                && document.Section is "PrayerReminders" or "Adhkar" or "TextAdhkar"))
                throw new JsonException("This file is for another settings section.");
            section = document.Section;

            var values = document.Values;
            if (!legacy) _validateBackupAudio(values);
            MovementBreakPreferences? movement = null;
            if (section == "All")
            {
                _validateImportDocument(values.ToJsonString());
                if (!legacy && (!values.ContainsKey(nameof(AppSettings.SchemaVersion))
                    || !_hasRequiredBackupKeys(values, _backupSections.Values.SelectMany(keys => keys))))
                    throw new JsonException("The complete backup is missing settings.");
                if (document.Movement is { } preferences)
                {
                    if (root["Movement"] is not JsonObject movementValues
                        || !movementValues.ContainsKey(nameof(MovementBreakPreferences.Enabled))
                        || !movementValues.ContainsKey(nameof(MovementBreakPreferences.IntervalMinutes))
                        || !movementValues.ContainsKey(nameof(MovementBreakPreferences.DisplaySeconds))
                        || !movementValues.ContainsKey(nameof(MovementBreakPreferences.Practices)))
                        throw new JsonException("The complete backup is missing movement preferences.");
                    if (preferences.IntervalMinutes is < 1 or > 1440 || preferences.DisplaySeconds is < 5 or > 600)
                        throw new InvalidDataException("Invalid movement timing.");
                    movement = MovementBreakRepository.Normalize(preferences);
                }
                else if (!legacy) throw new JsonException("The complete backup requires movement settings.");
            }
            else
            {
                var keys = _getBackupKeys(section);
                if (!_hasRequiredBackupKeys(values, keys) || values.Any(pair => !keys.Contains(pair.Key))
                    || document.Movement is not null)
                    throw new JsonException("Incomplete settings section.");
                var merged = JsonSerializer.SerializeToNode(current, _jsonOptions)!.AsObject();
                foreach (var pair in values) merged[pair.Key] = pair.Value?.DeepClone();
                // Keep the selected city's active adjustments derived from the per-city map.
                if (section is "Location" or "PrayerClock") merged.Remove(nameof(AppSettings.MinuteAdjustments));
                values = merged;
            }
            var imported = values.Deserialize<AppSettings>(_jsonOptions) ?? throw new JsonException("Settings are missing.");
            if (imported.SchemaVersion > _CURRENT_SCHEMA_VERSION) throw new JsonException("Unsupported settings version.");
            if (section == "All" && !values.Any(pair => pair.Key.Equals(nameof(AppSettings.ReadingHighlightSpeed), StringComparison.OrdinalIgnoreCase)))
                imported.ReadingHighlightSpeed = current.ReadingHighlightSpeed;
            imported = _normalize(imported);
            if (section is "All" or "AudioAdhkar" or "Adhkar")
                _restoreAdhkarPaths(imported.Adhkar);
            _setStatus("");
            return new SettingsBackup(imported, movement, section);
        }
        catch (Exception exception) when (_isStorageFailure(exception) || exception is InvalidDataException or InvalidOperationException)
        {
            _logger.LogWarning("Could not read settings backup for {Section} ({ErrorType})", section, exception.GetType().Name);
            _setStatus("SettingsImportFailed");
            return null;
        }
    }

    private static string[] _getBackupKeys(string section) => _backupSections.TryGetValue(section, out var keys)
        ? keys : throw new JsonException("Unknown settings section.");

    // Backups created before the speed setting keep the device's current reading pace.
    private static bool _hasRequiredBackupKeys(JsonObject values, IEnumerable<string> keys) =>
        keys.All(key => (key == nameof(AppSettings.ReadingHighlightSpeed) && !values.ContainsKey(key))
            || values[key] is not null);

    private static void _validateBackupAudio(JsonObject values)
    {
        // Older envelopes can omit per-track switches and use the original text list.
        if (values.TryGetPropertyValue(nameof(AppSettings.Adhkar), out var playlist)
            && (playlist is not JsonObject audio || !_hasRequiredBackupKeys(audio,
                [nameof(AdhkarSettings.Enabled), nameof(AdhkarSettings.RandomOrder),
                    nameof(AdhkarSettings.IntervalMinutes), nameof(AdhkarSettings.AudioFiles)])))
            throw new JsonException("The backup is missing Adhkar playlist settings.");

        if (values.TryGetPropertyValue(nameof(AppSettings.TextAdhkar), out var readings)
            && (readings is not JsonObject text || !_hasRequiredBackupKeys(text,
                [nameof(TextAdhkarSettings.Enabled), nameof(TextAdhkarSettings.DisplaySeconds), nameof(TextAdhkarSettings.PauseMinutes)])
                || (text[nameof(TextAdhkarSettings.Categories)] is not JsonObject && text["texts"] is not JsonArray)))
            throw new JsonException("The backup is missing text Adhkar settings.");
    }

    private void _restoreAdhkarPaths(AdhkarSettings settings)
    {
        var folder = new AdhkarRecordingFolder(Path.GetDirectoryName(_path)!);
        for (var index = 0; index < settings.AudioFiles.Count; index++)
        {
            var path = settings.AudioFiles[index];
            if (BundledAudio.AdhkarFiles.Contains(path, StringComparer.OrdinalIgnoreCase)) continue;
            var localPath = folder.ResolveBackupPath(path);
            if (localPath == path) continue;
            settings.AudioFiles[index] = localPath;
            if (settings.DisabledAudioFiles.Remove(path)) settings.DisabledAudioFiles.Add(localPath);
        }
    }

    private sealed record BackupDocument(string Format, int Version, string Section, JsonObject Values, MovementBreakPreferences? Movement);

    private ProfileReadResult _readProfile(string path)
    {
        try
        {
            // FileInfo uses -1 for a missing entry and still reports metadata access errors.
            if (new FileInfo(path).Attributes == (FileAttributes)(-1)) return ProfileReadFailure.Missing;
            var json = File.ReadAllText(path);
            var settings = JsonSerializer.Deserialize<AppSettings>(json, _jsonOptions)
                ?? throw new JsonException("Settings must be a JSON object.");
            if (settings.SchemaVersion <= _CURRENT_SCHEMA_VERSION) return _normalize(settings);
            _logReadFailure(path, new JsonException("Settings were created by a newer application version."));
            return ProfileReadFailure.NewerVersion;
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return ProfileReadFailure.Missing;
        }
        catch (Exception exception) when (_isStorageFailure(exception))
        {
            _logReadFailure(path, exception);
            return ProfileReadFailure.Unreadable;
        }
    }

    private void _logReadFailure(string path, Exception exception) =>
        _logger.LogWarning("Could not read {ProfileFile} ({ErrorType})",
            path == _path ? "the user settings file" : "the user settings backup", exception.GetType().Name);

    private static void _validateImportDocument(string json)
    {
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Object)
            throw new JsonException("Imported settings must be a JSON object.");
        JsonElement location = default;
        foreach (var property in document.RootElement.EnumerateObject())
        {
            if (property.Name.Equals(nameof(AppSettings.LocationId), StringComparison.OrdinalIgnoreCase))
                location = property.Value;
            if (property.Name.Equals(nameof(AppSettings.SchemaVersion), StringComparison.OrdinalIgnoreCase)
                && (property.Value.ValueKind != JsonValueKind.Number || !property.Value.TryGetInt32(out var version) || version < 1))
                throw new JsonException("Imported settings have an invalid schema version.");
        }
        if (location.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(location.GetString()))
            throw new JsonException("Imported settings must identify their selected location.");
    }

    private static void _writeAtomic(string path, string json)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporaryPath = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            using (var stream = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var writer = new StreamWriter(stream))
                writer.Write(json);
            File.Move(temporaryPath, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporaryPath)) File.Delete(temporaryPath);
        }
    }

    private bool _isProfilePath(string path) => new[] { _path, _path + ".bak", _path + ".tmp", _path + ".bak.tmp" }
        .Contains(path, StringComparer.OrdinalIgnoreCase);

    private static bool _isStorageFailure(Exception exception) => exception is JsonException or IOException
        or UnauthorizedAccessException or ArgumentException or NotSupportedException;

    private void _setStatus(string key, bool profile = false, bool clearTransfer = false)
    {
        var previous = StatusKey;
        if (profile) _profileStatusKey = key;
        else _transferStatusKey = key;
        if (clearTransfer) _transferStatusKey = "";
        if (!string.Equals(previous, StatusKey, StringComparison.OrdinalIgnoreCase))
            StatusChanged?.Invoke(this, EventArgs.Empty);
    }

    private AppSettings _loadDefaults()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(_DEFAULT_RESOURCE_NAME);
        if (stream is null)
        {
            _logger.LogError("Default settings resource {ResourceName} was not found", _DEFAULT_RESOURCE_NAME);
            return new AppSettings();
        }

        try
        {
            return JsonSerializer.Deserialize<AppSettings>(stream, _jsonOptions) ?? new AppSettings();
        }
        catch (JsonException exception)
        {
            _logger.LogError(exception, "Default settings JSON is invalid");
            return new AppSettings();
        }
    }

    private AppSettings _normalize(AppSettings settings)
    {
        var upgrading = settings.SchemaVersion < 4;
        settings.SchemaVersion = _CURRENT_SCHEMA_VERSION;
        if (string.IsNullOrWhiteSpace(settings.LocationId)) settings.LocationId = "geonames-276781";
        if (string.IsNullOrWhiteSpace(settings.Language)) settings.Language = "en";
        if (string.IsNullOrWhiteSpace(settings.MethodId)) settings.MethodId = "MWL";
        settings.MethodId = CalculationMethod.Find(settings.MethodId).Id;
        if (!Enum.IsDefined(settings.AsrJuristic)) settings.AsrJuristic = AsrJuristic.Standard;
        if (!Enum.IsDefined(settings.HighLatitudeRule)) settings.HighLatitudeRule = HighLatitudeRule.AngleBased;
        settings.AudioVolume = Math.Clamp(settings.AudioVolume, 0, 100);
        settings.ReadingHighlightSpeed = Math.Clamp(settings.ReadingHighlightSpeed,
            AppSettings.MinimumReadingHighlightSpeed, AppSettings.MaximumReadingHighlightSpeed);
        settings.NotificationPauseMinutes = Math.Clamp(settings.NotificationPauseMinutes, 1, 1440);
        settings.LogCleanupIntervalDays = Math.Clamp(settings.LogCleanupIntervalDays, 0, AppSettings.MaximumLogCleanupIntervalDays);
        settings.LogRetentionDays = Math.Clamp(settings.LogRetentionDays, 1, AppSettings.MaximumLogRetentionDays);
        settings.SummerTimeOverrides = (settings.SummerTimeOverrides ?? [])
            .Where(pair => !string.IsNullOrWhiteSpace(pair.Key) && pair.Value is not null)
            .GroupBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.Last().Value, StringComparer.OrdinalIgnoreCase);
        foreach (var preference in settings.SummerTimeOverrides.Values)
        {
            preference.AdjustmentMinutes = Math.Clamp(preference.AdjustmentMinutes, -180, 180);
            preference.Start ??= new() { Month = 3, Hour = 2 };
            preference.End ??= new() { Month = 10, Hour = 3 };
            _normalizeRule(preference.Start);
            _normalizeRule(preference.End);
        }
        settings.TextAdhkar ??= new();
        settings.TextAdhkar.Language = LocalizationService.Languages.FirstOrDefault(language =>
            language.Code.Equals(settings.TextAdhkar.Language, StringComparison.OrdinalIgnoreCase))?.Code;
        settings.TextAdhkar.DisplaySeconds = Math.Clamp(settings.TextAdhkar.DisplaySeconds, 5, 600);
        settings.TextAdhkar.PauseMinutes = Math.Clamp(settings.TextAdhkar.PauseMinutes, 1, 1440);
        _normalizeAdhkarCategories(settings.TextAdhkar, upgrading);
        settings.Adhkar ??= new();
        settings.Adhkar.IntervalMinutes = Math.Clamp(settings.Adhkar.IntervalMinutes, 1, 1440);
        _normalizeAdhkarAudio(settings.Adhkar);
        settings.SavedLocations ??= [];
        if (settings.SavedLocations.Count > 0)
        {
            settings.SavedLocations = settings.SavedLocations.Where(place => place is not null
                && !string.IsNullOrWhiteSpace(place.Id)
                && _manualLocations.Create(place.City, place.Latitude, place.Longitude, place.TimeZoneId,
                    place.CountryCode ?? "") is LocationInfo)
                .DistinctBy(place => place.Id, StringComparer.OrdinalIgnoreCase).ToList();
        }
        settings.HijriAdjustment = Math.Clamp(settings.HijriAdjustment, -2, 2);
        settings.PrayerNotifications = (settings.PrayerNotifications ?? [])
            .Where(pair => Enum.IsDefined(pair.Key)).ToDictionary(pair => pair.Key, pair => pair.Value);
        foreach (var prayer in Enum.GetValues<Prayer>())
        {
            if (!settings.PrayerNotifications.TryGetValue(prayer, out var notification)
                || notification is null)
            {
                notification = new PrayerNotificationSettings
                {
                    NotifyBefore = prayer != Prayer.Sunrise,
                    NotifyAtTime = prayer != Prayer.Sunrise
                };
                settings.PrayerNotifications[prayer] = notification;
            }
            notification.MinutesBefore = Math.Clamp(notification.MinutesBefore, 1, 180);
            notification.MinutesAfter = Math.Clamp(notification.MinutesAfter, 1, 180);
            notification.AudioPath ??= "";
        }
        settings.MinuteAdjustments = _normalizeAdjustments(settings.MinuteAdjustments);
        settings.LocationMinuteAdjustments = (settings.LocationMinuteAdjustments ?? [])
            .Where(pair => !string.IsNullOrWhiteSpace(pair.Key))
            .GroupBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => _normalizeAdjustments(group.Last().Value), StringComparer.OrdinalIgnoreCase);
        // Legacy corrections belong only to the location that was selected when they were saved.
        if (!settings.LocationMinuteAdjustments.ContainsKey(settings.LocationId))
            settings.LocationMinuteAdjustments[settings.LocationId] = new(settings.MinuteAdjustments);
        settings.MinuteAdjustments = new(settings.LocationMinuteAdjustments[settings.LocationId]);
        settings.RecentPrayerAlerts = (settings.RecentPrayerAlerts ?? [])
            .Where(key => !string.IsNullOrWhiteSpace(key)).Distinct(StringComparer.OrdinalIgnoreCase).TakeLast(128).ToList();
        return settings;
    }

    private static void _normalizeAdhkarAudio(AdhkarSettings settings)
    {
        var builtIn = BundledAudio.AdhkarFiles;
        var builtInNames = builtIn.Select(BundledAudio.GetFileName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        // Reserve installed filenames and keep the first saved custom file with each other filename.
        settings.AudioFiles = (settings.AudioFiles ?? [])
            .Where(path => !string.IsNullOrWhiteSpace(path)
                && !path.Equals("bundled:alhamdulillah", StringComparison.OrdinalIgnoreCase)
                && (builtIn.Contains(path, StringComparer.OrdinalIgnoreCase)
                    || !builtInNames.Contains(BundledAudio.GetFileName(path))))
            .Concat(builtIn)
            .DistinctBy(BundledAudio.GetFileName, StringComparer.OrdinalIgnoreCase)
            .ToList();
        settings.DisabledAudioFiles = new(settings.DisabledAudioFiles ?? [], StringComparer.OrdinalIgnoreCase);
        settings.DisabledAudioFiles.IntersectWith(settings.AudioFiles);
    }

    private static void _normalizeAdhkarCategories(TextAdhkarSettings settings, bool upgrading)
    {
        var categories = TextAdhkarSettings.CreateCategories();
        foreach (var category in categories.Keys.ToArray())
        {
            if (settings.Categories?.GetValueOrDefault(category) is { } saved)
                categories[category] = saved;
            var schedule = categories[category];
            schedule.Start = new(schedule.Start.Hour, schedule.Start.Minute);
            schedule.End = new(schedule.End.Hour, schedule.End.Minute);
            schedule.Texts = _normalizeTexts(schedule.Texts);
        }
        if (settings.Categories?.GetValueOrDefault(AdhkarCategory.Travel) is { } travel)
        {
            travel.Enabled = false;
            travel.Texts = _normalizeTexts(travel.Texts);
            categories[AdhkarCategory.Travel] = travel;
        }
        var legacy = _normalizeTexts(settings.LegacyTexts);
        // Existing custom lists previously replaced the whole automatic rotation.
        if (legacy.Count > 0 && !(upgrading && legacy.SequenceEqual(
                new[] { "سبحان الله", "الحمد لله", "الله أكبر" }, StringComparer.OrdinalIgnoreCase)))
        {
            categories[AdhkarCategory.General].Texts = legacy;
            categories[AdhkarCategory.Morning].Enabled = false;
            categories[AdhkarCategory.Evening].Enabled = false;
        }
        settings.LegacyTexts = null;
        settings.Categories = categories;
    }

    private static List<string> _normalizeTexts(List<string>? texts) => (texts ?? [])
        .Where(text => !string.IsNullOrWhiteSpace(text)).Select(text => text.Trim())
        .Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    private static Dictionary<Prayer, int> _normalizeAdjustments(Dictionary<Prayer, int>? adjustments) => (adjustments ?? [])
        .Where(pair => Enum.IsDefined(pair.Key))
        .ToDictionary(pair => pair.Key, pair => Math.Clamp(pair.Value, -60, 60));

    private static void _normalizeRule(SummerTimeRule rule)
    {
        rule.Month = Math.Clamp(rule.Month, 1, 12);
        rule.Day = Math.Clamp(rule.Day, 1, 31);
        rule.Occurrence = Math.Clamp(rule.Occurrence, 1, 5);
        if (!Enum.IsDefined(rule.Weekday)) rule.Weekday = DayOfWeek.Sunday;
        rule.Hour = Math.Clamp(rule.Hour, 0, 23);
        rule.Minute = Math.Clamp(rule.Minute, 0, 59);
    }
}
