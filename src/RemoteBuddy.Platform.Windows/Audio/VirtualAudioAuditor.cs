// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.Diagnostics;
using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;
using NAudio.Wave;
using RemoteBuddy.Core.Diagnostics;
using RemoteBuddy.Core.Localization;

namespace RemoteBuddy.Platform.Windows.Audio;

public enum DriverReadinessStatus
{
    Ready,
    NotInstalled,
    Disabled,
    RebootRequired,
    InitializationFailed
}

public enum CableOutputReadiness
{
    Unknown,
    Active,
    Disabled,
    Missing
}

public static class VirtualAudioAuditor
{
    private static readonly TimeSpan CacheTtl = TimeSpan.FromSeconds(5);
    private static readonly object _auditLock = new();
    private static readonly object _notificationLock = new();
    private static readonly object _resolutionLock = new();
    private static readonly PropertyKey ContainerIdKey = new(new Guid("8C7ED206-3F8A-4827-B3AB-AE9E1FAEFC6C"), 2);
    private static int _endpointVersion;
    private static bool _prewarmEnabled;
    private static Task<EndpointResolution>? _resolving;
    // Only the resolver uses the metadata. Notifications queue property invalidations separately.
    private static readonly Dictionary<string, EndpointMetadata> EndpointProperties = new(StringComparer.Ordinal);
    private static readonly HashSet<string> ChangedEndpointProperties = new(StringComparer.Ordinal);
    private static bool _clearEndpointProperties;
    private static EndpointResolution? _resolved;
    private static AuditSnapshot? _lastAudit;

    private sealed record EndpointMetadata(string AdapterName, string FriendlyName, Guid? ContainerId);
    private sealed record EndpointResolution(int Version, CableEndpoint? Input, CableEndpoint? Output,
        DriverReadinessStatus UnavailableStatus, DateTime ResolvedAt);
    private sealed record AuditSnapshot(EndpointResolution Resolution, DriverReadinessStatus Status,
        CableOutputReadiness Output, DateTime AuditedAt);

    internal readonly record struct CableEndpoint(
        string Id, string AdapterName, Guid? ContainerId, DeviceState State, string FriendlyName = "");
    private static MMDeviceEnumerator? _notificationEnumerator;
    private static EndpointNotificationClient? _notificationClient;

    public static DriverReadinessStatus? StatusOverride { get; set; }
    public static CableOutputReadiness? CableOutputOverride { get; set; }
    public static bool IsCableOutputActive => GetCableOutputStatus() == CableOutputReadiness.Active;
    public static bool IsCableOutputDisabled => GetCableOutputStatus() == CableOutputReadiness.Disabled;
    public static bool IsCableOutputMissing => GetCableOutputStatus() == CableOutputReadiness.Missing;

    public static CableOutputReadiness GetCableOutputStatus() =>
        CableOutputOverride ?? (StatusOverride is { } status
            ? GetOverrideOutput(status)
            : Volatile.Read(ref _lastAudit)?.Output ?? CableOutputReadiness.Unknown);

    private static CableOutputReadiness GetOverrideOutput(DriverReadinessStatus status) =>
        status == DriverReadinessStatus.Ready ? CableOutputReadiness.Active : CableOutputReadiness.Unknown;

    private sealed class EndpointNotificationClient : IMMNotificationClient
    {
        public void OnDeviceStateChanged(string deviceId, DeviceState newState) => InvalidateEndpoints();
        public void OnDeviceAdded(string pwstrDeviceId) => InvalidateEndpoints(pwstrDeviceId);
        public void OnDeviceRemoved(string deviceId) => InvalidateEndpoints(deviceId);
        public void OnDefaultDeviceChanged(DataFlow flow, Role role, string defaultDeviceId) { }
        public void OnPropertyValueChanged(string pwstrDeviceId, PropertyKey key)
        {
            if (key.Equals(ContainerIdKey) || key.Equals(PropertyKeys.PKEY_DeviceInterface_FriendlyName) ||
                key.Equals(PropertyKeys.PKEY_Device_FriendlyName))
                InvalidateEndpoints(pwstrDeviceId);
        }
    }

