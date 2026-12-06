// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.Text.Json;
using System.Text.Json.Serialization;
using RemoteBuddy.Core.Diagnostics;
using RemoteBuddy.Core.Localization;
using RemoteBuddy.Core.Models;

namespace RemoteBuddy.Core.Config;

public class ConfigService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly object _lock = new();
    private readonly string _configFilePath;
    private readonly string _backupFilePath;
    private bool _hasSaveFailure;

    public string ConfigFilePath => _configFilePath;

    public AppConfig Current { get; private set; }
    public bool HasSaveFailure => Volatile.Read(ref _hasSaveFailure);
    public event Action? SaveFailureChanged;

    public ConfigService(string? customPath = null)
    {
        if (!string.IsNullOrEmpty(customPath))
        {
            _configFilePath = customPath;
        }
        else
        {
            string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            string dir = Path.Combine(appData, "RemoteBuddy");
            Directory.CreateDirectory(dir);
            _configFilePath = Path.Combine(dir, "config.json");
        }

        _backupFilePath = _configFilePath + ".bak";
        Current = Load();
    }

    public static bool ReadDiagnosticLoggingEnabled(string? customPath = null)
    {
        string configPath;
        if (!string.IsNullOrEmpty(customPath))
        {
            configPath = customPath;
        }
        else
        {
            string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            configPath = Path.Combine(appData, "RemoteBuddy", "config.json");
        }

        foreach (string candidate in new[] { configPath, configPath + ".bak" })
        {
            try
            {
                if (!File.Exists(candidate)) continue;
                string json = File.ReadAllText(candidate);
                if (string.IsNullOrWhiteSpace(json)) continue;

                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.ValueKind != JsonValueKind.Object) continue;

                foreach (var prop in doc.RootElement.EnumerateObject())
                {
                    if (string.Equals(prop.Name, nameof(AppConfig.DiagnosticLoggingEnabled), StringComparison.OrdinalIgnoreCase))
                    {
                        if (prop.Value.ValueKind == JsonValueKind.True) return true;
                        if (prop.Value.ValueKind == JsonValueKind.False) return false;
                    }
                }

                return true;
            }
            catch
            {
                // Ignore read/parse errors and try backup or default to enabled without triggering AppLogger.
            }
        }

        return true;
    }

    public AppConfig Load()
    {
        AppConfig config;
        bool saveFailureChanged;
        lock (_lock)
        {
            config = LoadLocked(out saveFailureChanged);
        }
        if (saveFailureChanged) SaveFailureChanged?.Invoke();
        return config;
    }

    private AppConfig LoadLocked(out bool saveFailureChanged)
    {
        saveFailureChanged = false;
        bool hasMain = File.Exists(_configFilePath);
        if (hasMain && TryLoadFile(_configFilePath, out var config))
        {
            Current = config;
            AppLogger.Info($"Configuration loaded from {_configFilePath}. Devices: {Current.Devices.Count}, Selected: {Current.SelectedDeviceId ?? "none"}", "ConfigService");
            return Current;
        }

        // If main file exists but failed to load, quarantine it immediately
        // so subsequent saves or backups do not overwrite valid backups with corrupted data
        if (hasMain)
        {
            string corruptPath = _configFilePath + $".corrupt.{DateTime.UtcNow:yyyyMMddHHmmss}";
            try
            {
                File.Move(_configFilePath, corruptPath, overwrite: true);
                AppLogger.Warn($"Preserved corrupt config file as {corruptPath}", "ConfigService");
            }
            catch (Exception ex)
            {
                AppLogger.Warn($"Could not move corrupt config file: {ex.Message}", "ConfigService");
            }
        }

        // Fallback to backup if main file was corrupt or missing
        if (File.Exists(_backupFilePath))
        {
            if (TryLoadFile(_backupFilePath, out var backupConfig))
            {
                AppLogger.Warn($"Configuration restored from backup {_backupFilePath}", "ConfigService");
                Current = backupConfig;
                SaveLocked(out saveFailureChanged);
                return Current;
            }

            string corruptBackup = _backupFilePath + $".corrupt.{DateTime.UtcNow:yyyyMMddHHmmss}";
            try
            {
                File.Move(_backupFilePath, corruptBackup, overwrite: true);
                AppLogger.Warn($"Preserved corrupt backup file as {corruptBackup}", "ConfigService");
            }
            catch (Exception ex)
            {
                AppLogger.Warn($"Could not move corrupt backup file: {ex.Message}", "ConfigService");
            }
        }

        Current = new AppConfig();
        AppLogger.Info($"Initialized default configuration for {_configFilePath}", "ConfigService");
        return Current;
    }

    private static bool TryLoadFile(string path, out AppConfig config)
    {
        try
        {
            string json = File.ReadAllText(path);
            if (string.IsNullOrWhiteSpace(json))
            {
                config = null!;
                return false;
            }

            var parsed = JsonSerializer.Deserialize<AppConfig>(json, JsonOptions);
            if (parsed != null)
            {
                parsed.Language = AppLocalization.NormalizeLanguageCode(parsed.Language);
                if (!Enum.IsDefined(parsed.ColorMode)) parsed.ColorMode = ColorMode.System;
                parsed.InputTool ??= new();
                parsed.CustomApplications ??= new();
                parsed.Devices = DeduplicateDevices(parsed.Devices ?? new(), parsed.SelectedDeviceId);
                foreach (var dev in parsed.Devices)
                {
                    dev.ApplicationButtonProfiles ??= [];
                    foreach (var profile in dev.ApplicationButtonProfiles)
                    {
                        profile.Overrides ??= [];
                        string? derivedPfn = ApplicationButtonProfile.GetPackageFamilyNameFromPath(profile.ExecutablePath);
                        if (string.IsNullOrEmpty(profile.PackageFamilyName))
                        {
                            if (derivedPfn != null)
                            {
                                profile.PackageFamilyName = derivedPfn;
                                AppLogger.Info(
                                    $"Upgraded app mapping to PFN: exe={profile.ExecutablePath}, pfn={derivedPfn}",
                                    "KeyMapping");
                            }
                        }
                        else if (profile.PackageFamilyName.Contains("__", StringComparison.Ordinal) &&
                                 derivedPfn != null &&
                                 !string.Equals(profile.PackageFamilyName, derivedPfn, StringComparison.OrdinalIgnoreCase))
                        {
                            // Older builds stored the whole WindowsApps folder name
                            // ({Name}_{Version}_{Arch}__{PublisherId}) as the PFN, which
                            // never matches GetPackageFamilyName at runtime.
                            AppLogger.Info(
                                $"Repaired stale app mapping PFN: exe={profile.ExecutablePath}, " +
                                $"from={profile.PackageFamilyName}, to={derivedPfn}",
                                "KeyMapping");
                            profile.PackageFamilyName = derivedPfn;
                        }
                    }
                    if (dev.Mappings == null || dev.Mappings.Count == 0)
                    {
                        dev.Mappings = RemoteDevice.CreateDefaultMappings(dev.ModelType);
                    }
                    else
                    {
                        foreach (var mapping in dev.Mappings)
                        {
                            mapping.MigrateLegacyIfNeeded();
                        }
                    }
                }
                config = parsed;
                return true;
            }
        }
        catch (Exception ex)
        {
            AppLogger.Error($"Failed to parse config file at {path}", ex, "ConfigService");
        }

        config = null!;
        return false;
    }

    public static List<RemoteDevice> DeduplicateDevices(IEnumerable<RemoteDevice> devices, string? preferredSelectedId = null)
    {
        var result = new List<RemoteDevice>();
        var byAddress = new Dictionary<ulong, int>();
        var byId = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        foreach (var dev in devices)
        {
            if (dev == null) continue;

            int existingIndex = -1;
            if (dev.BluetoothAddress != 0 && byAddress.TryGetValue(dev.BluetoothAddress, out int addrIdx))
            {
                existingIndex = addrIdx;
            }
            else if (dev.BluetoothAddress == 0 && !string.IsNullOrEmpty(dev.Id) && byId.TryGetValue(dev.Id, out int idIdx))
            {
                existingIndex = idIdx;
            }
            else if (dev.BluetoothAddress == 0 && string.IsNullOrEmpty(dev.Id) && result.Contains(dev))
            {
                continue;
            }

            if (existingIndex < 0)
            {
                int idx = result.Count;
                result.Add(dev);
                if (dev.BluetoothAddress != 0) byAddress[dev.BluetoothAddress] = idx;
                else if (!string.IsNullOrEmpty(dev.Id)) byId[dev.Id] = idx;
                continue;
            }

            var existing = result[existingIndex];
            bool preferIncoming = !string.IsNullOrEmpty(preferredSelectedId) &&
                string.Equals(dev.Id, preferredSelectedId, StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(existing.Id, preferredSelectedId, StringComparison.OrdinalIgnoreCase);

            if (preferIncoming)
            {
                if ((dev.Mappings == null || dev.Mappings.Count == 0) && existing.Mappings is { Count: > 0 })
                {
                    dev.Mappings = existing.Mappings;
                }
                dev.ContainerId ??= existing.ContainerId;
                result[existingIndex] = dev;
            }
            else
            {
                if ((existing.Mappings == null || existing.Mappings.Count == 0) && dev.Mappings is { Count: > 0 })
                {
                    existing.Mappings = dev.Mappings;
                }
                existing.ContainerId ??= dev.ContainerId;
            }
        }

        return result;
    }

    public RemoteDevice UpsertDevice(RemoteDevice device, bool select = true, bool save = true)
    {
        ArgumentNullException.ThrowIfNull(device);
        RemoteDevice canonical;
        bool saveFailureChanged = false;
        lock (_lock)
        {
            canonical = UpsertDeviceLocked(Current, device, select);
            if (save)
            {
                SaveLocked(out saveFailureChanged);
            }
        }
        if (saveFailureChanged) SaveFailureChanged?.Invoke();
        return canonical;
    }

    private static RemoteDevice UpsertDeviceLocked(AppConfig config, RemoteDevice device, bool select)
    {
        RemoteDevice canonical;
        if (string.IsNullOrEmpty(device.Id))
        {
            device.Id = device.BluetoothAddress != 0
                ? device.BluetoothAddress.ToString("X12")
                : Guid.NewGuid().ToString("N");
        }

        var existing = config.Devices.FirstOrDefault(d => d.MatchesPhysicalDevice(device));
        if (existing != null)
        {
            if (!string.IsNullOrWhiteSpace(device.Name)) existing.Name = device.Name;
            if (device.ModelType != RemoteModelType.Unknown) existing.ModelType = device.ModelType;
            if (device.ContainerId.HasValue) existing.ContainerId = device.ContainerId;
            if (!string.IsNullOrEmpty(device.HidDevicePath))
            {
                existing.HidDevicePath = device.HidDevicePath;
                existing.HidUsagePage = device.HidUsagePage;
                existing.HidUsage = device.HidUsage;
                existing.HidReportLength = device.HidReportLength;
                existing.HidCaptureStatus = device.HidCaptureStatus;
            }
            if (existing.Mappings == null || existing.Mappings.Count == 0)
            {
                existing.Mappings = device.Mappings is { Count: > 0 }
                    ? device.Mappings
                    : RemoteDevice.CreateDefaultMappings(existing.ModelType);
            }

            config.Devices.RemoveAll(d => !ReferenceEquals(d, existing) && d.MatchesPhysicalDevice(device));
            canonical = existing;
        }
        else
        {
            if (device.Mappings == null || device.Mappings.Count == 0)
            {
                device.Mappings = RemoteDevice.CreateDefaultMappings(device.ModelType);
            }
            config.Devices.Add(device);
            canonical = device;
        }

        if (select)
        {
            config.SelectedDeviceId = canonical.Id;
        }
        return canonical;
    }

    public bool TrySaveOnboarding(InputToolConfig? tool, RemoteDevice? device, bool? completed, out RemoteDevice? savedDevice)
    {
        bool saved;
        bool saveFailureChanged;
        savedDevice = null;
        lock (_lock)
        {
            var draft = CreateSnapshot(Current);
            Apply(draft);
            saved = SaveLocked(out saveFailureChanged, CreateSnapshot(draft));
            if (saved) savedDevice = Apply(Current);
        }
        if (saveFailureChanged) SaveFailureChanged?.Invoke();
        return saved;

        RemoteDevice? Apply(AppConfig config)
        {
            if (completed is true) config.HasCompletedOnboarding = true;
            if (completed.HasValue) config.HasSkippedOnboarding = !completed.Value;
            if (tool != null)
            {
                config.InputTool.Tool = tool.Tool;
                config.InputTool.TriggerMode = tool.TriggerMode;
                config.InputTool.Shortcut = tool.Shortcut;
            }
            return device == null ? null : UpsertDeviceLocked(config, device, select: true);
        }
    }

    public void Update(Action<AppConfig> mutator, bool save = true)
    {
        ArgumentNullException.ThrowIfNull(mutator);
        bool saveFailureChanged = false;
        lock (_lock)
        {
            mutator(Current);
            if (save)
            {
                SaveLocked(out saveFailureChanged);
            }
        }
        if (saveFailureChanged) SaveFailureChanged?.Invoke();
    }

    public bool Save()
    {
        bool succeeded;
        bool saveFailureChanged;
        lock (_lock)
        {
            succeeded = SaveLocked(out saveFailureChanged);
        }
        if (saveFailureChanged) SaveFailureChanged?.Invoke();
        return succeeded;
    }

    private bool SaveLocked(out bool saveFailureChanged, AppConfig? snapshot = null)
    {
        bool succeeded = TryWriteSnapshotLocked(snapshot);
        bool hasFailure = !succeeded;
        saveFailureChanged = _hasSaveFailure != hasFailure;
        Volatile.Write(ref _hasSaveFailure, hasFailure);
        return succeeded;
    }

    private bool TryWriteSnapshotLocked(AppConfig? snapshot = null)
    {
        string tempFile = _configFilePath + $".{Guid.NewGuid():N}.tmp";
        bool cleanupNeeded = true;
        try
        {
            snapshot ??= CreateSnapshot(Current);
            string? dir = Path.GetDirectoryName(_configFilePath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            string json = JsonSerializer.Serialize(snapshot, JsonOptions);
            File.WriteAllText(tempFile, json);

            if (File.Exists(_configFilePath))
            {
                try
                {
                    File.Replace(tempFile, _configFilePath, _backupFilePath, ignoreMetadataErrors: true);
                    cleanupNeeded = false;
                }
                catch (Exception ex) when (ex is IOException or PlatformNotSupportedException)
                {
                    AppLogger.Warn($"File.Replace failed ({ex.Message}), falling back to direct copy", "ConfigService");
                    File.Copy(_configFilePath, _backupFilePath, overwrite: true);
                    File.Move(tempFile, _configFilePath, overwrite: true);
                    cleanupNeeded = false;
                }
            }
            else
            {
                File.Move(tempFile, _configFilePath, overwrite: true);
                cleanupNeeded = false;
                try
                {
                    File.Copy(_configFilePath, _backupFilePath, overwrite: true);
                }
                catch { }
            }

            AppLogger.Info($"Configuration safely saved to {_configFilePath}", "ConfigService");
            return true;
        }
        catch (Exception ex)
        {
            AppLogger.Error($"Failed to save configuration to {_configFilePath}", ex, "ConfigService");
            return false;
        }
        finally
        {
            if (cleanupNeeded && File.Exists(tempFile))
            {
                try { File.Delete(tempFile); } catch { }
            }
        }
    }

    private static AppConfig CreateSnapshot(AppConfig source)
    {
        var input = source.InputTool ?? new InputToolConfig();
        return new AppConfig
        {
            Version = source.Version,
            Language = source.Language,
            ColorMode = source.ColorMode,
            LaunchAtStartup = source.LaunchAtStartup,
            MinimizeToTrayOnClose = source.MinimizeToTrayOnClose,
            ReceiveUpdateNotifications = source.ReceiveUpdateNotifications,
            DiagnosticLoggingEnabled = source.DiagnosticLoggingEnabled,
            HideAllActionFeedback = source.HideAllActionFeedback,
            HideSuccessActionFeedback = source.HideSuccessActionFeedback,
            HasCompletedOnboarding = source.HasCompletedOnboarding,
            HasSkippedOnboarding = source.HasSkippedOnboarding,
            VoiceAutoStopMinutes = source.VoiceAutoStopMinutes,
            SelectedDeviceId = source.SelectedDeviceId,
            InputTool = new InputToolConfig
            {
                Tool = input.Tool,
                TriggerMode = input.TriggerMode,
                Shortcut = input.Shortcut,
                PreferredAudioInputDevice = input.PreferredAudioInputDevice
            },
            AppIntegrations = source.AppIntegrations != null
                ? new Dictionary<string, bool>(source.AppIntegrations)
                : new(),
            CustomApplications = (source.CustomApplications ?? [])
                .Select(app => app.Clone())
                .ToList(),
            Devices = DeduplicateDevices(source.Devices ?? [], source.SelectedDeviceId)
                .Select(d => new RemoteDevice
                {
                    Id = d.Id,
                    BluetoothAddress = d.BluetoothAddress,
                    ContainerId = d.ContainerId,
                    Name = d.Name,
                    ModelType = d.ModelType,
                    Gain = d.Gain,
                    VoiceButtonMode = d.VoiceButtonMode,
                    ApplicationButtonProfiles = d.ApplicationButtonProfiles.Select(profile => profile.Clone()).ToList(),
                    Mappings = (d.Mappings ?? [])
                        .Select(m => m.Clone())
                        .ToList()
                })
                .ToList()
        };
    }
}