    private static void EnsureEndpointNotificationRegistered()
    {
        lock (_notificationLock)
        {
            if (_notificationEnumerator != null) return;
            try
            {
                var enumerator = new MMDeviceEnumerator();
                var client = new EndpointNotificationClient();
                if (enumerator.RegisterEndpointNotificationCallback(client) == 0)
                {
                    _notificationEnumerator = enumerator;
                    _notificationClient = client;
                }
                else
                {
                    enumerator.Dispose();
                }
            }
            catch (Exception ex)
            {
                AppLogger.Debug($"Endpoint notification callback registration skipped: {ex.Message}", "VirtualAudioAuditor");
            }
        }
    }

    public static void PrewarmEndpointCache()
    {
        lock (_resolutionLock) _prewarmEnabled = true;
        _ = ResolveEndpointsAsync();
    }

    public static void Shutdown()
    {
        lock (_resolutionLock)
        {
            _prewarmEnabled = false;
            _clearEndpointProperties = true;
            Interlocked.Increment(ref _endpointVersion);
            Volatile.Write(ref _resolved, null);
            Volatile.Write(ref _lastAudit, null);
        }

        lock (_notificationLock)
        {
            if (_notificationEnumerator == null) return;
            try
            {
                if (_notificationClient != null)
                    _notificationEnumerator.UnregisterEndpointNotificationCallback(_notificationClient);
            }
            catch { }
            try { _notificationEnumerator.Dispose(); } catch { }
            _notificationEnumerator = null;
            _notificationClient = null;
        }
    }

    public static void ResetDeviceCache() => InvalidateEndpoints(clearAllProperties: true);

    private static void InvalidateEndpoints(string? changedId = null, bool clearAllProperties = false)
    {
        lock (_resolutionLock)
        {
            if (changedId != null) ChangedEndpointProperties.Add(changedId);
            _clearEndpointProperties |= clearAllProperties;
            Interlocked.Increment(ref _endpointVersion);
            if (_prewarmEnabled) _ = ResolveEndpointsAsync();
        }
    }

    private static Task<EndpointResolution> ResolveEndpointsAsync()
    {
        lock (_resolutionLock)
        {
            if (IsCurrent(_resolved)) return Task.FromResult(_resolved!);
            return _resolving ??= Task.Run(ResolveEndpoints);
        }
    }

    private static bool IsCurrent(EndpointResolution? resolved) =>
        resolved != null && resolved.Version == Volatile.Read(ref _endpointVersion) &&
        ((resolved.Input != null && resolved.Output is { State: DeviceState.Active }) ||
            DateTime.UtcNow - resolved.ResolvedAt < CacheTtl);

    private static EndpointResolution ResolveEndpoints()
    {
        EnsureEndpointNotificationRegistered();
        while (true)
        {
            int version;
            lock (_resolutionLock)
            {
                version = _endpointVersion;
                if (_clearEndpointProperties) EndpointProperties.Clear();
                foreach (string id in ChangedEndpointProperties) EndpointProperties.Remove(id);
                _clearEndpointProperties = false;
                ChangedEndpointProperties.Clear();
            }
            var resolved = ScanEndpoints(version);
            lock (_resolutionLock)
            {
                if (_prewarmEnabled && version != _endpointVersion) continue;
                Volatile.Write(ref _resolved, resolved);
                _resolving = null;
                return resolved;
            }
        }
    }

    private static EndpointResolution ScanEndpoints(int version)
    {
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            var enumeratedIds = new HashSet<string>(StringComparer.Ordinal);
            var inputs = ReadCableEndpoints(enumerator, DataFlow.Render, enumeratedIds);
            var outputs = ReadCableEndpoints(enumerator, DataFlow.Capture, enumeratedIds);
            foreach (string id in EndpointProperties.Keys.Where(id => !enumeratedIds.Contains(id)).ToArray())
                EndpointProperties.Remove(id);
            var pair = SelectCableEndpoints(inputs, outputs);
            var renderCandidates = GetCableRenderCandidates(inputs);
            var unavailable = renderCandidates.Any(device => device.State == DeviceState.Disabled)
                ? DriverReadinessStatus.Disabled
                : renderCandidates.Any(device => device.State is DeviceState.NotPresent or DeviceState.Unplugged)
                    ? DriverReadinessStatus.RebootRequired
                    : DriverReadinessStatus.NotInstalled;
            return new EndpointResolution(version, pair.Input, pair.Output, unavailable, DateTime.UtcNow);
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"VB-CABLE endpoint resolution failed: {ex.Message}", "VirtualAudioAuditor");
            return new EndpointResolution(version, null, null, DriverReadinessStatus.InitializationFailed, DateTime.UtcNow);
        }
    }

    public static DriverReadinessStatus AuditCableInputDevice(bool forceRefresh = false)
    {
        lock (_auditLock)
        {
            if (StatusOverride is { } overridden) return overridden;
            var previous = Volatile.Read(ref _lastAudit);
            if (!forceRefresh && previous != null && IsCurrent(previous.Resolution) &&
                DateTime.UtcNow - previous.AuditedAt < CacheTtl)
                return previous.Status;

            var resolution = ResolveEndpointsAsync().GetAwaiter().GetResult();
            var status = RunAudit(resolution, out var output);
            Volatile.Write(ref _lastAudit, new AuditSnapshot(resolution, status, output, DateTime.UtcNow));
            return status;
        }
    }

    public static DriverReadinessStatus GetCachedStatus()
    {
        if (StatusOverride is { } overridden) return overridden;
        var previous = Volatile.Read(ref _lastAudit);
        return previous != null && IsCurrent(previous.Resolution)
            ? previous.Status
            : AuditCableInputDevice();
    }

    public static bool TryGetCachedStatus(out DriverReadinessStatus status, out CableOutputReadiness cableOutput)
    {
        if (StatusOverride is { } overridden)
        {
            status = overridden;
            cableOutput = CableOutputOverride ?? GetOverrideOutput(overridden);
            return true;
        }

        var snapshot = Volatile.Read(ref _lastAudit);
        status = snapshot?.Status ?? DriverReadinessStatus.NotInstalled;
        cableOutput = CableOutputOverride ?? snapshot?.Output ?? CableOutputReadiness.Unknown;
        return snapshot != null;
    }

    internal static string DescribeMixFormat(WaveFormat? mixFormat) => mixFormat == null
        ? "unknown"
        : $"{mixFormat.SampleRate}Hz {mixFormat.BitsPerSample}-bit {mixFormat.Channels}ch {mixFormat.Encoding}";

    private static DriverReadinessStatus RunAudit(EndpointResolution resolution, out CableOutputReadiness outputStatus)
    {
        outputStatus = resolution.Input == null ? CableOutputReadiness.Unknown : resolution.Output?.State switch
        {
            DeviceState.Active => CableOutputReadiness.Active,
            DeviceState.Disabled => CableOutputReadiness.Disabled,
            _ => CableOutputReadiness.Missing
        };
        if (resolution.Input is not { } input)
        {
            AppLogger.Warn($"VB-CABLE audit result: {resolution.UnavailableStatus} (active render endpoint not found)", "VirtualAudioAuditor");
            return resolution.UnavailableStatus;
        }

        if (outputStatus != CableOutputReadiness.Active)
            AppLogger.Warn($"VB-CABLE paired recording endpoint: {outputStatus}", "VirtualAudioAuditor");

        WaveFormat? mixFormat = null;
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            using var cableInput = enumerator.GetDevice(input.Id);
            return TestCableInput(cableInput, outputStatus, ref mixFormat);
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"VB-CABLE audit failed (HResult=0x{ex.HResult:X8}, MixFormat={DescribeMixFormat(mixFormat)}): {ex.Message}", "VirtualAudioAuditor");
            return DriverReadinessStatus.InitializationFailed;
        }
    }

    private static DriverReadinessStatus TestCableInput(MMDevice cableInput, CableOutputReadiness outputStatus, ref WaveFormat? mixFormat)
    {
        try
        {
            using var client = cableInput.AudioClient;
            mixFormat = client.MixFormat;
        }
        catch { }
        if (mixFormat != null && (mixFormat.SampleRate != 16000 || mixFormat.Channels != 1 || mixFormat.BitsPerSample != 16))
        {
            AppLogger.Debug($"VB-CABLE native MixFormat ({DescribeMixFormat(mixFormat)}) differs from 16kHz 16-bit Mono; relying on WASAPI shared-mode resampler", "VirtualAudioAuditor");
        }

        // Real WASAPI test open
        using var testOut = new WasapiOut(cableInput, AudioClientShareMode.Shared, useEventSync: true, latency: 20);
        IWaveProvider dummyProvider = new BufferedWaveProvider(new WaveFormat(16000, 16, 1));
        testOut.Init(dummyProvider);
        AppLogger.Info($"VB-CABLE audit result: Ready (WASAPI test open succeeded, CableOutput={outputStatus}, MixFormat: {DescribeMixFormat(mixFormat)})", "VirtualAudioAuditor");
        return DriverReadinessStatus.Ready;
    }

    private static bool IsCableAdapter(string adapterName) =>
        adapterName.Equals("VB-Audio Virtual Cable", StringComparison.OrdinalIgnoreCase);

    private static List<CableEndpoint> ReadCableEndpoints(MMDeviceEnumerator enumerator, DataFlow flow, HashSet<string> enumeratedIds)
    {
        var result = new List<CableEndpoint>();
        foreach (var device in enumerator.EnumerateAudioEndPoints(flow, DeviceState.All))
        {
            using (device)
            {
                try
                {
                    string id = device.ID;
                    enumeratedIds.Add(id);
                    if (!EndpointProperties.TryGetValue(id, out var metadata))
                    {
                        metadata = ReadEndpointMetadata(device);
                        EndpointProperties[id] = metadata;
                    }
                    if (IsCableAdapter(metadata.AdapterName))
                        result.Add(new(id, metadata.AdapterName, metadata.ContainerId, device.State, metadata.FriendlyName));
                }
                catch (COMException) { }
            }
        }
        return result;
    }

    private static EndpointMetadata ReadEndpointMetadata(MMDevice device)
    {
        string adapter = device.DeviceFriendlyName;
        if (!IsCableAdapter(adapter)) return new EndpointMetadata(adapter, string.Empty, null);

        string friendlyName = device.FriendlyName;
        Guid? containerId = null;
        try
        {
            var properties = device.Properties;
            if (properties.Contains(ContainerIdKey) &&
                Guid.TryParse(properties[ContainerIdKey].Value?.ToString(), out Guid id) && id != Guid.Empty)
                containerId = id;
        }
        catch (Exception ex) when (ex is COMException or NotSupportedException or NotImplementedException)
        {
            AppLogger.Debug($"Audio endpoint does not provide a container ID: {ex.Message}", "VirtualAudioAuditor");
        }
        return new EndpointMetadata(adapter, friendlyName, containerId);
    }

    private static bool HasEndpointName(CableEndpoint endpoint, string name) =>
        endpoint.FriendlyName.Equals(name, StringComparison.OrdinalIgnoreCase) ||
        endpoint.FriendlyName.StartsWith(name + " (", StringComparison.OrdinalIgnoreCase);

    private static CableEndpoint[] GetCableRenderCandidates(IReadOnlyList<CableEndpoint> renders)
    {
        // Pack 46 exposes a second render on the same adapter. Prefer a known
        // CABLE Input within its container, even if the auxiliary was renamed.
        // With no known primary, keep renamed candidates subject to the usual uniqueness checks.
        return renders
            .Where(endpoint => IsCableAdapter(endpoint.AdapterName) && !HasEndpointName(endpoint, "CABLE In 16ch"))
            .GroupBy(endpoint => endpoint.ContainerId)
            .SelectMany(group => group.Key.HasValue && group.Any(endpoint => HasEndpointName(endpoint, "CABLE Input"))
                ? group.Where(endpoint => HasEndpointName(endpoint, "CABLE Input"))
                : group)
            .ToArray();
    }

    internal static (CableEndpoint? Input, CableEndpoint? Output) SelectCableEndpoints(
        IReadOnlyList<CableEndpoint> renders, IReadOnlyList<CableEndpoint> captures)
    {
        var allInputs = GetCableRenderCandidates(renders);
        var allOutputs = captures.Where(endpoint => IsCableAdapter(endpoint.AdapterName)).ToArray();
        var candidates = new List<(CableEndpoint Input, CableEndpoint? Output)>();
        foreach (var input in allInputs.Where(endpoint => endpoint.State == DeviceState.Active))
        {
            CableEndpoint? output = null;
            if (input.ContainerId is { } containerId &&
                allInputs.Count(endpoint => endpoint.ContainerId == containerId) == 1)
            {
                var matches = allOutputs.Where(endpoint => endpoint.ContainerId == containerId).ToArray();
                if (matches.Length == 1) output = matches[0];
            }

            // Some releases of the driver lack container metadata. The adapter
            // identifies a pair only when both directions are unambiguous.
            if (output == null && allInputs.Length == 1 && allOutputs.Length == 1 &&
                (input.ContainerId == null || allOutputs[0].ContainerId == null))
            {
                output = allOutputs[0];
            }
            candidates.Add((input, output));
        }

        return candidates.Count == 0 ? (null, null) : candidates
            .OrderByDescending(candidate => candidate.Output?.State == DeviceState.Active)
            .ThenByDescending(candidate => candidate.Output?.State == DeviceState.Disabled)
            .ThenBy(candidate => candidate.Input.Id, StringComparer.Ordinal)
            .First();
    }

    internal static (MMDevice? Input, MMDevice? Output) GetActiveCableEndpoints()
    {
        var resolution = ResolveEndpointsAsync().GetAwaiter().GetResult();
        if (resolution.Input is not { } render || resolution.Output is not { State: DeviceState.Active } capture)
            return (null, null);

        MMDevice? input = null;
        MMDevice? output = null;
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            input = enumerator.GetDevice(render.Id);
            output = enumerator.GetDevice(capture.Id);
            if (input.State == DeviceState.Active && output.State == DeviceState.Active &&
                resolution.Version == Volatile.Read(ref _endpointVersion))
                return (input, output);
        }
        catch (Exception ex)
        {
            AppLogger.Debug($"Could not open the VB-CABLE endpoint pair: {ex.Message}", "VirtualAudioAuditor");
        }

        output?.Dispose();
        input?.Dispose();
        if (resolution.Version == Volatile.Read(ref _endpointVersion)) InvalidateEndpoints();
        return (null, null);
    }

    public static MMDevice? GetCableInputDevice()
    {
        var (input, output) = GetActiveCableEndpoints();
        output?.Dispose();
        return input;
    }
}

/// <summary>
/// Holds output in silence until enough PCM bytes accumulate (~50ms) so WASAPI shared-mode
/// playback starts with a jitter cushion instead of underrunning on initial BLE intervals.
/// </summary>
internal sealed class PreRollWaveProvider : IWaveProvider
{
    private readonly BufferedWaveProvider _inner;
    private readonly int _preRollBytes;
    private readonly object _gateLock = new();
    private bool _released;
    private bool _dispatchAllowed;

    public PreRollWaveProvider(BufferedWaveProvider inner, int preRollBytes = 1600, bool dispatchAllowed = true)
    {
        _inner = inner;
        _preRollBytes = Math.Max(0, preRollBytes);
        _released = _preRollBytes == 0;
        _dispatchAllowed = dispatchAllowed;
    }

    public WaveFormat WaveFormat => _inner.WaveFormat;

    public bool IsReleased
    {
        get { lock (_gateLock) return _released; }
    }

    public void AllowDispatch()
    {
        lock (_gateLock) _dispatchAllowed = true;
    }

    public void ReleasePreRoll()
    {
        lock (_gateLock) _released = true;
    }

    public void Reset(bool dispatchAllowed = true)
    {
        lock (_gateLock)
        {
            _dispatchAllowed = dispatchAllowed;
            _inner.ClearBuffer();
            _released = _preRollBytes == 0;
        }
    }

    public int Read(byte[] buffer, int offset, int count)
    {
        bool allowRead;
        lock (_gateLock)
        {
            if (!_released && _inner.BufferedBytes >= _preRollBytes)
            {
                _released = true;
            }
            allowRead = _dispatchAllowed && _released;
        }

        if (!allowRead)
        {
            Array.Clear(buffer, offset, count);
            return count;
        }

        return _inner.Read(buffer, offset, count);
    }
}

public sealed class WasapiAudioPlayer : IDisposable
{
    private const int DefaultPreRollBytes = 1600; // 50ms at 16kHz 16-bit mono (32,000 bytes/sec)
    private const int MaxRecoveryAttempts = 2;

    private WasapiOut? _wasapiOut;
    private MMDevice? _ownedDevice;
    private Timer? _muteGuard;
    private bool _reportedSessionUnmute;
    private bool _reportedMuteGuardFailure;
    private BufferedWaveProvider? _waveProvider;
    private PreRollWaveProvider? _preRollProvider;
    private readonly WaveFormat _format = new(16000, 16, 1);
    private byte[] _sampleByteBuffer = new byte[4096];
    private readonly object _lock = new();
    private volatile bool _stopRequested;
    private volatile bool _disposed;
    private int _recoveryAttempts;
    private long _playbackGeneration;
    private bool _dispatchAllowed = true;
    internal long PlaybackGeneration => Volatile.Read(ref _playbackGeneration);

    internal Func<MMDevice?> ResolveDeviceForTest { get; set; } = VirtualAudioAuditor.GetCableInputDevice;

    public event Action<long, string>? PlaybackRecoveryFailed;

    public bool IsActive
    {
        get
        {
            lock (_lock)
            {
                return _wasapiOut != null && _wasapiOut.PlaybackState == PlaybackState.Playing;
            }
        }
    }

    public bool Start(MMDevice? device = null, bool waitForShortcut = false)
    {
        return StartInternal(device, resetRecoveryCount: true, waitForShortcut);
    }

    internal void AllowDispatch(long generation)
    {
        lock (_lock)
        {
            if (generation != PlaybackGeneration || _stopRequested || _disposed) return;
            _dispatchAllowed = true;
            _preRollProvider?.AllowDispatch();
        }
    }

    private bool StartInternal(MMDevice? device, bool resetRecoveryCount, bool waitForShortcut = false)
    {
        lock (_lock)
        {
            if (_disposed) return false;
            if (resetRecoveryCount)
            {
                Interlocked.Increment(ref _playbackGeneration);
                _stopRequested = false;
                _dispatchAllowed = !waitForShortcut;
                _recoveryAttempts = 0;
            }
            else if (_stopRequested)
            {
                return false;
            }

            bool ownsDevice = device == null;
            device ??= ResolveDeviceForTest();
            if (device == null)
            {
                AppLogger.Warn("WasapiAudioPlayer.Start failed: active VB-CABLE playback and recording pair not found", "WasapiAudioPlayer");
                CleanupStreamLocked();
                return false;
            }

            if (_wasapiOut != null && _waveProvider != null && _wasapiOut.PlaybackState == PlaybackState.Playing)
            {
                if (ownsDevice) device.Dispose();
                _preRollProvider?.Reset(_dispatchAllowed);
                return true;
            }

            CleanupStreamLocked();
            if (ownsDevice) _ownedDevice = device;

            WaveFormat? mixFormat = null;
            try { mixFormat = device.AudioClient.MixFormat; } catch { }

            try
            {
                var wasapiOut = new WasapiOut(device, AudioClientShareMode.Shared, useEventSync: true, latency: 20);
                var waveProvider = new BufferedWaveProvider(_format)
                {
                    // Keep extra headroom for focus and shortcut dispatch. The read
                    // provider still releases playback at its usual pre-roll threshold.
                    BufferDuration = TimeSpan.FromMilliseconds(_dispatchAllowed ? 500 : 750),
                    DiscardOnBufferOverflow = true
                };
                var preRollProvider = new PreRollWaveProvider(waveProvider, DefaultPreRollBytes, _dispatchAllowed);

                VbCableLoopbackProbe.BeginVoicePlayback();
                _wasapiOut = wasapiOut;
                wasapiOut.PlaybackStopped += OnPlaybackStopped;
                wasapiOut.Init(preRollProvider);
                wasapiOut.Play();

                _waveProvider = waveProvider;
                _preRollProvider = preRollProvider;
                _muteGuard = new Timer(_ => CheckPlaybackSessionMute(wasapiOut, device), null, 0, 50);
                AppLogger.Info($"WasapiAudioPlayer started playback to CABLE Input (Source: 16kHz 16-bit Mono, Native: {VirtualAudioAuditor.DescribeMixFormat(mixFormat)})", "WasapiAudioPlayer");
                return true;
            }
            catch (Exception ex)
            {
                AppLogger.Error($"WasapiAudioPlayer failed to initialize WASAPI stream (HResult=0x{ex.HResult:X8}, MixFormat={VirtualAudioAuditor.DescribeMixFormat(mixFormat)})", ex, "WasapiAudioPlayer");
                CleanupStreamLocked();
                return false;
            }
        }
    }

    private void CheckPlaybackSessionMute(WasapiOut playback, MMDevice device)
    {
        lock (_lock)
        {
            if (_stopRequested || _disposed || !ReferenceEquals(playback, _wasapiOut) ||
                playback.PlaybackState != PlaybackState.Playing)
            {
                return;
            }

            try
            {
                // WasapiOut uses the process-specific default session on this render endpoint.
                var volume = device.AudioSessionManager.SimpleAudioVolume;
                if (!volume.Mute) return;
                volume.Mute = false;
                if (!_reportedSessionUnmute)
                {
                    _reportedSessionUnmute = true;
                    AppLogger.Info("Unmuted Remote Buddy's CABLE Input playback session", "WasapiAudioPlayer");
                }
            }
            catch (Exception ex)
            {
                if (!_reportedMuteGuardFailure)
                {
                    _reportedMuteGuardFailure = true;
                    AppLogger.Debug($"CABLE Input session mute check failed (HResult=0x{ex.HResult:X8}): {ex.Message}", "WasapiAudioPlayer");
                }
            }
        }
    }

    private void OnPlaybackStopped(object? sender, StoppedEventArgs e)
    {
        if (_stopRequested || _disposed) return;

        bool shouldRecover;
        long generation;
        lock (_lock)
        {
            if (_stopRequested || _disposed || !ReferenceEquals(sender, _wasapiOut)) return;
            generation = PlaybackGeneration;
            if (_recoveryAttempts >= MaxRecoveryAttempts)
            {
                shouldRecover = false;
            }
            else
            {
                _recoveryAttempts++;
                shouldRecover = true;
            }
        }

        if (e.Exception != null)
        {
            AppLogger.Warn($"WASAPI playback stopped unexpectedly (HResult=0x{e.Exception.HResult:X8}): {e.Exception.Message}", "WasapiAudioPlayer");
        }
        else
        {
            AppLogger.Warn("WASAPI playback stopped unexpectedly without exception", "WasapiAudioPlayer");
        }

        // Recover off the playback callback thread to avoid Dispose() self-join deadlocks.
        _ = Task.Run(() => RunRecoveryAttempt(generation, sender, shouldRecover));
    }

    internal void RunRecoveryAttempt(long generation, object? stoppedPlayback, bool shouldRecover = true)
    {
        string reason;
        lock (_lock)
        {
            if (_disposed || _stopRequested || generation != PlaybackGeneration ||
                !ReferenceEquals(stoppedPlayback, _wasapiOut)) return;

            if (shouldRecover)
            {
                VirtualAudioAuditor.ResetDeviceCache();
                AppLogger.Info("Attempting automatic WASAPI stream recovery...", "WasapiAudioPlayer");
                if (StartInternal(device: null, resetRecoveryCount: false)) return;
                reason = AppLocalization.Get("Platform_Audio_AutoRecoverFailed");
            }
            else
            {
                reason = AppLocalization.Get("Platform_Audio_RetriesExhausted");
            }
        }

        // The caller also validates the generation against its current voice session.
        if (!_disposed && !_stopRequested && generation == PlaybackGeneration)
            PlaybackRecoveryFailed?.Invoke(generation, reason);
    }

    internal bool TryWriteSamples(long generation, ReadOnlySpan<short> samples)
    {
        lock (_lock)
        {
            if (generation != PlaybackGeneration || _disposed) return false;
            if (samples.IsEmpty || _waveProvider == null) return true;

            int byteCount = samples.Length * 2;
            if (_sampleByteBuffer.Length < byteCount)
            {
                Array.Resize(ref _sampleByteBuffer, Math.Max(byteCount, _sampleByteBuffer.Length * 2));
            }

            MemoryMarshal.AsBytes(samples).CopyTo(_sampleByteBuffer);
            _waveProvider.AddSamples(_sampleByteBuffer, 0, byteCount);
            return true;
        }
    }

    public Task DrainAsync(int maxTimeoutMs = 450, CancellationToken ct = default) =>
        DrainAsync(PlaybackGeneration, maxTimeoutMs, ct);

    internal async Task DrainAsync(long generation, int maxTimeoutMs, CancellationToken ct)
    {
        lock (_lock)
        {
            if (generation != PlaybackGeneration || ct.IsCancellationRequested || !_dispatchAllowed) return;
            _preRollProvider?.ReleasePreRoll();
        }

        int timeoutMs = Math.Max(maxTimeoutMs, 20);
        var sw = Stopwatch.StartNew();

        while (sw.ElapsedMilliseconds < timeoutMs && !ct.IsCancellationRequested)
        {
            int bytesLeft;
            bool playing;
            lock (_lock)
            {
                if (generation != PlaybackGeneration) return;
                playing = _wasapiOut != null && _wasapiOut.PlaybackState == PlaybackState.Playing;
                bytesLeft = _waveProvider?.BufferedBytes ?? 0;
            }

            if (!playing) return;
            if (bytesLeft == 0) break;

            int remaining = timeoutMs - (int)sw.ElapsedMilliseconds;
            if (remaining <= 0) break;

            try
            {
                await Task.Delay(Math.Min(12, remaining), ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }

        bool stillPlaying;
        lock (_lock)
        {
            stillPlaying = generation == PlaybackGeneration &&
                _wasapiOut != null && _wasapiOut.PlaybackState == PlaybackState.Playing;
        }
        if (stillPlaying && !ct.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(45, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { }
        }
    }

    public void Stop() => StopInternal(resetRecoveryCount: true);

    private void StopInternal(bool resetRecoveryCount)
    {
        _stopRequested = true;
        lock (_lock)
        {
            Interlocked.Increment(ref _playbackGeneration);
            _stopRequested = true;
            if (resetRecoveryCount)
            {
                _recoveryAttempts = 0;
            }
            CleanupStreamLocked();
        }
    }

    private void CleanupStreamLocked()
    {
        _muteGuard?.Dispose();
        _muteGuard = null;
        _reportedSessionUnmute = false;
        _reportedMuteGuardFailure = false;
        if (_wasapiOut != null)
        {
            var playback = _wasapiOut;
            _wasapiOut = null;
            playback.PlaybackStopped -= OnPlaybackStopped;
            try { playback.Stop(); }
            catch { }
            try { playback.Dispose(); }
            finally { VbCableLoopbackProbe.EndVoicePlayback(); }
        }
        _ownedDevice?.Dispose();
        _ownedDevice = null;
        _waveProvider = null;
        _preRollProvider = null;
    }

    public void Dispose()
    {
        _disposed = true;
        Stop();
    }
}
