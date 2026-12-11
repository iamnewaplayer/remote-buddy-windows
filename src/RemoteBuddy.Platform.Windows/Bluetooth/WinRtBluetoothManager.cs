// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.Buffers;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Channels;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.Advertisement;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Windows.Foundation;
using Windows.Security.Cryptography;
using RemoteBuddy.Core.Audio;
using RemoteBuddy.Core.Bluetooth;
using RemoteBuddy.Core.Diagnostics;
using RemoteBuddy.Core.Localization;
using RemoteBuddy.Core.Models;
using RemoteBuddy.Core.Protocols;
using RemoteBuddy.Core.Remotes;
using RemoteBuddy.Platform.Windows.Audio;

namespace RemoteBuddy.Platform.Windows.Bluetooth;

public sealed class WinRtBluetoothManager : IBluetoothManager
{
    private enum AudioWorkKind { Audio, Sync, Flush }

    private readonly record struct CanceledVoiceOpen(int ConnectionGeneration, int SessionGeneration, byte? SessionId, long ExpiresAtMs);

    private readonly record struct AudioWorkItem(
        AudioWorkKind Kind,
        int AudioGeneration,
        long PlaybackGeneration,
        byte[]? PooledBuffer,
        int Length,
        int FrameSize,
        float Gain,
        short Predictor,
        byte StepIndex,
        ushort FrameNumber,
        bool PrecededByDrop,
        TaskCompletionSource<bool>? Completion);

    private static readonly TimeSpan VoiceHandshakeTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan DeviceLookupTimeout = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan EtwLayoutTimeout = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan MicOpenWriteTimeout = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan AudioStartWaitTimeout = TimeSpan.FromMilliseconds(2500);
    private static readonly TimeSpan MicCloseWriteTimeout = TimeSpan.FromMilliseconds(1500);
    private const long NoAudioPacketTimeoutMs = 4000;

    private static readonly Guid DeviceInformationServiceUuid = new("0000180A-0000-1000-8000-00805F9B34FB");
    private static readonly Guid ModelNumberUuid = new("00002A24-0000-1000-8000-00805F9B34FB");
    private static readonly Guid FirmwareRevisionUuid = new("00002A26-0000-1000-8000-00805F9B34FB");
    private static readonly Guid HardwareRevisionUuid = new("00002A27-0000-1000-8000-00805F9B34FB");
    private static readonly Guid SoftwareRevisionUuid = new("00002A28-0000-1000-8000-00805F9B34FB");
    private static readonly Guid ManufacturerNameUuid = new("00002A29-0000-1000-8000-00805F9B34FB");
    private static readonly Guid PnpIdUuid = new("00002A50-0000-1000-8000-00805F9B34FB");
    private static readonly Guid HidServiceUuid = new("00001812-0000-1000-8000-00805F9B34FB");
    private static readonly Guid BatteryServiceUuid = new("0000180F-0000-1000-8000-00805F9B34FB");
    private static readonly Guid BatteryLevelUuid = new("00002A19-0000-1000-8000-00805F9B34FB");

    private readonly BluetoothLEAdvertisementWatcher _watcher;
    private BluetoothLEDevice? _connectedDevice;
    private GattDeviceService? _gattService;
    private GattCharacteristic? _txCharacteristic;
    private GattCharacteristic? _audioCharacteristic;
    private GattCharacteristic? _controlCharacteristic;
    private GattDeviceService? _batteryService;
    private GattCharacteristic? _batteryCharacteristic;
    private TypedEventHandler<GattCharacteristic, GattValueChangedEventArgs>? _batteryLevelChangedHandler;
    private int _batteryLevel = -1;
    private GattDeviceService? _vendorTvControlService;
    private GattCharacteristic? _vendorTvControlCharacteristic;
    private TypedEventHandler<GattCharacteristic, GattValueChangedEventArgs>? _vendorTvControlChangedHandler;
    private bool _vendorTvControlSubscriptionAttempted;

    private readonly ImaAdpcmDecoder _decoder = new();
    private readonly WasapiAudioPlayer _audioPlayer = new();
    private readonly object _audioPlayerGate = new();
    private long _audioPlayerEpoch;
    private readonly ATVVFrameAccumulator _frameAccumulator = new();
    private readonly object _audioLock = new();
    private readonly PcmPostprocessor _postprocessor = new();
    private short[] _decodedBuffer = new short[1024];
    private short[] _upsampleBuffer = new short[2048];
    private readonly Channel<AudioWorkItem> _audioChannel = Channel.CreateBounded<AudioWorkItem>(
        new BoundedChannelOptions(256)
        {
            SingleReader = true,
            SingleWriter = false,
            FullMode = BoundedChannelFullMode.Wait
        });
    private int _droppedAudioFrames;
    private readonly object _audioQueueLock = new();
    private int _pendingAudioGapGen = -1;
    private readonly Task _audioWorkerTask;

    private byte? _currentSessionId;
    private byte? _lastEndedSessionId;
    private long _lastEndedSessionTimeMs;
    private int _frameSize = 120;
    private ATVVCapabilities? _capabilities;
    private volatile BluetoothSessionState _sessionState = BluetoothSessionState.Idle;
    private CanceledVoiceOpen? _canceledVoiceOpen;
    private bool _voiceSessionStartedEmitted = false;
    private bool _audioStopReceived = false;
    private int _connectionGeneration = 0;
    private int _sessionGeneration = 0;
    private int _audioGeneration = 0;
    private int _decoderAudioGeneration = -1;
    private volatile bool _lowNibbleFirst;
    private int _activeOpeningOperationId = 0;
    private long _deviceAddress = 0;
    private long _lastAudioPacketTimeMs = 0;
    private long _sessionStartedTimeMs = 0;
    private int _disposed = 0;
    private CancellationTokenSource? _connectionCts;
    private TaskCompletionSource<ATVVCapabilities?>? _capabilitiesTcs;
    private TaskCompletionSource<bool>? _audioStartTcs;
    private TaskCompletionSource<bool>? _audioStopTcs;
    private System.Threading.Timer? _keepaliveTimer;
    private System.Threading.Timer? _sessionWatchdogTimer;
    private readonly G9N9NSmartToggleSession _smartToggle = new();
    private System.Threading.Timer? _smartToggleReopenDelayTimer;
    private System.Threading.Timer? _smartToggleReopenTimer;
    private long? _lastVoiceStopAtMs;
    private System.Threading.Timer? _microphoneOpenFallbackTimer;
    private long? _hostMicrophoneOpenSentAtMs;
    private bool _hostMicrophoneOpenUsedCaptureMode;
    private bool _hostMicrophoneOpenCanceled;
    private bool _prefersCaptureModeMicrophoneOpen;
    private bool _hostOpenedStream;
    public G9N9NVoiceButtonMode VoiceButtonMode { get; set; } = G9N9NVoiceButtonMode.SmartToggle;
    private readonly object _stateLock = new();
    private readonly Queue<Action> _voiceNotifications = new();
    private bool _publishingVoiceNotifications;

    public event Action<RemoteDevice>? DeviceDiscovered;
    public event Action<ulong, bool, string>? ConnectionStatusChanged;
    public event Action<ulong>? ConnectedDeviceInformationChanged;
    public event Action<ulong, float>? AudioLevelChanged;
    public event Action<ulong>? VoiceSessionStarted;
    public event Action<ulong>? VoiceSessionEnded;
    public event Action<ulong>? VoiceButtonPressed;
    public event Action<ulong, string>? AudioOutputFailed;
    public event Action<ulong, RemoteButton, bool>? GattButtonEvent;

    private ulong CurrentEventAddress => _connectedDevice?.BluetoothAddress ?? (ulong)Volatile.Read(ref _deviceAddress);

    public bool IsScanning => _watcher.Status == BluetoothLEAdvertisementWatcherStatus.Started;
    public bool IsConnected => _connectedDevice != null && _connectedDevice.ConnectionStatus == BluetoothConnectionStatus.Connected;
    public bool IsReady { get; private set; }
    public bool IsStreaming => _sessionState == BluetoothSessionState.Streaming;

    public Action? CaptureVoiceAudioRelease(ulong address)
    {
        if (!IsStreaming || (address != 0 && address != CurrentEventAddress)) return null;
        long generation = _audioPlayer.PlaybackGeneration;
        return () => _audioPlayer.AllowDispatch(generation);
    }
    public float CurrentGain { get; set; } = RemoteDevice.DefaultMicrophoneGain;
    public BluetoothSessionState SessionState => _sessionState;
    internal string? ConnectedDeviceNameOverride { get; set; }
    public string ConnectedDeviceName => ConnectedDeviceNameOverride ?? _connectedDevice?.Name ?? string.Empty;
    public ulong ConnectedDeviceAddress => _connectedDevice?.BluetoothAddress ?? 0;
    public Guid? ConnectedDeviceContainerId { get; private set; }
    public RemoteDeviceInformation? ConnectedDeviceInformation { get; private set; }
    public EtwAttributeFilter ConnectedEtwAttributeFilter { get; private set; }

    public event Action<ulong>? BatteryLevelChanged;

    public int GetBatteryLevel(ulong address)
    {
        lock (_stateLock)
        {
            if (address == 0 || _connectedDevice == null || _connectedDevice.BluetoothAddress != address) return -1;
            return _batteryLevel;
        }
    }

    internal async Task<bool> ProbeButtonSourceAsync(Guid marker)
    {
        BluetoothLEDevice? device;
        int capturedConnGen;
        CancellationToken connToken;
        lock (_stateLock)
        {
            device = _connectedDevice;
            capturedConnGen = _connectionGeneration;
            connToken = _connectionCts?.Token ?? CancellationToken.None;
        }
        if (device == null) return false;

        bool IsStillCurrent()
        {
            lock (_stateLock)
            {
                return capturedConnGen == _connectionGeneration && ReferenceEquals(_connectedDevice, device);
            }
        }

        try
        {
            // Give ETW trace session 150ms to attach to driver buffers
            await Task.Delay(150, connToken).ConfigureAwait(false);
            if (!IsStillCurrent()) return false;

            AppLogger.Info($"ETW GATT probe submitted: addr=0x{device.BluetoothAddress:X12}, attempt=1, cache=Uncached", "BluetoothManager");
            var result = await device.GetGattServicesForUuidAsync(marker, BluetoothCacheMode.Uncached).AsTask().ConfigureAwait(false);
            AppLogger.Info($"ETW GATT probe completed: addr=0x{device.BluetoothAddress:X12}, attempt=1, status={result.Status}, services={result.Services.Count}, protocolError={result.ProtocolError}", "BluetoothManager");
            foreach (var service in result.Services) service.Dispose();
            if (result.Status == GattCommunicationStatus.Success) return true;

            await Task.Delay(250, connToken).ConfigureAwait(false);
            if (!IsStillCurrent()) return false;

            AppLogger.Info($"ETW GATT probe submitted: addr=0x{device.BluetoothAddress:X12}, attempt=2, cache=Uncached", "BluetoothManager");
            var retryResult = await device.GetGattServicesForUuidAsync(marker, BluetoothCacheMode.Uncached).AsTask().ConfigureAwait(false);
            AppLogger.Info($"ETW GATT probe completed: addr=0x{device.BluetoothAddress:X12}, attempt=2, status={retryResult.Status}, services={retryResult.Services.Count}, protocolError={retryResult.ProtocolError}", "BluetoothManager");
            foreach (var service in retryResult.Services) service.Dispose();
            return retryResult.Status == GattCommunicationStatus.Success;
        }
        catch (OperationCanceledException)
        {
            AppLogger.Debug("Chromecast button source query cancelled on disconnect", "BluetoothManager");
        }
        catch (ObjectDisposedException)
        {
            AppLogger.Debug("Chromecast button source query skipped on disposed device", "BluetoothManager");
        }
        catch (Exception ex) when (!IsStillCurrent())
        {
            AppLogger.Debug($"Chromecast button source query stopped after disconnect: {ex.Message}", "BluetoothManager");
        }
        catch (Exception ex)
        {
            AppLogger.Info($"Chromecast button source query failed: {ex.Message}", "BluetoothManager");
        }

        return false;
    }

    public void StartScan() => StartScanning();
    public void StopScan() => StopScanning();

    private readonly VoiceSessionArbiter? _voiceArbiter;
    private readonly Func<int>? _getVoiceAutoStopMinutes;

    public WinRtBluetoothManager() : this(null) { }

    internal WinRtBluetoothManager(VoiceSessionArbiter? voiceArbiter, Func<int>? getVoiceAutoStopMinutes = null)
    {
        _voiceArbiter = voiceArbiter;
        _getVoiceAutoStopMinutes = getVoiceAutoStopMinutes;
        _audioPlayer.PlaybackRecoveryFailed += OnAudioPlayerRecoveryFailed;
        _audioWorkerTask = Task.Run(ProcessAudioChannelAsync);
        _watcher = new BluetoothLEAdvertisementWatcher
        {
            ScanningMode = BluetoothLEScanningMode.Active
        };
        _watcher.Received += OnAdvertisementReceived;
    }

    private void OnAudioPlayerRecoveryFailed(long playbackGeneration, string reason)
    {
        int connection;
        int session;
        ulong address;
        lock (_stateLock)
        {
            if (Volatile.Read(ref _disposed) != 0 || playbackGeneration != _audioPlayer.PlaybackGeneration ||
                _sessionState is not (BluetoothSessionState.Opening or BluetoothSessionState.Streaming)) return;

            connection = _connectionGeneration;
            session = _sessionGeneration;
            address = CurrentEventAddress;
        }

        AppLogger.Error($"WASAPI playback recovery failed: {reason}", component: "BluetoothManager");
        try
        {
            if (playbackGeneration == _audioPlayer.PlaybackGeneration)
                AudioOutputFailed?.Invoke(address, reason);
        }
        finally
        {
            _ = StopVoiceSessionAsync(connection, session);
        }
    }

    public void StartScanning()
    {
        try
        {
            AppLogger.Info("Starting Bluetooth LE advertisement scan...", "BluetoothManager");
            _watcher.Start();
        }
        catch (Exception ex)
        {
            AppLogger.Error("Failed to start Bluetooth LE scan", ex, "BluetoothManager");
        }
    }

    public async Task DiscoverPairedRemotesAsync()
    {
        try
        {
            var devices = await global::Windows.Devices.Enumeration.DeviceInformation.FindAllAsync(
                BluetoothLEDevice.GetDeviceSelectorFromPairingState(true));
            foreach (var info in devices)
            {
                if (!RemoteCatalog.IsCandidateBluetoothName(info.Name)) continue;
                using var device = await BluetoothLEDevice.FromIdAsync(info.Id);
                if (device == null) continue;
                AppLogger.Info($"Found paired remote: '{info.Name}' (0x{device.BluetoothAddress:X12}), OS status={device.ConnectionStatus}", "BluetoothManager");
                var modelType = RemoteCatalog.DetectModelTypeByName(info.Name);
                DeviceDiscovered?.Invoke(new RemoteDevice
                {
                    Id = device.BluetoothAddress.ToString("X"),
                    BluetoothAddress = device.BluetoothAddress,
                    Name = info.Name,
                    ModelType = modelType,
                    Mappings = RemoteDevice.CreateDefaultMappings(modelType)
                });
            }
        }
        catch (Exception ex)
        {
            AppLogger.Error("Failed to enumerate paired remotes", ex, "BluetoothManager");
        }
    }

    public void StopScanning()
    {
        try
        {
            AppLogger.Info("Stopping Bluetooth LE advertisement scan...", "BluetoothManager");
            _watcher.Stop();
        }
        catch (Exception ex)
        {
            AppLogger.Error("Failed to stop Bluetooth LE scan", ex, "BluetoothManager");
        }
    }

    private void OnAdvertisementReceived(BluetoothLEAdvertisementWatcher sender, BluetoothLEAdvertisementReceivedEventArgs args)
    {
        string name = args.Advertisement.LocalName;
        if (string.IsNullOrWhiteSpace(name)) return;

        if (RemoteCatalog.IsCandidateBluetoothName(name))
        {
            AppLogger.Info($"Discovered candidate remote: '{name}' (Address: 0x{args.BluetoothAddress:X12}, RSSI: {args.RawSignalStrengthInDBm} dBm)", "BluetoothManager");
            var modelType = RemoteCatalog.DetectModelTypeByName(name);
            var device = new RemoteDevice
            {
                Id = args.BluetoothAddress.ToString("X"),
                BluetoothAddress = args.BluetoothAddress,
                Name = name,
                ModelType = modelType,
                Mappings = RemoteDevice.CreateDefaultMappings(modelType),
                IsConnected = false
            };
            DeviceDiscovered?.Invoke(device);
        }
    }

    public Task<bool> ConnectAsync(ulong bluetoothAddress) => ConnectAsync(bluetoothAddress, VoiceHandshakeTimeout,
        token => AwaitWinRtOperationAsync(() => BluetoothLEDevice.FromBluetoothAddressAsync(bluetoothAddress),
            token, lateDevice => lateDevice?.Dispose()));

    internal async Task<bool> ConnectAsync(ulong bluetoothAddress, TimeSpan handshakeTimeout,
        Func<CancellationToken, Task<BluetoothLEDevice>> acquireDevice)
    {
        AppLogger.Info($"ConnectAsync initiated for BluetoothAddress: 0x{bluetoothAddress:X12}", "BluetoothManager");
        Disconnect();

        int targetConnGen;
        CancellationToken connToken;
        lock (_stateLock)
        {
            targetConnGen = ++_connectionGeneration;
            _activeOpeningOperationId++;
            _capabilities = null;
            _prefersCaptureModeMicrophoneOpen = false;
            _hostOpenedStream = false;
            ClearHostMicrophoneOpenRequestLocked();
            _connectionCts?.Dispose();
            _connectionCts = new CancellationTokenSource();
            connToken = _connectionCts.Token;
            Volatile.Write(ref _deviceAddress, (long)bluetoothAddress);
        }

        void CleanupAttempt() => Disconnect(string.Empty, expectedConnectionGeneration: targetConnGen);

        using var handshakeDeadline = CancellationTokenSource.CreateLinkedTokenSource(connToken);
        handshakeDeadline.CancelAfter(handshakeTimeout);
        CancellationToken handshakeToken = handshakeDeadline.Token;
        GattDeviceService? unownedAtvvService = null;
        try
        {
            var device = await acquireDevice(handshakeToken).ConfigureAwait(false);
            lock (_stateLock)
            {
                if (targetConnGen != _connectionGeneration)
                {
                    device?.Dispose();
                    return false;
                }

                if (device == null)
                {
                    AppLogger.Error($"BluetoothLEDevice.FromBluetoothAddressAsync returned null for 0x{bluetoothAddress:X12}", component: "BluetoothManager");
                    CleanupAttempt();
                    ConnectionStatusChanged?.Invoke(bluetoothAddress, false, AppLocalization.Get("Platform_Ble_DeviceNotFound"));
                    return false;
                }

                _connectedDevice = device;
                _connectedDevice.ConnectionStatusChanged += OnDeviceConnectionStatusChanged;
            }

            AppLogger.Info($"Device object obtained: '{device.Name}' ({device.DeviceId}), status: {device.ConnectionStatus}", "BluetoothManager");

            // Discover Service
            var servicesResult = await AwaitWinRtOperationAsync(() => device.GetGattServicesForUuidAsync(ATVVProtocol.ServiceUuid),
                handshakeToken, DisposeServices).ConfigureAwait(false);
            if (servicesResult.Status != GattCommunicationStatus.Success || servicesResult.Services.Count == 0)
            {
                bool stale;
                lock (_stateLock) stale = targetConnGen != _connectionGeneration;
                if (!stale)
                {
                    foreach (var s in servicesResult.Services)
                    {
                        try { s.Dispose(); } catch { }
                    }
                    servicesResult = await AwaitWinRtOperationAsync(
                        () => device.GetGattServicesForUuidAsync(ATVVProtocol.ServiceUuid, BluetoothCacheMode.Uncached),
                        handshakeToken, DisposeServices).ConfigureAwait(false);
                }
            }

            GattDeviceService? service = null;
            lock (_stateLock)
            {
                if (targetConnGen != _connectionGeneration)
                {
                    foreach (var s in servicesResult.Services)
                    {
                        try { s.Dispose(); } catch { }
                    }
                    return false;
                }

                if (servicesResult.Status != GattCommunicationStatus.Success || servicesResult.Services.Count == 0)
                {
                    foreach (var s in servicesResult.Services)
                    {
                        try { s.Dispose(); } catch { }
                    }
                    AppLogger.Error($"Failed to discover ATVV GATT service {ATVVProtocol.ServiceUuid}: Status={servicesResult.Status}, Count={servicesResult.Services.Count}", component: "BluetoothManager");
                    CleanupAttempt();
                    ConnectionStatusChanged?.Invoke(bluetoothAddress, false, AppLocalization.Get("Platform_Ble_NoAtvvService"));
                    return false;
                }

                service = unownedAtvvService = servicesResult.Services[0];
                for (int i = 1; i < servicesResult.Services.Count; i++)
                {
                    try { servicesResult.Services[i].Dispose(); } catch { }
                }
            }

            var charsResult = await AwaitWinRtOperationAsync(service.GetCharacteristicsAsync, handshakeToken).ConfigureAwait(false);
            if (charsResult.Status != GattCommunicationStatus.Success)
            {
                bool stale;
                lock (_stateLock) stale = targetConnGen != _connectionGeneration;
                if (!stale)
                {
                    charsResult = await AwaitWinRtOperationAsync(
                        () => service.GetCharacteristicsAsync(BluetoothCacheMode.Uncached), handshakeToken).ConfigureAwait(false);
                }
            }
            lock (_stateLock)
            {
                if (targetConnGen != _connectionGeneration)
                {
                    return false;
                }

                if (charsResult.Status != GattCommunicationStatus.Success)
                {
                    AppLogger.Error($"Failed to discover ATVV characteristics: Status={charsResult.Status}", component: "BluetoothManager");
                    CleanupAttempt();
                    ConnectionStatusChanged?.Invoke(bluetoothAddress, false, AppLocalization.Get("Platform_Ble_GetCharsFailed"));
                    return false;
                }
            }

            GattCharacteristic? tx = null;
            GattCharacteristic? audio = null;
            GattCharacteristic? control = null;

            foreach (var ch in charsResult.Characteristics)
            {
                if (ch.Uuid == ATVVProtocol.TransmitUuid) tx = ch;
                else if (ch.Uuid == ATVVProtocol.AudioUuid) audio = ch;
                else if (ch.Uuid == ATVVProtocol.ControlUuid) control = ch;
            }

            if (tx == null || audio == null || control == null)
            {
                AppLogger.Error($"Missing required ATVV characteristics: TX={(tx != null)}, Audio={(audio != null)}, Control={(control != null)}", component: "BluetoothManager");
                lock (_stateLock)
                {
                    if (targetConnGen == _connectionGeneration)
                    {
                        CleanupAttempt();
                        ConnectionStatusChanged?.Invoke(bluetoothAddress, false, AppLocalization.Get("Platform_Ble_MissingAtvvChars"));
                    }
                }
                return false;
            }

            var detectedDefinition = RemoteCatalog.Get(RemoteCatalog.DetectModelTypeByName(device.Name));
            bool requiresPnpVersion = detectedDefinition.Capabilities.RequiresPnpVersionReadBeforeVoice;
            var capabilitiesTcs = new TaskCompletionSource<ATVVCapabilities?>(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (_stateLock)
            {
                if (targetConnGen != _connectionGeneration)
                {
                    return false;
                }

                _gattService = service;
                unownedAtvvService = null;
                _txCharacteristic = tx;
                _audioCharacteristic = audio;
                _controlCharacteristic = control;
                _capabilitiesTcs = capabilitiesTcs;
                _lowNibbleFirst = detectedDefinition.Capabilities.UsesLowNibbleFirstAdpcm;

                // Listen before enabling notifications and publish the handlers
                // under the same lock used by disconnect to unregister them.
                audio.ValueChanged += OnAudioValueChanged;
                control.ValueChanged += OnControlValueChanged;
            }

            // Keep the DIS model check before audio setup for low-nibble ADPCM remotes (e.g. Xiaomi ARN9).
            var information = new RemoteDeviceInformation(bluetoothAddress);
            if (!requiresPnpVersion)
            {
                using var modelDeadline = CancellationTokenSource.CreateLinkedTokenSource(handshakeToken);
                modelDeadline.CancelAfter(TimeSpan.FromMilliseconds(750));
                information = await ReadDeviceInformationAsync(device, information, includeHardwareDetails: false,
                    cancellationToken: modelDeadline.Token).ConfigureAwait(false);
                lock (_stateLock)
                {
                    if (targetConnGen != _connectionGeneration) return false;
                    if (RemoteCatalog.RequiresLowNibbleFirstForDisModel(information.ModelNumber))
                    {
                        _lowNibbleFirst = true;
                        AppLogger.Info($"Detected {information.ModelNumber} hardware model via DIS (LowNibbleFirst=true)", "BluetoothManager");
                    }
                }
            }

            if (requiresPnpVersion)
            {
                // Read the protocol-critical version before accepting voice events. Other
                // device details remain asynchronous so they don't delay connection readiness.
                using var versionDeadline = CancellationTokenSource.CreateLinkedTokenSource(handshakeToken);
                versionDeadline.CancelAfter(TimeSpan.FromMilliseconds(750));
                information = await ReadDeviceInformationAsync(device, information, includeHardwareDetails: false,
                    pnpOnly: true, cancellationToken: versionDeadline.Token).ConfigureAwait(false);
                if ((information.PnpId == null || information.ProductVersion == null) &&
                    Input.HidDeviceReader.FindBestDevice(bluetoothAddress) is
                        {
                            VendorId: ushort hidVid,
                            ProductId: ushort hidPid
                        } hid &&
                    RemoteCatalog.RequiresPnpVersionReadForHidIdentity(hidVid, hidPid))
                {
                    information = information with
                    {
                        PnpId = information.PnpId ?? (hidVid, hidPid),
                        ProductVersion = information.ProductVersion ?? (hid.VersionNumber > 0 ? hid.VersionNumber : null)
                    };
                }

                lock (_stateLock)
                {
                    if (targetConnGen != _connectionGeneration) return false;
                    ConnectedDeviceInformation = information;
                }
            }

            // Subscribe notifications
            var audioStatus = await AwaitWinRtOperationAsync(() => audio.WriteClientCharacteristicConfigurationDescriptorAsync(
                GattClientCharacteristicConfigurationDescriptorValue.Notify), handshakeToken).ConfigureAwait(false);
            lock (_stateLock)
            {
                if (targetConnGen != _connectionGeneration)
                {
                    return false;
                }

                if (audioStatus != GattCommunicationStatus.Success)
                {
                    AppLogger.Error($"Failed to subscribe to Audio notifications: Status={audioStatus}", component: "BluetoothManager");
                    CleanupAttempt();
                    ConnectionStatusChanged?.Invoke(bluetoothAddress, false, AppLocalization.Get("Platform_Ble_SubscribeAudioFailed"));
                    return false;
                }
            }

            var controlStatus = await AwaitWinRtOperationAsync(() => control.WriteClientCharacteristicConfigurationDescriptorAsync(
                GattClientCharacteristicConfigurationDescriptorValue.Notify), handshakeToken).ConfigureAwait(false);
            lock (_stateLock)
            {
                if (targetConnGen != _connectionGeneration)
                {
                    return false;
                }

                if (controlStatus != GattCommunicationStatus.Success)
                {
                    AppLogger.Error($"Failed to subscribe to Control notifications: Status={controlStatus}", component: "BluetoothManager");
                    CleanupAttempt();
                    ConnectionStatusChanged?.Invoke(bluetoothAddress, false, AppLocalization.Get("Platform_Ble_SubscribeControlFailed"));
                    return false;
                }
            }

            // Negotiate capabilities before declaring ready, with bounded in-place GET_CAPS retries
            // so a single dropped command during a post-wake GATT race does not tear down the link.
            byte[] getCaps = ATVVProtocol.BuildGetCapabilities();
            GattCommunicationStatus lastWriteStatus = GattCommunicationStatus.Success;
            AppLogger.Info(
                $"ATVV GetCapabilities negotiating... (txProps={tx.CharacteristicProperties}, writeOption={SelectWriteOption(tx.CharacteristicProperties)})",
                "BluetoothManager");

            var negotiation = await BluetoothCapabilitiesRetryPolicy.NegotiateAsync(
                writeGetCapabilitiesAsync: async ct =>
                {
                    lock (_stateLock)
                    {
                        if (targetConnGen != _connectionGeneration) return false;
                    }
                    lastWriteStatus = await WriteCharacteristicWithTimeoutAsync(tx, getCaps, TimeSpan.FromSeconds(3), ct).ConfigureAwait(false);
                    return lastWriteStatus == GattCommunicationStatus.Success;
                },
                capabilitiesTask: capabilitiesTcs.Task,
                onRetryAttempt: (attempt, writeOk) =>
                {
                    AppLogger.Info(
                        $"ATVV GetCapabilities in-place retry attempt={attempt}, writeOk={writeOk}, status={lastWriteStatus}",
                        "BluetoothManager");
                },
                cancellationToken: handshakeToken).ConfigureAwait(false);

            handshakeToken.ThrowIfCancellationRequested();
            ATVVCapabilities? capabilities;
            lock (_stateLock)
            {
                if (targetConnGen != _connectionGeneration)
                {
                    return false;
                }

                if (!negotiation.InitialWriteSucceeded)
                {
                    AppLogger.Error($"Failed to write ATVV GetCapabilities command: Status={lastWriteStatus}", component: "BluetoothManager");
                    CleanupAttempt();
                    ConnectionStatusChanged?.Invoke(bluetoothAddress, false, AppLocalization.Get("Platform_Ble_SendCapsFailed"));
                    return false;
                }

                capabilities = negotiation.Capabilities;
                if (capabilities == null)
                {
                    AppLogger.Warn($"ATVV capabilities negotiation timed out or failed 16kHz validation after {negotiation.RetryAttemptsSent} retries", "BluetoothManager");
                    CleanupAttempt();
                    ConnectionStatusChanged?.Invoke(bluetoothAddress, false, AppLocalization.Get("Platform_Ble_CapsTimeout"));
                    return false;
                }
            }

            // Retrieve ContainerId for device matching
            Guid? foundContainerId = null;
            try
            {
                using var lookupDeadline = CancellationTokenSource.CreateLinkedTokenSource(connToken);
                lookupDeadline.CancelAfter(DeviceLookupTimeout);
                var devInfo = await AwaitWinRtOperationAsync(
                    () => global::Windows.Devices.Enumeration.DeviceInformation.CreateFromIdAsync(
                        device.DeviceId,
                        new[] { "System.Devices.Aep.ContainerId" },
                        global::Windows.Devices.Enumeration.DeviceInformationKind.AssociationEndpoint),
                    lookupDeadline.Token).ConfigureAwait(false);
                if (devInfo != null && devInfo.Properties.TryGetValue("System.Devices.Aep.ContainerId", out object? cObj) && cObj is Guid guidVal && guidVal != Guid.Empty)
                {
                    foundContainerId = guidVal;
                }
            }
            catch { }

            connToken.ThrowIfCancellationRequested();
            if (!foundContainerId.HasValue)
            {
                foundContainerId = Input.RawInputReceiver.GetDeviceContainerId(device.DeviceId);
            }

            EtwAttributeFilter discoveredFilter = default;
            if (detectedDefinition.Capabilities.UsesGoogleEtwCapture)
            {
                using var layoutDeadline = CancellationTokenSource.CreateLinkedTokenSource(connToken);
                layoutDeadline.CancelAfter(EtwLayoutTimeout);
                discoveredFilter = await DiscoverChromecastAttributeFilterAsync(
                    device,
                    service,
                    tx.AttributeHandle,
                    audio.AttributeHandle,
                    control.AttributeHandle,
                    layoutDeadline.Token).ConfigureAwait(false);
            }

            lock (_stateLock)
            {
                if (targetConnGen != _connectionGeneration)
                {
                    // Stale connection attempt superseded while querying ContainerId
                    return false;
                }

                ConnectedDeviceContainerId = foundContainerId;
                if (detectedDefinition.Capabilities.UsesGoogleEtwCapture)
                    ConnectedEtwAttributeFilter = discoveredFilter;
                information = information with { VoiceCapabilities = capabilities };
                ConnectedDeviceInformation = information;
                IsReady = true;
            }

            AppLogger.Info($"Bluetooth remote connected and ready: '{device.Name}', addr=0x{bluetoothAddress:X12}, FrameSize={_frameSize}, ContainerId={ConnectedDeviceContainerId}", "BluetoothManager");
            ConnectionStatusChanged?.Invoke(bluetoothAddress, true, device.Name);
            _ = Task.Run(() => VirtualAudioAuditor.GetCachedStatus());
            _ = LoadRemoteHardwareDetailsAsync(device, targetConnGen, information, connToken);
            _ = LoadBatteryLevelAsync(device, targetConnGen);
            if (detectedDefinition.Capabilities.UsesGoogleEtwCapture)
            {
                TryStartVendorTvControlSubscription(device, targetConnGen, connToken);
            }
            return true;
        }
        catch (OperationCanceledException) when (connToken.IsCancellationRequested)
        {
            return false;
        }
        catch (OperationCanceledException)
        {
            AppLogger.Warn($"Timed out negotiating Bluetooth connection for 0x{bluetoothAddress:X12}", "BluetoothManager");
            Disconnect(AppLocalization.Get("Platform_Ble_NegotiationTimeout"), expectedConnectionGeneration: targetConnGen, reportAttemptFailure: true);
            return false;
        }
        catch (Exception ex)
        {
            AppLogger.Error($"Exception during ConnectAsync for 0x{bluetoothAddress:X12}", ex, "BluetoothManager");
            lock (_stateLock)
            {
                if (targetConnGen == _connectionGeneration)
                {
                    CleanupAttempt();
                    ConnectionStatusChanged?.Invoke(bluetoothAddress, false, AppLocalization.Format("Platform_Ble_ConnectError", ex.Message));
                }
            }
            return false;
        }
        finally
        {
            try { unownedAtvvService?.Dispose(); } catch { }
        }
    }

    private static async Task<EtwAttributeFilter> DiscoverChromecastAttributeFilterAsync(
        BluetoothLEDevice device,
        GattDeviceService activeAtvvService,
        ushort txHandle,
        ushort audioHandle,
        ushort controlHandle,
        CancellationToken cancellationToken)
    {
        ushort[] rawPriority = new ushort[] { txHandle, audioHandle, controlHandle }
            .Where(h => h != 0)
            .Distinct()
            .OrderBy(h => h)
            .ToArray();
        ushort[] fallbackExcluded = ExpandHandlePairs(rawPriority);

        void ReleaseLayoutServices(GattDeviceServicesResult result)
        {
            foreach (var service in result.Services)
            {
                try
                {
                    // Cached WinRT instances can be shared with the active subscriptions.
                    if (!ReferenceEquals(service, activeAtvvService) && service.Uuid != ATVVProtocol.ServiceUuid)
                        service.Dispose();
                }
                catch { }
            }
        }

        try
        {
            var servicesResult = await AwaitWinRtOperationAsync(() => device.GetGattServicesAsync(BluetoothCacheMode.Cached),
                cancellationToken, ReleaseLayoutServices).ConfigureAwait(false);
            try
            {
                if (servicesResult.Status != GattCommunicationStatus.Success || servicesResult.Services.Count == 0)
                {
                    AppLogger.Info(
                        $"G9N9N GATT layout discovery unavailable for 0x{device.BluetoothAddress:X12}: Status={servicesResult.Status}, Count={servicesResult.Services.Count}; falling back to priority exclusions [{string.Join(", ", fallbackExcluded.Select(h => $"0x{h:X4}"))}]",
                        "BluetoothManager");
                    return new EtwAttributeFilter(0, 0, fallbackExcluded);
                }

                bool hasHidService = servicesResult.Services.Any(svc => svc.Uuid == HidServiceUuid);
                var services = new List<(Guid ServiceUuid, ushort StartHandle)>(servicesResult.Services.Count);
                var nonHidHandles = new List<ushort>();
                foreach (var svc in servicesResult.Services)
                {
                    services.Add((svc.Uuid, svc.AttributeHandle));
                    // Only scan extra services when HID 0x1812 is absent; otherwise HID bounds + ATVV exclusions suffice.
                    if (hasHidService || ReferenceEquals(svc, activeAtvvService) || svc.Uuid == ATVVProtocol.ServiceUuid || svc.Uuid == HidServiceUuid)
                    {
                        continue;
                    }

                    try
                    {
                        var charsResult = await AwaitWinRtOperationAsync(
                            () => svc.GetCharacteristicsAsync(BluetoothCacheMode.Cached), cancellationToken).ConfigureAwait(false);
                        if (charsResult.Status == GattCommunicationStatus.Success)
                        {
                            foreach (var ch in charsResult.Characteristics)
                            {
                                if (ch.AttributeHandle != 0)
                                {
                                    nonHidHandles.Add(ch.AttributeHandle);
                                }
                            }
                        }
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        AppLogger.Debug($"Non-HID characteristic scan skipped for service {svc.Uuid}: {ex.Message}", "BluetoothManager");
                    }
                }

                var filter = BuildEtwAttributeFilter(services, rawPriority, nonHidHandles, out string summary);
                AppLogger.Info($"G9N9N GATT layout for 0x{device.BluetoothAddress:X12}: {summary}", "BluetoothManager");
                return filter;
            }
            finally
            {
                ReleaseLayoutServices(servicesResult);
            }
        }
        catch (Exception ex)
        {
            AppLogger.Info(
                $"G9N9N GATT layout discovery did not complete: {ex.Message}; falling back to priority exclusions [{string.Join(", ", fallbackExcluded.Select(h => $"0x{h:X4}"))}]",
                "BluetoothManager");
            return new EtwAttributeFilter(0, 0, fallbackExcluded);
        }
    }

    private static ushort[] ExpandHandlePairs(IEnumerable<ushort> handles)
    {
        var expanded = new SortedSet<ushort>();
        foreach (ushort h in handles)
        {
            if (h == 0) continue;
            expanded.Add(h);
            if (h < ushort.MaxValue) expanded.Add((ushort)(h + 1));
        }
        return expanded.ToArray();
    }

    internal static EtwAttributeFilter BuildEtwAttributeFilter(
        IReadOnlyList<(Guid ServiceUuid, ushort StartHandle)> services,
        IReadOnlyCollection<ushort> priorityExcludedHandles,
        IReadOnlyCollection<ushort> nonHidCharacteristicHandles,
        out string summary)
    {
        var sorted = services
            .Where(s => s.StartHandle > 0)
            .Distinct()
            .OrderBy(s => s.StartHandle)
            .ToArray();

        ushort hidStart = 0;
        ushort hidEnd = 0;
        ushort atvvStart = 0;
        ushort atvvEnd = 0;
        for (int i = 0; i < sorted.Length; i++)
        {
            ushort end = (i + 1 < sorted.Length && sorted[i + 1].StartHandle > sorted[i].StartHandle)
                ? (ushort)(sorted[i + 1].StartHandle - 1)
                : ushort.MaxValue;
            if (sorted[i].ServiceUuid == HidServiceUuid && hidStart == 0)
            {
                hidStart = sorted[i].StartHandle;
                hidEnd = end;
            }
            else if (sorted[i].ServiceUuid == ATVVProtocol.ServiceUuid && atvvStart == 0)
            {
                atvvStart = sorted[i].StartHandle;
                atvvEnd = end;
            }
        }

        bool hasHidRange = hidStart > 0 && hidEnd >= hidStart;
        var excluded = new SortedSet<ushort>();
        foreach (ushort handle in priorityExcludedHandles)
        {
            if (handle == 0) continue;
            excluded.Add(handle);
            if (handle < ushort.MaxValue) excluded.Add((ushort)(handle + 1));
        }

        if (atvvStart > 0 && atvvEnd >= atvvStart && (atvvEnd - atvvStart) < 32)
        {
            for (uint h = atvvStart; h <= atvvEnd; h++)
            {
                excluded.Add((ushort)h);
            }
        }

        foreach (ushort handle in nonHidCharacteristicHandles.Where(h => h != 0).Distinct().OrderBy(h => h))
        {
            foreach (ushort candidate in handle < ushort.MaxValue
                ? new ushort[] { handle, (ushort)(handle + 1) }
                : new ushort[] { handle })
            {
                if (hasHidRange && (candidate < hidStart || candidate > hidEnd)) continue;
                if (excluded.Count >= 32) break;
                excluded.Add(candidate);
            }
            if (excluded.Count >= 32) break;
        }

        var serviceSummaries = new List<string>(sorted.Length);
        for (int i = 0; i < sorted.Length; i++)
        {
            ushort end = (i + 1 < sorted.Length && sorted[i + 1].StartHandle > sorted[i].StartHandle)
                ? (ushort)(sorted[i + 1].StartHandle - 1)
                : ushort.MaxValue;
            serviceSummaries.Add($"{FormatServiceUuid(sorted[i].ServiceUuid)}@0x{sorted[i].StartHandle:X4}..0x{end:X4}");
        }

        ushort[] excludedArray = excluded.ToArray();
        summary =
            $"hidRange={(hasHidRange ? $"0x{hidStart:X4}..0x{hidEnd:X4}" : "none")}, " +
            $"excluded=[{string.Join(", ", excludedArray.Select(h => $"0x{h:X4}"))}], " +
            $"services=[{string.Join(", ", serviceSummaries)}]";

        return new EtwAttributeFilter(hidStart, hidEnd, excludedArray);
    }

    private static string FormatServiceUuid(Guid uuid)
    {
        string formatted = uuid.ToString("D");
        if (formatted.StartsWith("0000", StringComparison.OrdinalIgnoreCase) &&
            formatted.EndsWith("-0000-1000-8000-00805f9b34fb", StringComparison.OrdinalIgnoreCase))
        {
            return "0x" + formatted.Substring(4, 4).ToUpperInvariant();
        }
        return formatted;
    }

    private async Task LoadRemoteHardwareDetailsAsync(BluetoothLEDevice device, int generation, RemoteDeviceInformation information, CancellationToken connToken)
    {
        var updated = await ReadDeviceInformationAsync(device, information, includeHardwareDetails: true).ConfigureAwait(false);
        bool shouldSubscribeVendorTvControl = false;
        lock (_stateLock)
        {
            if (generation != _connectionGeneration) return;
            if (updated != information) ConnectedDeviceInformation = updated;
            if (!_vendorTvControlSubscriptionAttempted)
            {
                var refinedModel = RemoteDevice.RefineModelTypeFromHardware(
                    RemoteCatalog.DetectModelTypeByName(device.Name),
                    updated);
                shouldSubscribeVendorTvControl = RemoteCatalog.Get(refinedModel).Capabilities.UsesGoogleEtwCapture;
            }
        }

        AppLogger.Info(
            $"Bluetooth remote hardware: addr=0x{updated.BluetoothAddress:X12}, model='{updated.ModelNumber ?? "unavailable"}', firmware='{updated.FirmwareRevision ?? "unavailable"}', softwareRev='{updated.SoftwareRevision ?? "unavailable"}', hardwareRev='{updated.HardwareRevision ?? "unavailable"}', manufacturer='{updated.ManufacturerName ?? "unavailable"}', pnp='{updated.VendorProductId ?? "unavailable"}', pnpVersion='{updated.HidVersionText ?? "unavailable"}', voiceProtocol='{updated.VoiceProtocol ?? "unavailable"}'",
            "BluetoothManager");
        if (shouldSubscribeVendorTvControl)
        {
            TryStartVendorTvControlSubscription(device, generation, connToken);
        }
        if (updated == information) return;

        ConnectedDeviceInformationChanged?.Invoke(updated.BluetoothAddress);
    }

    /// <summary>
    /// Reads the standard GATT Battery Service (0x180F/0x2A19) once and keeps listening for
    /// notifications so the device page reflects the remote's own battery gauge.
    /// Failures are expected on remotes without the service and only logged at info level.
    /// </summary>
    private async Task LoadBatteryLevelAsync(BluetoothLEDevice device, int generation)
    {
        GattDeviceService? unownedService = null;
        try
        {
            var services = await device.GetGattServicesForUuidAsync(BatteryServiceUuid).AsTask().ConfigureAwait(false);
            if (services.Status != GattCommunicationStatus.Success || services.Services.Count == 0)
            {
                DisposeServices(services);
                if (!IsCurrentConnection(device, generation)) return;
                services = await device.GetGattServicesForUuidAsync(BatteryServiceUuid, BluetoothCacheMode.Uncached).AsTask().ConfigureAwait(false);
            }

            if (services.Status != GattCommunicationStatus.Success || services.Services.Count == 0)
            {
                DisposeServices(services);
                AppLogger.Info($"Battery service unavailable on '{device.Name}': Status={services.Status}", "BluetoothManager");
                return;
            }

            var service = unownedService = services.Services[0];
            for (int i = 1; i < services.Services.Count; i++)
            {
                try { services.Services[i].Dispose(); } catch { }
            }

            var chars = await service.GetCharacteristicsForUuidAsync(BatteryLevelUuid).AsTask().ConfigureAwait(false);
            if (chars.Status != GattCommunicationStatus.Success || chars.Characteristics.Count == 0)
            {
                chars = await service.GetCharacteristicsForUuidAsync(BatteryLevelUuid, BluetoothCacheMode.Uncached).AsTask().ConfigureAwait(false);
            }

            GattCharacteristic? characteristic = null;
            if (chars.Status == GattCommunicationStatus.Success && chars.Characteristics.Count > 0)
            {
                characteristic = chars.Characteristics[0];
            }

            if (characteristic == null)
            {
                AppLogger.Info($"Battery level characteristic unavailable on '{device.Name}': Status={chars.Status}", "BluetoothManager");
                return;
            }

            TypedEventHandler<GattCharacteristic, GattValueChangedEventArgs> receiveLevel =
                (sender, args) => OnBatteryLevelValueChanged(generation, sender, args);
            lock (_stateLock)
            {
                if (generation != _connectionGeneration || !ReferenceEquals(_connectedDevice, device)) return;

                // Publish ownership only as part of the same operation as registration.
                // Disconnect can then always unregister the handler before disposing its service.
                characteristic.ValueChanged += receiveLevel;
                _batteryService = service;
                _batteryCharacteristic = characteristic;
                _batteryLevelChangedHandler = receiveLevel;
                unownedService = null;
            }

            var notifyStatus = await characteristic.WriteClientCharacteristicConfigurationDescriptorAsync(
                GattClientCharacteristicConfigurationDescriptorValue.Notify).AsTask().ConfigureAwait(false);
            if (notifyStatus != GattCommunicationStatus.Success)
            {
                AppLogger.Info($"Battery level notifications unavailable on '{device.Name}': Status={notifyStatus}", "BluetoothManager");
            }

            var read = await characteristic.ReadValueAsync(BluetoothCacheMode.Uncached).AsTask().ConfigureAwait(false);
            if (read.Status == GattCommunicationStatus.Success && read.Value is { Length: > 0 } buffer)
            {
                CryptographicBuffer.CopyToByteArray(buffer, out var bytes);
                if (bytes is { Length: > 0 }) ApplyBatteryLevel(generation, characteristic, bytes[0], "read");
            }
            else
            {
                AppLogger.Info($"Battery level read failed on '{device.Name}': Status={read.Status}", "BluetoothManager");
            }
        }
        catch (Exception ex) when (ex is ObjectDisposedException or OperationCanceledException)
        {
            AppLogger.Debug($"Battery level query stopped on disconnect: {ex.Message}", "BluetoothManager");
        }
        catch (Exception ex)
        {
            AppLogger.Info($"Battery level query failed: {ex.Message}", "BluetoothManager");
        }
        finally
        {
            try { unownedService?.Dispose(); } catch { }
        }
    }

    private bool IsCurrentConnection(BluetoothLEDevice device, int generation)
    {
        lock (_stateLock)
        {
            return generation == _connectionGeneration && ReferenceEquals(_connectedDevice, device);
        }
    }

    private static void DisposeServices(GattDeviceServicesResult result)
    {
        foreach (var service in result.Services)
        {
            try { service.Dispose(); } catch { }
        }
    }

    private void OnBatteryLevelValueChanged(int generation, GattCharacteristic sender, GattValueChangedEventArgs args)
    {
        try
        {
            if (args.CharacteristicValue is not { Length: > 0 } buffer) return;
            CryptographicBuffer.CopyToByteArray(buffer, out var bytes);
            if (bytes is { Length: > 0 }) ApplyBatteryLevel(generation, sender, bytes[0], "notify");
        }
        catch (Exception ex)
        {
            AppLogger.Debug($"Battery level notification failed: {ex.Message}", "BluetoothManager");
        }
    }

    internal static bool IsCurrentCharacteristicSource(int activeGeneration, object? activeCharacteristic,
        int sourceGeneration, object sourceCharacteristic) =>
        activeGeneration == sourceGeneration && ReferenceEquals(activeCharacteristic, sourceCharacteristic);

    private void ApplyBatteryLevel(int generation, GattCharacteristic characteristic, int level, string source)
    {
        if (level is < 0 or > 100) return;

        bool changed;
        ulong address;
        lock (_stateLock)
        {
            if (!IsCurrentCharacteristicSource(_connectionGeneration, _batteryCharacteristic, generation, characteristic)) return;
            address = _connectedDevice?.BluetoothAddress ?? 0;
            if (address == 0) return;
            changed = _batteryLevel != level;
            _batteryLevel = level;
        }

        if (!changed) return;
        AppLogger.Info($"Battery level updated ({source}): addr=0x{address:X12}, {level}%", "BluetoothManager");
        BatteryLevelChanged?.Invoke(address);
    }

    /// <summary>
    /// Subscribes to Google's vendor GATT TV-control characteristic (D343BFC0 / D343BFC5).
    /// On G9N9N remotes previously configured for TV CEC/IR, Power / Volume / Mute / Input
    /// are emitted as 3-byte notifications on this characteristic instead of HID (0x1812).
    /// </summary>
    private void TryStartVendorTvControlSubscription(BluetoothLEDevice device, int generation, CancellationToken connToken)
    {
        lock (_stateLock)
        {
            if (generation != _connectionGeneration ||
                !ReferenceEquals(_connectedDevice, device) ||
                _vendorTvControlSubscriptionAttempted)
            {
                return;
            }
            _vendorTvControlSubscriptionAttempted = true;
        }
        _ = SubscribeVendorTvControlButtonsAsync(device, generation, connToken);
    }

    private async Task SubscribeVendorTvControlButtonsAsync(BluetoothLEDevice device, int generation, CancellationToken connToken)
    {
        GattDeviceService? unownedService = null;
        try
        {
            var services = await AwaitWinRtOperationAsync(
                () => device.GetGattServicesForUuidAsync(G9N9NProtocol.VendorTvControlServiceUuid),
                connToken).ConfigureAwait(false);
            if (services.Status != GattCommunicationStatus.Success || services.Services.Count == 0)
            {
                DisposeServices(services);
                if (!IsCurrentConnection(device, generation) || connToken.IsCancellationRequested) return;
                services = await AwaitWinRtOperationAsync(
                    () => device.GetGattServicesForUuidAsync(G9N9NProtocol.VendorTvControlServiceUuid, BluetoothCacheMode.Uncached),
                    connToken).ConfigureAwait(false);
            }

            if (services.Status != GattCommunicationStatus.Success || services.Services.Count == 0)
            {
                DisposeServices(services);
                AppLogger.Info($"Vendor TV-control GATT service unavailable on '{device.Name}': Status={services.Status}", "BluetoothManager");
                return;
            }

            var service = unownedService = services.Services[0];
            for (int i = 1; i < services.Services.Count; i++)
            {
                try { services.Services[i].Dispose(); } catch { }
            }

            var chars = await AwaitWinRtOperationAsync(
                () => service.GetCharacteristicsForUuidAsync(G9N9NProtocol.VendorTvControlNotifyUuid),
                connToken).ConfigureAwait(false);
            if (chars.Status != GattCommunicationStatus.Success || chars.Characteristics.Count == 0)
            {
                if (!IsCurrentConnection(device, generation) || connToken.IsCancellationRequested) return;
                chars = await AwaitWinRtOperationAsync(
                    () => service.GetCharacteristicsForUuidAsync(G9N9NProtocol.VendorTvControlNotifyUuid, BluetoothCacheMode.Uncached),
                    connToken).ConfigureAwait(false);
            }

            GattCharacteristic? characteristic = null;
            if (chars.Status == GattCommunicationStatus.Success && chars.Characteristics.Count > 0)
            {
                characteristic = chars.Characteristics[0];
            }

            if (characteristic == null)
            {
                AppLogger.Info($"Vendor TV-control notify characteristic unavailable on '{device.Name}': Status={chars.Status}", "BluetoothManager");
                return;
            }

            var props = characteristic.CharacteristicProperties;
            GattClientCharacteristicConfigurationDescriptorValue cccdValue;
            if (props.HasFlag(GattCharacteristicProperties.Notify))
            {
                cccdValue = GattClientCharacteristicConfigurationDescriptorValue.Notify;
            }
            else if (props.HasFlag(GattCharacteristicProperties.Indicate))
            {
                cccdValue = GattClientCharacteristicConfigurationDescriptorValue.Indicate;
            }
            else
            {
                AppLogger.Info($"Vendor TV-control characteristic on '{device.Name}' does not support Notify or Indicate (Properties={props})", "BluetoothManager");
                return;
            }

            TypedEventHandler<GattCharacteristic, GattValueChangedEventArgs> receivePacket =
                (sender, args) => OnVendorTvControlValueChanged(generation, sender, args);
            lock (_stateLock)
            {
                if (generation != _connectionGeneration || !ReferenceEquals(_connectedDevice, device) || _vendorTvControlCharacteristic != null) return;

                characteristic.ValueChanged += receivePacket;
                _vendorTvControlService = service;
                _vendorTvControlCharacteristic = characteristic;
                _vendorTvControlChangedHandler = receivePacket;
                unownedService = null;
            }

            bool subscribed = false;
            try
            {
                var notifyStatus = await AwaitWinRtOperationAsync(
                    () => characteristic.WriteClientCharacteristicConfigurationDescriptorAsync(cccdValue),
                    connToken).ConfigureAwait(false);
                if (notifyStatus == GattCommunicationStatus.Success)
                {
                    subscribed = true;
                    AppLogger.Info($"Subscribed to vendor TV-control GATT notifications on '{device.Name}' (addr=0x{device.BluetoothAddress:X12}, handle=0x{characteristic.AttributeHandle:X4}, mode={cccdValue})", "BluetoothManager");
                }
                else
                {
                    AppLogger.Info($"Vendor TV-control GATT notifications unavailable on '{device.Name}': Status={notifyStatus}", "BluetoothManager");
                }
            }
            finally
            {
                if (!subscribed)
                {
                    lock (_stateLock)
                    {
                        if (ReferenceEquals(_vendorTvControlCharacteristic, characteristic))
                        {
                            try { characteristic.ValueChanged -= receivePacket; } catch { }
                            _vendorTvControlCharacteristic = null;
                            _vendorTvControlChangedHandler = null;
                            if (ReferenceEquals(_vendorTvControlService, service))
                            {
                                _vendorTvControlService = null;
                                unownedService = service;
                            }
                        }
                    }
                }
            }
        }
        catch (Exception ex) when (ex is ObjectDisposedException or OperationCanceledException)
        {
            AppLogger.Debug($"Vendor TV-control GATT subscription stopped on disconnect: {ex.Message}", "BluetoothManager");
        }
        catch (Exception ex)
        {
            AppLogger.Info($"Vendor TV-control GATT subscription failed: {ex.Message}", "BluetoothManager");
        }
        finally
        {
            try { unownedService?.Dispose(); } catch { }
        }
    }

    private void OnVendorTvControlValueChanged(int generation, GattCharacteristic sender, GattValueChangedEventArgs args)
    {
        try
        {
            if (args.CharacteristicValue is not { Length: > 0 } buffer) return;
            CryptographicBuffer.CopyToByteArray(buffer, out var bytes);
            if (bytes is { Length: > 0 }) ProcessVendorTvControlPacket(bytes, generation, sender);
        }
        catch (Exception ex)
        {
            AppLogger.Debug($"Vendor TV-control notification failed: {ex.Message}", "BluetoothManager");
        }
    }

    internal bool HandleVendorTvControlPacketForTest(byte[] data, ulong? addressOverride = null) =>
        ProcessVendorTvControlPacket(data, _connectionGeneration, characteristic: null, addressOverride: addressOverride);

    private bool ProcessVendorTvControlPacket(byte[] data, int generation, GattCharacteristic? characteristic, ulong? addressOverride = null)
    {
        if (!G9N9NProtocol.TryParseVendorTvKeyNotification(data, out var button, out bool isDown))
        {
            AppLogger.Debug($"Ignored unrecognized vendor TV-control packet: {Convert.ToHexString(data)}", "BluetoothManager");
            return false;
        }

        ulong address;
        lock (_stateLock)
        {
            if (characteristic != null && !IsCurrentCharacteristicSource(_connectionGeneration, _vendorTvControlCharacteristic, generation, characteristic))
                return false;
            address = addressOverride ?? (_connectedDevice?.BluetoothAddress ?? (ulong)Volatile.Read(ref _deviceAddress));
            if (address == 0) return false;
        }

        AppLogger.Debug($"Vendor TV-control GATT button: addr=0x{address:X12}, button={button}, isDown={isDown}, bytes={Convert.ToHexString(data)}", "BluetoothManager");
        GattButtonEvent?.Invoke(address, button, isDown);
        return true;
    }

    private static async Task<RemoteDeviceInformation> ReadDeviceInformationAsync(
        BluetoothLEDevice device, RemoteDeviceInformation information, bool includeHardwareDetails,
        bool pnpOnly = false, CancellationToken cancellationToken = default)
    {
        try
        {
            var result = await AwaitWinRtOperationAsync(() => device.GetGattServicesForUuidAsync(DeviceInformationServiceUuid),
                cancellationToken, DisposeServices).ConfigureAwait(false);
            if (result.Services.Count == 0) return information;

            try
            {
                if (result.Status != GattCommunicationStatus.Success) return information;
                var service = result.Services[0];
                if (pnpOnly)
                {
                    var pnp = await ReadDeviceInformationValueAsync(service, PnpIdUuid, cancellationToken).ConfigureAwait(false);
                    return information with
                    {
                        PnpId = RemoteDeviceInformation.DecodePnpId(pnp),
                        ProductVersion = RemoteDeviceInformation.DecodePnpProductVersion(pnp)
                    };
                }

                var model = await ReadDeviceInformationValueAsync(service, ModelNumberUuid, cancellationToken).ConfigureAwait(false);
                information = information with { ModelNumber = RemoteDeviceInformation.DecodeDeviceString(model) ?? information.ModelNumber };
                if (!includeHardwareDetails) return information;

                var firmware = await ReadDeviceInformationValueAsync(service, FirmwareRevisionUuid, cancellationToken).ConfigureAwait(false);
                var hardware = await ReadDeviceInformationValueAsync(service, HardwareRevisionUuid, cancellationToken).ConfigureAwait(false);
                var software = await ReadDeviceInformationValueAsync(service, SoftwareRevisionUuid, cancellationToken).ConfigureAwait(false);
                var manufacturer = await ReadDeviceInformationValueAsync(service, ManufacturerNameUuid, cancellationToken).ConfigureAwait(false);
                var pnpId = await ReadDeviceInformationValueAsync(service, PnpIdUuid, cancellationToken).ConfigureAwait(false);
                return information with
                {
                    FirmwareRevision = RemoteDeviceInformation.DecodeDeviceString(firmware),
                    HardwareRevision = RemoteDeviceInformation.DecodeDeviceString(hardware),
                    SoftwareRevision = RemoteDeviceInformation.DecodeDeviceString(software),
                    ManufacturerName = RemoteDeviceInformation.DecodeDeviceString(manufacturer),
                    PnpId = RemoteDeviceInformation.DecodePnpId(pnpId) ?? information.PnpId,
                    ProductVersion = RemoteDeviceInformation.DecodePnpProductVersion(pnpId) ?? information.ProductVersion,
                };
            }
            finally
            {
                foreach (var service in result.Services) service.Dispose();
            }
        }
        catch (Exception ex)
        {
            AppLogger.Debug($"DIS query failed: {ex.Message}", "BluetoothManager");
            return information;
        }
    }

    private static async Task<byte[]?> ReadDeviceInformationValueAsync(
        GattDeviceService service, Guid uuid, CancellationToken cancellationToken = default)
    {
        try
        {
            var characteristics = await AwaitWinRtOperationAsync(
                () => service.GetCharacteristicsForUuidAsync(uuid), cancellationToken).ConfigureAwait(false);
            if (characteristics.Status != GattCommunicationStatus.Success || characteristics.Characteristics.Count == 0)
                return null;

            var value = await AwaitWinRtOperationAsync(
                characteristics.Characteristics[0].ReadValueAsync, cancellationToken).ConfigureAwait(false);
            if (value.Status != GattCommunicationStatus.Success || value.Value == null) return null;
            CryptographicBuffer.CopyToByteArray(value.Value, out var bytes);
            return bytes;
        }
        catch (Exception ex)
        {
            AppLogger.Debug($"DIS characteristic {uuid} read failed: {ex.Message}", "BluetoothManager");
            return null;
        }
    }

    private void OnDeviceConnectionStatusChanged(BluetoothLEDevice sender, object args)
    {
        bool connected = sender.ConnectionStatus == BluetoothConnectionStatus.Connected;
        AppLogger.Info($"Device connection status changed: {sender.Name}, connected={connected}", "BluetoothManager");
        if (!connected)
        {
            Disconnect(sender.Name, sender);
        }
    }

    internal static GattWriteOption SelectWriteOption(GattCharacteristicProperties properties)
    {
        if (properties.HasFlag(GattCharacteristicProperties.WriteWithoutResponse))
        {
            return GattWriteOption.WriteWithoutResponse;
        }

        if (properties.HasFlag(GattCharacteristicProperties.Write))
        {
            return GattWriteOption.WriteWithResponse;
        }

        return GattWriteOption.WriteWithoutResponse;
    }

    private static async Task<T> AwaitWinRtOperationAsync<T>(
        Func<IAsyncOperation<T>> begin, CancellationToken cancellationToken, Action<T>? discardResult = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var operation = begin();
        try
        {
            return await AwaitGattResultAsync(operation.AsTask(), cancellationToken, discardResult).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            try { operation.Cancel(); } catch { }
            throw;
        }
    }

    internal static async Task<T> AwaitGattResultAsync<T>(
        Task<T> pending, CancellationToken cancellationToken, Action<T>? discardResult = null)
    {
        try
        {
            return await pending.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Windows can finish discovery after the caller has moved to
            // another connection generation. Release any result it still returns.
            _ = pending.ContinueWith(completed =>
            {
                if (completed.IsCompletedSuccessfully)
                {
                    try { discardResult?.Invoke(completed.Result); } catch { }
                }
                else
                {
                    _ = completed.Exception;
                }
            }, TaskScheduler.Default);
            throw;
        }
    }

    private static async Task<GattCommunicationStatus> WriteCharacteristicWithTimeoutAsync(
        GattCharacteristic tx,
        byte[] payload,
        TimeSpan timeout,
        CancellationToken cancellationToken = default)
    {
        var buffer = CryptographicBuffer.CreateFromByteArray(payload);
        var writeOp = tx.WriteValueAsync(buffer, SelectWriteOption(tx.CharacteristicProperties));
        var writeTask = writeOp.AsTask();
        _ = writeTask.ContinueWith(
            static t => _ = t.Exception,
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(timeout);
        try
        {
            return await writeTask.WaitAsync(timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            try { writeOp.Cancel(); } catch { }
            string reason = cancellationToken.IsCancellationRequested ? "cancelled" : $"timed out after {timeout.TotalMilliseconds:0}ms";
            AppLogger.Warn($"GATT WriteValueAsync {reason} (Opcode=0x{(payload.Length > 0 ? payload[0] : 0):X2})", "BluetoothManager");
            return GattCommunicationStatus.Unreachable;
        }
    }

    private bool TryEnqueueAudioWorkItemLocked(AudioWorkItem item)
    {
        bool precededByDrop = _pendingAudioGapGen == item.AudioGeneration;
        var stamped = item with { PrecededByDrop = precededByDrop };
        if (!_audioChannel.Writer.TryWrite(stamped))
        {
            return false;
        }

        if (precededByDrop)
        {
            _pendingAudioGapGen = -1;
        }
        return true;
    }

    private async Task EnqueueWhenSpaceAvailableAsync(AudioWorkItem item, CancellationToken ct = default)
    {
        try
        {
            while (await _audioChannel.Writer.WaitToWriteAsync(ct).ConfigureAwait(false))
            {
                lock (_audioQueueLock)
                {
                    if (TryEnqueueAudioWorkItemLocked(item))
                    {
                        return;
                    }
                }
            }
        }
        catch (OperationCanceledException) { }
    }

    private void EnqueueAudioSync(int audioGen, short predictor, byte stepIndex, ushort frameNumber)
    {
        var syncItem = new AudioWorkItem(
            AudioWorkKind.Sync, audioGen, 0, null, 0, 0, 0, predictor, stepIndex, frameNumber, false, null);
        lock (_audioQueueLock)
        {
            if (TryEnqueueAudioWorkItemLocked(syncItem)) return;
        }
        _ = EnqueueWhenSpaceAvailableAsync(syncItem);
    }

    private async Task FlushAudioPipelineAsync(int audioGen, long playbackGeneration, int frameSize, float gain, CancellationToken cancellationToken = default)
    {
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var flushItem = new AudioWorkItem(
            AudioWorkKind.Flush, audioGen, playbackGeneration, null, 0, frameSize, gain, 0, 0, 0, false, tcs);
        bool written;
        lock (_audioQueueLock)
        {
            written = TryEnqueueAudioWorkItemLocked(flushItem);
        }

        if (written)
        {
            await Task.WhenAny(tcs.Task, Task.Delay(150, cancellationToken)).ConfigureAwait(false);
            return;
        }

        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(150);
            await EnqueueWhenSpaceAvailableAsync(flushItem, cts.Token).ConfigureAwait(false);
            await Task.WhenAny(tcs.Task, Task.Delay(150, cts.Token)).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { }
    }

    public Task<bool> StartVoiceSessionAsync()
    {
        var result = StartVoiceSessionCoreAsync();
        PublishVoiceNotifications();
        return result;
    }

    private async Task<bool> StartVoiceSessionCoreAsync()
    {
        int currentConnGen;
        int currentSessGen;
        int opId;
        GattCharacteristic? tx;
        var openHandler = SendMicrophoneOpenPacketHandlerForTest;
        ATVVCapabilities? caps;
        CancellationToken connToken;
        TaskCompletionSource<bool> startTcs;
        ATVVProtocol.MicrophoneMode openMode;
        ushort version;
        byte selectedCodec;

        lock (_stateLock)
        {
            if (_sessionState != BluetoothSessionState.Idle || (_txCharacteristic == null && openHandler == null))
            {
                AppLogger.Warn($"Cannot start voice session: State={_sessionState}, TxNull={(_txCharacteristic == null)}", "BluetoothManager");
                return false;
            }

            // Output must be ready before opening mic
            if (!TryStartAudio())
            {
                AppLogger.Error("Audio player failed to start output device before opening mic", component: "BluetoothManager");
                return false;
            }

            tx = _txCharacteristic;
            caps = _capabilities;
            version = caps?.Version ?? 0x0100;
            selectedCodec = caps?.SelectedCodec ?? 0x02;
            connToken = _connectionCts?.Token ?? CancellationToken.None;
            _sessionState = BluetoothSessionState.Opening;
            _canceledVoiceOpen = null;
            _audioStopReceived = false;
            _lastEndedSessionId = null;
            _currentSessionId = null;
            _hostOpenedStream = false;
            ClearHostMicrophoneOpenRequestLocked();
            currentConnGen = _connectionGeneration;
            currentSessGen = ++_sessionGeneration;
            Interlocked.Increment(ref _audioGeneration);
            opId = ++_activeOpeningOperationId;
            startTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _audioStartTcs = startTcs;

            long now = CurrentTickMs;
            openMode = _prefersCaptureModeMicrophoneOpen
                ? ATVVProtocol.MicrophoneMode.Capture
                : ATVVProtocol.MicrophoneMode.Playback;
            RecordHostMicrophoneOpenRequestLocked(openMode, now);
            if (openMode == ATVVProtocol.MicrophoneMode.Playback &&
                version >= 0x0100 &&
                ResolveConnectedDefinition().Capabilities.SupportsSmartToggleVoiceMode)
            {
                ScheduleCaptureModeMicrophoneOpenFallbackLocked(
                    currentConnGen,
                    currentSessGen,
                    reopenGeneration: null,
                    version,
                    selectedCodec);
            }
            Volatile.Write(ref _lastAudioPacketTimeMs, now);
            Volatile.Write(ref _sessionStartedTimeMs, now);
        }

        AppLogger.Info($"Starting voice session: SessionGen={currentSessGen}, OpId={opId}. State -> Opening", "BluetoothManager");

        try
        {
            byte[] micOpen = ATVVProtocol.BuildMicrophoneOpen(version, selectedCodec, openMode);
            var writeStatus = openHandler != null
                ? await openHandler(micOpen).ConfigureAwait(false)
                : await WriteCharacteristicWithTimeoutAsync(tx!, micOpen, MicOpenWriteTimeout, connToken)
                    .ConfigureAwait(false);

            if (writeStatus != GattCommunicationStatus.Success)
            {
                lock (_stateLock)
                {
                    if (!IsCurrentReopen(currentConnGen, currentSessGen, _smartToggle.Generation))
                    {
                        AppLogger.Error($"Failed to send ATVV MicrophoneOpen packet: Status={writeStatus}", component: "BluetoothManager");
                        return HandleMicrophoneOpenWriteFailure(currentConnGen, currentSessGen, startTcs);
                    }
                    // The hands-free reopen now owns the confirmation and timeout.
                }
            }

            // Hold Opening until remote confirms with AUDIO_START (0x04) carrying SessionID
            Task completed = await Task.WhenAny(startTcs.Task, Task.Delay(AudioStartWaitTimeout, connToken))
                .ConfigureAwait(false);

            if (completed != startTcs.Task && !connToken.IsCancellationRequested)
            {
                bool reopening;
                lock (_stateLock)
                    reopening = IsCurrentReopen(currentConnGen, currentSessGen, _smartToggle.Generation);
                if (reopening)
                {
                    completed = await Task.WhenAny(startTcs.Task,
                        Task.Delay(TimeSpan.FromMilliseconds(G9N9NSmartToggleSession.ReopenTimeoutMs), connToken)).ConfigureAwait(false);
                }
            }

            if (completed == startTcs.Task && await startTcs.Task.ConfigureAwait(false))
            {
                return true;
            }

            byte? sessionIdToClose = null;
            int closingSession = currentSessGen;
            bool timedOut = completed != startTcs.Task;
            lock (_stateLock)
            {
                if (ReferenceEquals(_audioStartTcs, startTcs)) _audioStartTcs = null;
                if (currentConnGen == _connectionGeneration && currentSessGen == _sessionGeneration &&
                    _sessionState == BluetoothSessionState.Opening)
                {
                    if (timedOut)
                    {
                        AppLogger.Warn($"Timed out waiting for AUDIO_START (0x04) after {AudioStartWaitTimeout.TotalMilliseconds:0}ms; aborting voice session", "BluetoothManager");
                    }
                    closingSession = ++_sessionGeneration;
                    _activeOpeningOperationId++;
                    sessionIdToClose = _currentSessionId;
                    RememberCanceledVoiceOpen(sessionIdToClose);
                    _smartToggle.Reset();
                    CancelSmartToggleReopenTimer();
                    ClearHostMicrophoneOpenRequestLocked();
                    _hostOpenedStream = false;
                    _audioPlayer.Stop();
                    _sessionState = BluetoothSessionState.Idle;
                    if (!_voiceSessionStartedEmitted) _voiceArbiter?.Release(this);
                }
                else
                {
                    timedOut = false;
                }
            }
            if (timedOut && sessionIdToClose is { } knownSessionId)
            {
                _ = SendClosePacketAsync(knownSessionId, currentConnGen, closingSession);
            }
            return false;
        }
        catch (OperationCanceledException)
        {
            return HandleMicrophoneOpenWriteFailure(currentConnGen, currentSessGen, startTcs);
        }
        catch (Exception ex)
        {
            AppLogger.Error("Exception while opening microphone", ex, "BluetoothManager");
            return HandleMicrophoneOpenWriteFailure(currentConnGen, currentSessGen, startTcs);
        }
    }

    internal bool HandleMicrophoneOpenWriteFailure(int connectionGeneration, int sessionGeneration, TaskCompletionSource<bool> completion)
    {
        lock (_stateLock)
        {
            if (connectionGeneration == _connectionGeneration && sessionGeneration == _sessionGeneration)
            {
                // AUDIO_START is authoritative even when the GATT write result arrives late.
                if (_sessionState == BluetoothSessionState.Streaming) return true;

                if (_sessionState == BluetoothSessionState.Opening)
                {
                    _audioStartTcs = null;
                    _sessionGeneration++;
                    RememberCanceledVoiceOpen(_currentSessionId);
                    _smartToggle.Reset();
                    CancelSmartToggleReopenTimer();
                    ClearHostMicrophoneOpenRequestLocked();
                    _hostOpenedStream = false;
                    _audioPlayer.Stop();
                    _sessionState = BluetoothSessionState.Idle;
                    _voiceArbiter?.Release(this);
                }
            }
        }
        completion.TrySetResult(false);
        return false;
    }

    private void RememberCanceledVoiceOpen(byte? sessionId) =>
        _canceledVoiceOpen = new(_connectionGeneration, _sessionGeneration, sessionId,
            Environment.TickCount64 + (long)AudioStartWaitTimeout.TotalMilliseconds);

    internal bool ShouldRejectCanceledOpen(byte sessionId, bool hasSessionId, long nowMs)
    {
        lock (_stateLock)
        {
            if (_canceledVoiceOpen is not { } canceled) return false;
            if (canceled.ConnectionGeneration != _connectionGeneration ||
                canceled.SessionGeneration != _sessionGeneration || nowMs >= canceled.ExpiresAtMs)
            {
                _canceledVoiceOpen = null;
                return false;
            }

            if (canceled.SessionId is { } knownId) return hasSessionId && knownId == sessionId;

            // With no ID from the original open, at most one response can be attributed to it.
            // A legacy one-byte response cannot identify a new press with the same default ID.
            _canceledVoiceOpen = hasSessionId ? canceled with { SessionId = sessionId } : null;
            return true;
        }
    }

    public Task<bool> StopVoiceSessionAsync() => StopVoiceSessionInternalAsync(null, null);

    public void ResetVoiceState()
    {
        byte? sessionIdToClose = null;
        int connGen;
        int sessGen;
        TaskCompletionSource<bool>? openTcs;
        TaskCompletionSource<bool>? stopTcs;

        lock (_stateLock)
        {
            bool hasInFlightHostOpen = _hostMicrophoneOpenSentAtMs.HasValue &&
                (_hostMicrophoneOpenCanceled ||
                 _smartToggle.IsAwaitingReopen ||
                 (_sessionState == BluetoothSessionState.Opening && !_currentSessionId.HasValue));

            if (!hasInFlightHostOpen &&
                (_sessionState is BluetoothSessionState.Streaming or BluetoothSessionState.Draining ||
                 (_sessionState == BluetoothSessionState.Opening && _currentSessionId.HasValue)))
            {
                sessionIdToClose = _sessionState == BluetoothSessionState.Opening
                    ? _currentSessionId!.Value
                    : MicrophoneCommandSessionIdLocked;
            }

            connGen = _connectionGeneration;
            sessGen = ++_sessionGeneration;
            _activeOpeningOperationId++;
            Interlocked.Increment(ref _audioGeneration);

            if (hasInFlightHostOpen)
            {
                CancelInFlightHostMicrophoneOpenLocked();
            }
            else
            {
                ClearHostMicrophoneOpenRequestLocked();
            }

            if (_sessionState == BluetoothSessionState.Opening && !_currentSessionId.HasValue)
            {
                RememberCanceledVoiceOpen(null);
            }
            else
            {
                _canceledVoiceOpen = null;
            }

            StopKeepaliveTimer();
            StopSessionWatchdogTimer();
            _smartToggle.Reset();
            CancelSmartToggleReopenTimer();
            _hostOpenedStream = false;
            _currentSessionId = null;
            _audioStopReceived = false;
            openTcs = _audioStartTcs;
            _audioStartTcs = null;
            stopTcs = _audioStopTcs;
            _audioStopTcs = null;
            _audioPlayer.Stop();
            _sessionState = BluetoothSessionState.Idle;
            _voiceSessionStartedEmitted = false;
            _voiceArbiter?.Release(this);
        }

        AppLogger.Info($"Voice state manually reset (closeSessionId={(sessionIdToClose.HasValue ? sessionIdToClose.Value.ToString() : "none")}). State -> Idle", "BluetoothManager");
        openTcs?.TrySetResult(false);
        stopTcs?.TrySetResult(true);
        if (sessionIdToClose is { } closeId)
        {
            _ = SendClosePacketAsync(closeId, connGen, sessGen);
        }
    }

    internal Task<bool> StopVoiceSessionAsync(int expectedConnGen, int expectedSessGen) =>
        StopVoiceSessionInternalAsync(expectedConnGen, expectedSessGen);

    private async Task<bool> StopVoiceSessionInternalAsync(int? expectedConnGen, int? expectedSessGen)
    {
        byte sessionIdToClose;
        int currentConnGen;
        int currentSessGen;
        int currentAudioGen;
        long playbackGeneration;
        CancellationToken connectionToken;
        int frameSize;
        float gain;
        bool needsAwaitStop = false;
        TaskCompletionSource<bool>? stopTcs = null;
        TaskCompletionSource<bool>? openTcs = null;

        lock (_stateLock)
        {
            if (expectedConnGen.HasValue && expectedConnGen.Value != _connectionGeneration) return false;
            if (expectedSessGen.HasValue && expectedSessGen.Value != _sessionGeneration) return false;

            if (_sessionState == BluetoothSessionState.Opening)
            {
                AppLogger.Info("StopVoiceSession requested during Opening, cancelling opening session immediately", "BluetoothManager");
                _sessionGeneration++;
                RememberCanceledVoiceOpen(_currentSessionId);
                _activeOpeningOperationId++;
                openTcs = _audioStartTcs;
                _audioStartTcs = null;
                _smartToggle.Reset();
                CancelSmartToggleReopenTimer();
                ClearHostMicrophoneOpenRequestLocked();
                _hostOpenedStream = false;
                StopSessionWatchdogTimer();
                _audioPlayer.Stop();
                _sessionState = BluetoothSessionState.Idle;
                if (!_voiceSessionStartedEmitted) _voiceArbiter?.Release(this);
                byte? openingSessionId = _currentSessionId;
                if (openingSessionId.HasValue)
                {
                    _ = SendClosePacketAsync(openingSessionId.Value, _connectionGeneration, _sessionGeneration);
                }
                openTcs?.TrySetResult(false);
                return true;
            }

            if (_sessionState != BluetoothSessionState.Streaming)
            {
                if (_sessionState == BluetoothSessionState.Idle && _smartToggle.IsActive)
                {
                    _smartToggle.Reset();
                    CancelSmartToggleReopenTimer();
                    ClearHostMicrophoneOpenRequestLocked();
                }
                AppLogger.Debug($"StopVoiceSession ignored, current state is {_sessionState}", "BluetoothManager");
                return false;
            }

            _sessionState = BluetoothSessionState.Draining;
            sessionIdToClose = MicrophoneCommandSessionIdLocked;
            _lastEndedSessionId = _currentSessionId ?? sessionIdToClose;
            _lastEndedSessionTimeMs = CurrentTickMs;
            currentConnGen = _connectionGeneration;
            currentSessGen = _sessionGeneration;
            currentAudioGen = Volatile.Read(ref _audioGeneration);
            playbackGeneration = _audioPlayer.PlaybackGeneration;
            connectionToken = _connectionCts?.Token ?? CancellationToken.None;
            frameSize = _frameSize;
            gain = CurrentGain;
            StopKeepaliveTimer();
            StopSessionWatchdogTimer();
            CancelSmartToggleReopenTimer();
            ClearHostMicrophoneOpenRequestLocked();
            if (_smartToggle.IsActive)
            {
                _smartToggle.EnterClosing();
            }

            if (!_audioStopReceived)
            {
                _audioStopTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                stopTcs = _audioStopTcs;
                needsAwaitStop = true;
            }
        }

        AppLogger.Info($"StopVoiceSession initiated for SessionId={sessionIdToClose}. State -> Draining", "BluetoothManager");

        // Send 0x0D MicClose
        await SendClosePacketAsync(sessionIdToClose, currentConnGen, currentSessGen).ConfigureAwait(false);
        if (!IsCurrentVoiceSession(currentConnGen, currentSessGen)) return false;

        if (needsAwaitStop && stopTcs != null)
        {
            await Task.WhenAny(stopTcs.Task, Task.Delay(250, connectionToken)).ConfigureAwait(false);
            if (!IsCurrentVoiceSession(currentConnGen, currentSessGen)) return false;
        }

        await FlushAudioPipelineAsync(currentAudioGen, playbackGeneration, frameSize, gain, connectionToken).ConfigureAwait(false);
        if (!IsCurrentVoiceSession(currentConnGen, currentSessGen)) return false;

        await _audioPlayer.DrainAsync(playbackGeneration, 450, connectionToken).ConfigureAwait(false);

        lock (_stateLock)
        {
            if (currentConnGen != _connectionGeneration || currentSessGen != _sessionGeneration)
            {
                AppLogger.Debug("StopVoiceSession completed but session was superseded", "BluetoothManager");
                return false;
            }

            StopKeepaliveTimer();
            StopSessionWatchdogTimer();
            _smartToggle.Reset();
            CancelSmartToggleReopenTimer();
            ClearHostMicrophoneOpenRequestLocked();
            _hostOpenedStream = false;
            _audioPlayer.Stop();
            _sessionState = BluetoothSessionState.Idle;
            if (!_voiceSessionStartedEmitted) _voiceArbiter?.Release(this);
            if (_voiceSessionStartedEmitted)
            {
                _voiceSessionStartedEmitted = false;
                EndVoiceSession(CurrentEventAddress);
            }
        }

        PublishVoiceNotifications();
        AppLogger.Info("Voice session closed and audio stopped. State -> Idle", "BluetoothManager");
        return true;
    }

    private bool IsCurrentVoiceSession(int connection, int session)
    {
        lock (_stateLock)
        {
            return connection == _connectionGeneration && session == _sessionGeneration;
        }
    }

    internal Func<byte, Task>? SendClosePacketHandlerForTest { get; set; }
    internal Func<byte[], Task<GattCommunicationStatus>>? SendMicrophoneOpenPacketHandlerForTest { get; set; }
    internal Func<byte[], Task<GattCommunicationStatus>>? SendReopenPacketHandlerForTest { get; set; }
    internal Func<bool>? StartAudioHandlerForTest { get; set; }
    internal Func<long>? TickCountProviderForTest { get; set; }
    internal int CaptureModeFallbackDelayMsForTest { get; set; } = ATVVProtocol.CaptureModeOpenFallbackDelayMs;
    internal int ReopenSettleDelayMsForTest { get; set; } = G9N9NSmartToggleSession.ReopenSettleDelayMs;
    internal long NoAudioPacketTimeoutMsForTest { get; set; } = NoAudioPacketTimeoutMs;
    internal int SessionWatchdogIntervalMsForTest { get; set; } = 1000;
    internal void SetConnectedDeviceInformationForTest(RemoteDeviceInformation? info)
    {
        lock (_stateLock) ConnectedDeviceInformation = info;
    }
    internal bool PrefersCaptureModeMicrophoneOpenForTest
    {
        get { lock (_stateLock) return _prefersCaptureModeMicrophoneOpen; }
    }
    internal byte EffectiveMicrophoneCommandSessionIdForTest
    {
        get { lock (_stateLock) return MicrophoneCommandSessionIdLocked; }
    }
    private long CurrentTickMs => TickCountProviderForTest?.Invoke() ?? Environment.TickCount64;
    private byte MicrophoneCommandSessionIdLocked =>
        _hostOpenedStream ? ATVVProtocol.HostOpenedStreamId : (_currentSessionId ?? 0);

    internal async Task SendClosePacketAsync(byte sessionId, int connection, int session)
    {
        var handler = SendClosePacketHandlerForTest;
        try
        {
            Task? write = null;
            lock (_stateLock)
            {
                if (connection != _connectionGeneration || session != _sessionGeneration) return;
                if (handler == null)
                {
                    if (_txCharacteristic is not { } tx) return;
                    ushort version = _capabilities?.Version ?? 0x0100;
                    var connToken = _connectionCts?.Token ?? CancellationToken.None;
                    byte[] micClose = ATVVProtocol.BuildMicrophoneClose(sessionId, version);
                    AppLogger.Info($"ATVV control out: MIC_CLOSE (0x{ATVVProtocol.OpcodeMicrophoneClose:X2}), bytes={Convert.ToHexString(micClose)}, sessionId={sessionId}", "BluetoothManager");
                    // Submit to the resolved GATT characteristic before a new generation can replace it.
                    write = WriteCharacteristicWithTimeoutAsync(tx, micClose, MicCloseWriteTimeout, connToken);
                }
            }

            if (handler != null) write = handler(sessionId);
            if (write != null) await write.ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            AppLogger.Debug($"MIC_CLOSE failed for session {sessionId}: {ex.Message}", "BluetoothManager");
        }
    }

    private IRemoteDefinition ResolveConnectedDefinition()
    {
        var model = RemoteCatalog.DetectModelTypeByName(ConnectedDeviceName);
        if (RemoteCatalog.RefineModelTypeFromHardware(model, ConnectedDeviceInformation) is { } refined)
        {
            model = refined;
        }
        return RemoteCatalog.Get(model);
    }

    private void StartKeepaliveTimer()
    {
        StopKeepaliveTimer();
        // Xiaomi remotes & ATVV v0.4 do not support 0x0E MIC_EXTEND
        if ((_capabilities?.Version ?? 0x0100) < 0x0100) return;
        if (!ResolveConnectedDefinition().Capabilities.SupportsAtvvMicExtendKeepalive) return;

        // Bind keepalive callbacks to this session and do not overlap slow GATT writes.
        int connectionGeneration = _connectionGeneration;
        int sessionGeneration = _sessionGeneration;
        int writePending = 0;
        int consecutiveFailures = 0;
        _keepaliveTimer = new System.Threading.Timer(async _ =>
        {
            if (Interlocked.Exchange(ref writePending, 1) != 0) return;
            try
            {
                GattCharacteristic tx;
                byte sessId;
                CancellationToken connToken;
                lock (_stateLock)
                {
                    if (connectionGeneration != _connectionGeneration || sessionGeneration != _sessionGeneration ||
                        _sessionState != BluetoothSessionState.Streaming || _txCharacteristic == null ||
                        _smartToggle.IsAwaitingReopen || _smartToggle.IsClosing) return;
                    tx = _txCharacteristic;
                    sessId = MicrophoneCommandSessionIdLocked;
                    connToken = _connectionCts?.Token ?? CancellationToken.None;
                }
                byte[] extend = ATVVProtocol.BuildMicrophoneExtend(sessId);
                var status = await WriteCharacteristicWithTimeoutAsync(tx, extend, MicCloseWriteTimeout, connToken)
                    .ConfigureAwait(false);
                AppLogger.Debug($"MIC_EXTEND: SessionId={sessId}, Status={status}", "BluetoothManager");
                if (status == GattCommunicationStatus.Success)
                {
                    consecutiveFailures = 0;
                }
                else if (++consecutiveFailures >= 2)
                {
                    AppLogger.Warn($"MIC_EXTEND failed {consecutiveFailures} consecutive times (Status={status}); stopping session", "BluetoothManager");
                    _ = StopVoiceSessionAsync(connectionGeneration, sessionGeneration);
                }
            }
            catch (Exception ex)
            {
                AppLogger.Warn($"Keepalive extend failed: {ex.Message}", "BluetoothManager");
                if (++consecutiveFailures >= 2)
                {
                    AppLogger.Warn("Keepalive write failed consecutively; stopping voice session", "BluetoothManager");
                    _ = StopVoiceSessionAsync(connectionGeneration, sessionGeneration);
                }
            }
            finally
            {
                Volatile.Write(ref writePending, 0);
            }
        }, null, 8000, 8000);
    }

    private void StopKeepaliveTimer()
    {
        _keepaliveTimer?.Dispose();
        _keepaliveTimer = null;
    }

    private void StartSessionWatchdogTimer()
    {
        StopSessionWatchdogTimer();
        int connGen = _connectionGeneration;
        int sessGen = _sessionGeneration;
        int timeoutMinutes = _getVoiceAutoStopMinutes?.Invoke() ?? AppConfig.DefaultVoiceAutoStopMinutes;
        long sessionLimitMs = timeoutMinutes * 60_000L;
        int triggering = 0;
        int intervalMs = Math.Max(1, SessionWatchdogIntervalMsForTest);
        long noAudioTimeoutMs = Math.Max(1, NoAudioPacketTimeoutMsForTest);
        _sessionWatchdogTimer = new System.Threading.Timer(_ =>
        {
            if (Volatile.Read(ref triggering) != 0) return;
            try
            {
                bool isAwaitingReopen = _smartToggle.IsAwaitingReopen;
                lock (_stateLock)
                {
                    if (connGen != _connectionGeneration || sessGen != _sessionGeneration ||
                        _sessionState != BluetoothSessionState.Streaming)
                    {
                        return;
                    }
                }

                long now = CurrentTickMs;
                long idleMs = now - Volatile.Read(ref _lastAudioPacketTimeMs);
                long elapsedMs = now - Volatile.Read(ref _sessionStartedTimeMs);
                if (elapsedMs >= sessionLimitMs)
                {
                    if (Interlocked.Exchange(ref triggering, 1) == 0)
                    {
                        AppLogger.Warn($"Global voice session limit ({sessionLimitMs}ms) reached; forcing session stop", "BluetoothManager");
                        _ = StopVoiceSessionAsync(connGen, sessGen);
                    }
                }
                else if (!isAwaitingReopen && idleMs >= noAudioTimeoutMs)
                {
                    if (Interlocked.Exchange(ref triggering, 1) == 0)
                    {
                        AppLogger.Warn($"Voice audio packet inactivity exceeded {idleMs}ms; forcing session stop", "BluetoothManager");
                        _ = StopVoiceSessionAsync(connGen, sessGen);
                    }
                }
            }
            catch (Exception ex)
            {
                AppLogger.Error("Error in session watchdog timer", ex, "BluetoothManager");
            }
        }, null, intervalMs, intervalMs);
    }

    private void StopSessionWatchdogTimer()
    {
        _sessionWatchdogTimer?.Dispose();
        _sessionWatchdogTimer = null;
    }

    internal bool IsSmartToggleEligible() =>
        ResolveConnectedDefinition().Capabilities.SupportsSmartToggleVoiceMode &&
        VoiceButtonMode == G9N9NVoiceButtonMode.SmartToggle;

    private void CancelSmartToggleReopenTimer()
    {
        _smartToggleReopenDelayTimer?.Dispose();
        _smartToggleReopenDelayTimer = null;
        _smartToggleReopenTimer?.Dispose();
        _smartToggleReopenTimer = null;
    }

    private void CancelMicrophoneOpenFallbackTimerLocked()
    {
        _microphoneOpenFallbackTimer?.Dispose();
        _microphoneOpenFallbackTimer = null;
    }

    private void ClearHostMicrophoneOpenRequestLocked()
    {
        CancelMicrophoneOpenFallbackTimerLocked();
        _hostMicrophoneOpenSentAtMs = null;
        _hostMicrophoneOpenUsedCaptureMode = false;
        _hostMicrophoneOpenCanceled = false;
    }

    private void CancelInFlightHostMicrophoneOpenLocked()
    {
        CancelMicrophoneOpenFallbackTimerLocked();
        if (_hostMicrophoneOpenSentAtMs.HasValue)
        {
            _hostMicrophoneOpenCanceled = true;
        }
    }

    private void RecordHostMicrophoneOpenRequestLocked(ATVVProtocol.MicrophoneMode mode, long nowMs)
    {
        _hostMicrophoneOpenSentAtMs = nowMs;
        _hostMicrophoneOpenUsedCaptureMode = mode == ATVVProtocol.MicrophoneMode.Capture;
        _hostMicrophoneOpenCanceled = false;
    }

    private bool IsAnswerToHostMicrophoneOpenLocked(byte interaction, long nowMs)
    {
        if (_hostMicrophoneOpenSentAtMs is not { } sentAt) return false;
        if (interaction == ATVVProtocol.InteractionOnRequest) return true;
        return _hostMicrophoneOpenUsedCaptureMode &&
               nowMs >= sentAt &&
               (nowMs - sentAt) <= ATVVProtocol.HostOpenAnswerWindowMs;
    }

    private void ScheduleCaptureModeMicrophoneOpenFallbackLocked(
        int connection, int session, ulong? reopenGeneration, ushort version, byte codec)
    {
        CancelMicrophoneOpenFallbackTimerLocked();
        int delayMs = Math.Max(1, CaptureModeFallbackDelayMsForTest);
        _microphoneOpenFallbackTimer = new System.Threading.Timer(_ =>
            _ = SendCaptureModeMicrophoneOpenFallbackAsync(connection, session, reopenGeneration, version, codec),
            null, delayMs, Timeout.Infinite);
    }

    private async Task SendCaptureModeMicrophoneOpenFallbackAsync(
        int connection, int session, ulong? reopenGeneration, ushort version, byte codec)
    {
        var handler = reopenGeneration.HasValue
            ? SendReopenPacketHandlerForTest
            : SendMicrophoneOpenPacketHandlerForTest;
        GattCharacteristic? tx;
        CancellationToken connToken;
        lock (_stateLock)
        {
            if (reopenGeneration is { } generation)
            {
                if (!IsCurrentReopen(connection, session, generation)) return;
            }
            else if (connection != _connectionGeneration ||
                     session != _sessionGeneration ||
                     _sessionState != BluetoothSessionState.Opening)
            {
                return;
            }
            if (_hostMicrophoneOpenUsedCaptureMode) return;
            tx = _txCharacteristic;
            connToken = _connectionCts?.Token ?? CancellationToken.None;
            CancelMicrophoneOpenFallbackTimerLocked();
            RecordHostMicrophoneOpenRequestLocked(ATVVProtocol.MicrophoneMode.Capture, CurrentTickMs);
        }
        if (handler == null && tx == null) return;

        AppLogger.Info("G9N9N playback-mode MIC_OPEN (0C 00) received no AUDIO_START; retrying in capture mode (0C 01)", "BluetoothManager");
        try
        {
            byte[] micOpen = ATVVProtocol.BuildMicrophoneOpen(version, codec, ATVVProtocol.MicrophoneMode.Capture);
            var status = handler != null
                ? await handler(micOpen).ConfigureAwait(false)
                : await WriteCharacteristicWithTimeoutAsync(tx!, micOpen, MicOpenWriteTimeout, connToken)
                    .ConfigureAwait(false);
            if (status != GattCommunicationStatus.Success)
            {
                if (reopenGeneration is { } generation)
                {
                    AbortSmartToggleReopen(connection, session, generation, $"G9N9N capture-mode reopen write failed: {status}");
                }
                else
                {
                    AppLogger.Warn($"G9N9N capture-mode MIC_OPEN fallback write failed: {status}", "BluetoothManager");
                }
            }
        }
        catch (Exception ex)
        {
            if (reopenGeneration is { } generation)
            {
                AbortSmartToggleReopen(connection, session, generation, $"G9N9N capture-mode reopen write failed: {ex.Message}");
            }
            else
            {
                AppLogger.Warn($"G9N9N capture-mode MIC_OPEN fallback write failed: {ex.Message}", "BluetoothManager");
            }
        }
    }

    private void ScheduleSmartToggleReopenTimeout(ulong generation)
    {
        CancelSmartToggleReopenTimer();
        int connection = _connectionGeneration;
        int session = _sessionGeneration;
        _smartToggleReopenTimer = new System.Threading.Timer(_ =>
            AbortSmartToggleReopen(connection, session, generation, "G9N9N smart-toggle reopen timed out"),
            null, (int)G9N9NSmartToggleSession.ReopenTimeoutMs, Timeout.Infinite);
    }

    private bool IsCurrentReopen(int connection, int session, ulong generation) =>
        connection == _connectionGeneration && session == _sessionGeneration &&
        _sessionState is BluetoothSessionState.Opening or BluetoothSessionState.Streaming &&
        _smartToggle.IsAwaitingReopen && _smartToggle.Generation == generation;

    private void AbortSmartToggleReopen(int connection, int session, ulong generation, string reason)
    {
        lock (_stateLock)
        {
            if (!IsCurrentReopen(connection, session, generation)) return;
            AppLogger.Warn(reason, "BluetoothManager");
            _smartToggle.Reset();
            CancelSmartToggleReopenTimer();
            ClearHostMicrophoneOpenRequestLocked();
        }
        _ = StopVoiceSessionAsync(connection, session);
    }

    private void ScheduleSmartToggleReopen(int connection, int session, ulong generation, long stopNowMs)
    {
        int delayMs;
        lock (_stateLock)
        {
            if (!IsCurrentReopen(connection, session, generation)) return;
            delayMs = G9N9NSmartToggleSession.RemainingReopenSettleDelayMs(
                _lastVoiceStopAtMs, stopNowMs, ReopenSettleDelayMsForTest);
            if (delayMs > 0)
            {
                _smartToggleReopenDelayTimer?.Dispose();
                System.Threading.Timer? delayTimer = null;
                delayTimer = new System.Threading.Timer(_ =>
                {
                    lock (_stateLock)
                    {
                        if (!IsCurrentReopen(connection, session, generation) ||
                            !ReferenceEquals(_smartToggleReopenDelayTimer, delayTimer))
                        {
                            return;
                        }
                        _smartToggleReopenDelayTimer?.Dispose();
                        _smartToggleReopenDelayTimer = null;
                    }
                    _ = ReopenMicrophoneAsync(connection, session, generation);
                }, null, delayMs, Timeout.Infinite);
                _smartToggleReopenDelayTimer = delayTimer;
            }
        }

        if (delayMs > 0)
        {
            AppLogger.Info($"G9N9N smart-toggle reopen scheduled in {delayMs}ms (generation={generation})", "BluetoothManager");
            return;
        }

        _ = ReopenMicrophoneAsync(connection, session, generation);
    }

    private async Task ReopenMicrophoneAsync(int connection, int session, ulong generation)
    {
        var handler = SendReopenPacketHandlerForTest;
        GattCharacteristic? tx;
        ushort version;
        byte codec;
        CancellationToken connToken;
        ATVVProtocol.MicrophoneMode mode;
        lock (_stateLock)
        {
            if (!IsCurrentReopen(connection, session, generation)) return;
            tx = _txCharacteristic;
            version = _capabilities?.Version ?? 0x0100;
            codec = _capabilities?.SelectedCodec ?? 0x02;
            connToken = _connectionCts?.Token ?? CancellationToken.None;
            mode = _prefersCaptureModeMicrophoneOpen
                ? ATVVProtocol.MicrophoneMode.Capture
                : ATVVProtocol.MicrophoneMode.Playback;
            RecordHostMicrophoneOpenRequestLocked(mode, CurrentTickMs);
            if (mode == ATVVProtocol.MicrophoneMode.Playback &&
                version >= 0x0100 &&
                ResolveConnectedDefinition().Capabilities.SupportsSmartToggleVoiceMode)
            {
                ScheduleCaptureModeMicrophoneOpenFallbackLocked(connection, session, generation, version, codec);
            }
        }
        if (handler == null && tx == null) return;

        try
        {
            byte[] micOpen = ATVVProtocol.BuildMicrophoneOpen(version, codec, mode);
            var status = handler != null
                ? await handler(micOpen).ConfigureAwait(false)
                : await WriteCharacteristicWithTimeoutAsync(tx!, micOpen, MicOpenWriteTimeout, connToken)
                    .ConfigureAwait(false);
            if (status != GattCommunicationStatus.Success)
                AbortSmartToggleReopen(connection, session, generation, $"G9N9N reopen write failed: {status}");
        }
        catch (Exception ex)
        {
            AbortSmartToggleReopen(connection, session, generation, $"G9N9N reopen write failed: {ex.Message}");
        }
    }

    private void OnAudioValueChanged(GattCharacteristic sender, GattValueChangedEventArgs args)
    {
        int currentAudioGen;
        long playbackGeneration;
        int frameSize;
        float gain;
        int len = (int)args.CharacteristicValue.Length;
        if (len == 0) return;

        lock (_stateLock)
        {
            if (sender != _audioCharacteristic) return;
            if (_sessionState is not (BluetoothSessionState.Opening or BluetoothSessionState.Streaming or BluetoothSessionState.Draining))
            {
                return;
            }
            currentAudioGen = Volatile.Read(ref _audioGeneration);
            playbackGeneration = _audioPlayer.PlaybackGeneration;
            frameSize = _frameSize;
            gain = CurrentGain;
            _smartToggle.RecordAudioPacket();
            Volatile.Write(ref _lastAudioPacketTimeMs, Environment.TickCount64);
        }

        byte[] rented = ArrayPool<byte>.Shared.Rent(len);
        bool enqueued = false;
        try
        {
            args.CharacteristicValue.CopyTo(0, rented, 0, len);
            lock (_audioQueueLock)
            {
                enqueued = TryEnqueueAudioWorkItemLocked(new AudioWorkItem(
                    AudioWorkKind.Audio, currentAudioGen, playbackGeneration, rented, len, frameSize, gain, 0, 0, 0, false, null));
                if (!enqueued)
                {
                    _pendingAudioGapGen = currentAudioGen;
                }
            }
            if (!enqueued)
            {
                ArrayPool<byte>.Shared.Return(rented);
                int dropped = Interlocked.Increment(ref _droppedAudioFrames);
                if (dropped == 1 || dropped % 50 == 0)
                {
                    AppLogger.Warn($"Audio pipeline queue full (256 items); dropped audio packet (totalDropped={dropped})", "BluetoothManager");
                }
            }
        }
        catch
        {
            if (!enqueued)
            {
                ArrayPool<byte>.Shared.Return(rented);
            }
            throw;
        }
    }

    private void HandleAudioPacketLossLocked()
    {
        bool inBandHeader = _capabilities?.FrameFormat == ATVVFrameFormat.InBandSixByteHeader;
        _frameAccumulator.NotifyPacketLoss(allowImmediateRestart: inBandHeader);
        _decoder.Reset();
        _postprocessor.Reset();
        _lastUpsampleInput = 0;
        AppLogger.Warn(inBandHeader
            ? "Audio packet loss detected in queue order; in-band header allows resume on next frame"
            : "Audio packet loss detected in queue order; awaiting AudioSync before resuming playback", "BluetoothManager");
    }

    private async Task ProcessAudioChannelAsync()
    {
        try
        {
            await foreach (var item in _audioChannel.Reader.ReadAllAsync().ConfigureAwait(false))
            {
                try
                {
                    switch (item.Kind)
                    {
                        case AudioWorkKind.Audio:
                            float? latestLevel = null;
                            lock (_audioLock)
                            {
                                if (item.PooledBuffer == null || !PrepareDecoderLocked(item.AudioGeneration))
                                    break;
                                if (item.PrecededByDrop)
                                {
                                    HandleAudioPacketLossLocked();
                                }
                                _frameAccumulator.Append(item.PooledBuffer.AsSpan(0, item.Length), item.FrameSize, frame =>
                                {
                                    latestLevel = DecodeAndPlayFrameLocked(frame, item.Gain, item.PlaybackGeneration);
                                });
                            }
                            if (latestLevel.HasValue)
                            {
                                AudioLevelChanged?.Invoke(CurrentEventAddress, latestLevel.Value);
                            }
                            break;

                        case AudioWorkKind.Sync:
                            lock (_audioLock)
                            {
                                if (!PrepareDecoderLocked(item.AudioGeneration)) break;
                                if (item.PrecededByDrop)
                                {
                                    HandleAudioPacketLossLocked();
                                }
                                _frameAccumulator.Synchronize(item.Predictor, item.StepIndex, item.FrameNumber);
                            }
                            break;

                        case AudioWorkKind.Flush:
                            float? flushLevel = null;
                            lock (_audioLock)
                            {
                                if (PrepareDecoderLocked(item.AudioGeneration))
                                {
                                    if (item.PrecededByDrop)
                                    {
                                        HandleAudioPacketLossLocked();
                                    }
                                    _frameAccumulator.Flush(item.FrameSize, partial =>
                                    {
                                        flushLevel = DecodeAndPlayFrameLocked(partial, item.Gain, item.PlaybackGeneration);
                                    });
                                }
                            }
                            if (flushLevel.HasValue)
                            {
                                AudioLevelChanged?.Invoke(CurrentEventAddress, flushLevel.Value);
                            }
                            item.Completion?.TrySetResult(true);
                            break;
                    }
                }
                catch (Exception ex)
                {
                    AppLogger.Error($"Audio pipeline error processing {item.Kind}", ex, "BluetoothManager");
                    item.Completion?.TrySetResult(false);
                }
                finally
                {
                    if (item.PooledBuffer != null)
                    {
                        ArrayPool<byte>.Shared.Return(item.PooledBuffer);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            AppLogger.Error("Audio channel consumer exited unexpectedly", ex, "BluetoothManager");
        }
    }

    private bool PrepareDecoderLocked(int generation)
    {
        if (generation != Volatile.Read(ref _audioGeneration)) return false;
        if (generation != _decoderAudioGeneration)
        {
            _frameAccumulator.Reset();
            _decoder.Reset();
            _decoder.LowNibbleFirst = _lowNibbleFirst;
            _postprocessor.Reset();
            _lastUpsampleInput = 0;
            _decoderAudioGeneration = generation;
        }
        return true;
    }

    private float? DecodeAndPlayFrameLocked(ReadOnlySpan<byte> frame, float gain, long playbackGeneration)
    {
        bool inBandHeader = _capabilities?.FrameFormat == ATVVFrameFormat.InBandSixByteHeader;
        ReadOnlySpan<byte> adpcmFrame = frame;
        if (inBandHeader)
        {
            if (!ATVVProtocol.TryReadInBandHeader(frame, out short predictor, out byte stepIndex, out adpcmFrame))
                return null;
            _decoder.Synchronize(predictor, stepIndex);
        }
        else if (_frameAccumulator.TryConsumeSyncForNextFrame(out short syncPredictor, out byte syncStepIndex))
        {
            _decoder.Synchronize(syncPredictor, syncStepIndex);
        }

        int requiredSamples = adpcmFrame.Length * 2;
        if (_decodedBuffer.Length < requiredSamples)
        {
            Array.Resize(ref _decodedBuffer, Math.Max(requiredSamples, _decodedBuffer.Length * 2));
        }

        int count = _decoder.Decode(adpcmFrame, _decodedBuffer);
        var sampleSpan = _decodedBuffer.AsSpan(0, count);
        // WASAPI playback is fixed at 16 kHz; 8 kHz streams (ZTKA-IR57) must be upsampled.
        if (_capabilities?.SampleRate == 8000.0)
        {
            if (_upsampleBuffer.Length < sampleSpan.Length * 2)
                Array.Resize(ref _upsampleBuffer, Math.Max(sampleSpan.Length * 2, _upsampleBuffer.Length * 2));
            int upsampledCount = ATVVProtocol.Upsample8kTo16k(sampleSpan, _lastUpsampleInput, _upsampleBuffer, out int finalInput);
            _lastUpsampleInput = finalInput;
            sampleSpan = _upsampleBuffer.AsSpan(0, upsampledCount);
        }
        else if (_halfTempoRequested && _capabilities?.SampleRate == 16000.0)
        {
            int length = checked(count * 2);
            if (_upsampleBuffer.Length < length) Array.Resize(ref _upsampleBuffer, length);
            var stretched = _upsampleBuffer.AsSpan(0, length);
            VoiceHalfTempo.Stretch(sampleSpan, stretched);
            sampleSpan = stretched;
        }
        _postprocessor.Process(sampleSpan, gain);
        // Decoding can overlap the next session creating its output buffer.
        return _audioPlayer.TryWriteSamples(playbackGeneration, sampleSpan)
            ? AudioLevelMeter.CalculateRms(sampleSpan)
            : null;
    }

    private readonly bool _halfTempoRequested =
        Environment.GetEnvironmentVariable("REMOTEBUDDY_VOICE_HALF_TEMPO") == "1";
    private int _lastUpsampleInput;

    internal G9N9NSmartToggleSession.Phase SmartTogglePhaseForTest => _smartToggle.CurrentPhase;
    internal BluetoothSessionState SessionStateForTest => _sessionState;

    internal bool IsAudioAwaitingResyncForTest
    {
        get { lock (_audioLock) return _frameAccumulator.IsAwaitingResync; }
    }

    internal int PendingAccumulatorBytesForTest
    {
        get { lock (_audioLock) return _frameAccumulator.PendingCount; }
    }

    internal (int Predictor, int StepIndex) DecoderStateForTest
    {
        get { lock (_audioLock) return (_decoder.Predictor, _decoder.StepIndex); }
    }

    internal bool EnqueueAudioPacketForTest(ReadOnlySpan<byte> payload, int frameSize = 120, float gain = 1.0f)
    {
        int currentAudioGen = Volatile.Read(ref _audioGeneration);
        byte[] rented = ArrayPool<byte>.Shared.Rent(payload.Length);
        payload.CopyTo(rented);
        bool enqueued = false;
        lock (_audioQueueLock)
        {
            enqueued = TryEnqueueAudioWorkItemLocked(new AudioWorkItem(
                AudioWorkKind.Audio, currentAudioGen, _audioPlayer.PlaybackGeneration, rented, payload.Length, frameSize, gain, 0, 0, 0, false, null));
            if (!enqueued)
            {
                _pendingAudioGapGen = currentAudioGen;
            }
        }
        if (!enqueued)
        {
            ArrayPool<byte>.Shared.Return(rented);
        }
        return enqueued;
    }

    internal void SimulateAudioQueueDropForTest()
    {
        int currentAudioGen = Volatile.Read(ref _audioGeneration);
        lock (_audioQueueLock)
        {
            _pendingAudioGapGen = currentAudioGen;
        }
    }

    internal Task FlushAudioPipelineForTestAsync(int frameSize = 120, float gain = 1.0f) =>
        FlushAudioPipelineAsync(Volatile.Read(ref _audioGeneration), _audioPlayer.PlaybackGeneration, frameSize, gain);

    internal void SetSessionStateForTest(BluetoothSessionState state, byte? sessionId = null, G9N9NSmartToggleSession.Phase? smartTogglePhase = null)
    {
        lock (_stateLock)
        {
            _sessionState = state;
            _currentSessionId = sessionId;
        }
        if (smartTogglePhase.HasValue)
        {
            _smartToggle.Reset();
            switch (smartTogglePhase.Value)
            {
                case G9N9NSmartToggleSession.Phase.PhysicalPressed:
                    _smartToggle.BeginPhysicalPress(Environment.TickCount64);
                    break;
                case G9N9NSmartToggleSession.Phase.AwaitingReopen:
                    _smartToggle.BeginPhysicalPress(Environment.TickCount64);
                    _smartToggle.EnterAwaitingReopen();
                    break;
                case G9N9NSmartToggleSession.Phase.HandsFreeActive:
                    _smartToggle.BeginPhysicalPress(Environment.TickCount64);
                    _smartToggle.EnterAwaitingReopen();
                    _smartToggle.EnterHandsFreeActive();
                    break;
                case G9N9NSmartToggleSession.Phase.Closing:
                    _smartToggle.BeginPhysicalPress(Environment.TickCount64);
                    _smartToggle.EnterClosing();
                    break;
            }
        }
    }

    internal void HandleControlPacketForTest(byte[] data)
    {
        int capturedConnGen;
        int capturedAudioGen;
        byte defaultCodec;
        lock (_stateLock)
        {
            capturedConnGen = _connectionGeneration;
            capturedAudioGen = Volatile.Read(ref _audioGeneration);
            defaultCodec = _capabilities?.SelectedCodec ?? 0x02;
        }
        if (data.Length == 0) return;
        ProcessControlPacket(data, capturedConnGen, capturedAudioGen, defaultCodec);
    }

    private void OnControlValueChanged(GattCharacteristic sender, GattValueChangedEventArgs args)
    {
        int capturedConnGen;
        int capturedAudioGen;
        byte defaultCodec;
        lock (_stateLock)
        {
            if (sender != _controlCharacteristic) return;
            capturedConnGen = _connectionGeneration;
            capturedAudioGen = Volatile.Read(ref _audioGeneration);
            defaultCodec = _capabilities?.SelectedCodec ?? 0x02;
        }

        CryptographicBuffer.CopyToByteArray(args.CharacteristicValue, out byte[] data);
        if (data.Length == 0) return;
        ProcessControlPacket(data, capturedConnGen, capturedAudioGen, defaultCodec);
    }

    internal static string FormatControlDiagnostic(ReadOnlySpan<byte> data)
    {
        byte opcode = data[0];
        string header = $"ATVV control in: opcode=0x{opcode:X2}, len={data.Length}";
        if (opcode != ATVVProtocol.OpcodeAudioSync)
            return $"{header}, bytes={Convert.ToHexString(data)}";

        // AudioSync embeds the current ADPCM predictor, which is an audio sample.
        return ATVVProtocol.ParseAudioSync(data, out _, out byte stepIndex, out ushort frame)
            ? $"{header}, frame={frame}, stepIndex={stepIndex}"
            : $"{header}, malformed=true";
    }

    private void ProcessControlPacket(byte[] data, int capturedConnGen, int capturedAudioGen, byte defaultCodec)
    {
        try
        {
            ProcessControlPacketCore(data, capturedConnGen, capturedAudioGen, defaultCodec);
        }
        finally
        {
            PublishVoiceNotifications();
        }
    }

    private void ProcessControlPacketCore(byte[] data, int capturedConnGen, int capturedAudioGen, byte defaultCodec)
    {
        byte opcode = data[0];
        string controlDiagnostic = $"{FormatControlDiagnostic(data)}, addr=0x{CurrentEventAddress:X12}, connection={capturedConnGen}";
        if (opcode == ATVVProtocol.OpcodeAudioSync)
            AppLogger.Debug(controlDiagnostic, "BluetoothManager");
        else
            AppLogger.Info(controlDiagnostic, "BluetoothManager");
        switch (opcode)
        {
            case ATVVProtocol.OpcodeCapabilitiesResp: // 0x0B
                var caps = ATVVProtocol.ParseCapabilities(data);
                AppLogger.Info($"ATVV response CapabilitiesResp (0x0B): Version=0x{caps?.Version:X4}, Codecs=0x{caps?.Codecs:X2}, FrameSize={caps?.FrameSize}, SampleRate={caps?.SampleRate}, FrameFormat={caps?.FrameFormat}", "BluetoothManager");
                lock (_stateLock)
                {
                    if (capturedConnGen != _connectionGeneration) return;
                    // 8 kHz codec 0x01 is valid for ZTKA-IR57; the pipeline upsamples to 16 kHz.
                    if (caps is not null && ATVVProtocol.AcceptsCapabilities(caps))
                    {
                        _capabilities = caps;
                        _frameSize = caps.FrameSize;
                        _capabilitiesTcs?.TrySetResult(caps);
                    }
                    else
                    {
                        AppLogger.Warn("Rejecting unsupported ATVV capabilities", "BluetoothManager");
                        _capabilitiesTcs?.TrySetResult(null);
                    }
                }
                break;

            case ATVVProtocol.OpcodeAudioStart: // 0x04
                if (ATVVProtocol.ParseAudioStart(data, out byte interaction, out byte codec, out byte sessionId, defaultCodec))
                {
                    AppLogger.Info($"ATVV packet AudioStart (0x04): Interaction=0x{interaction:X2}, Codec=0x{codec:X2}, SessionId={sessionId}", "BluetoothManager");
                    // Codec must match what capabilities negotiation selected (0x01 = 8 kHz, 0x02 = 16 kHz).
                    if (!ATVVProtocol.IsSupportedAudioStartCodec(codec, _capabilities))
                    {
                        AppLogger.Warn($"Rejecting unsupported codec (0x{codec:X2}, negotiated=0x{(_capabilities?.SelectedCodec ?? defaultCodec):X2}), sending MicClose", "BluetoothManager");
                        TaskCompletionSource<bool>? openTcs = null;
                        int rejectedGeneration;
                        lock (_stateLock)
                        {
                            if (capturedConnGen != _connectionGeneration) return;
                            _smartToggle.Reset();
                            CancelSmartToggleReopenTimer();
                            ClearHostMicrophoneOpenRequestLocked();
                            _hostOpenedStream = false;
                            rejectedGeneration = ++_sessionGeneration;
                            RememberCanceledVoiceOpen(sessionId);
                            openTcs = _audioStartTcs;
                            _audioStartTcs = null;
                            _audioPlayer.Stop();
                            _sessionState = BluetoothSessionState.Idle;
                            if (!_voiceSessionStartedEmitted) _voiceArbiter?.Release(this);
                            StopKeepaliveTimer();
                            StopSessionWatchdogTimer();
                            if (_voiceSessionStartedEmitted)
                            {
                                _voiceSessionStartedEmitted = false;
                                EndVoiceSession(CurrentEventAddress);
                            }
                        }
                        openTcs?.TrySetResult(false);
                        _ = SendClosePacketAsync(sessionId, capturedConnGen, rejectedGeneration);
                        return;
                    }

                    int observedSessionGeneration;
                    lock (_stateLock)
                    {
                        if (capturedConnGen != _connectionGeneration) return;
                        observedSessionGeneration = _sessionGeneration;
                        if (_sessionState == BluetoothSessionState.Idle && _smartToggle.IsActive)
                        {
                            _smartToggle.Reset();
                            CancelSmartToggleReopenTimer();
                            ClearHostMicrophoneOpenRequestLocked();
                        }
                        if (_sessionState is BluetoothSessionState.Streaming or BluetoothSessionState.Opening && IsSmartToggleEligible())
                        {
                            long smartNowMs = CurrentTickMs;
                            bool answersHostOpen = IsAnswerToHostMicrophoneOpenLocked(interaction, smartNowMs);
                            byte effectiveInteraction = answersHostOpen ? ATVVProtocol.InteractionOnRequest : interaction;
                            if (_smartToggle.ShouldStopOnRemoteAudioStart(effectiveInteraction, _currentSessionId, sessionId))
                            {
                                if (_smartToggle.IsAwaitingReopen && _hostMicrophoneOpenSentAtMs.HasValue)
                                {
                                    // Host MIC_OPEN is still in flight; writing MIC_CLOSE now can trigger 0x0C on G9N9N.
                                    // Defer closing the host-opened stream until its delayed AUDIO_START reply arrives.
                                    AppLogger.Info($"G9N9N second press (SessionId={sessionId}) arrived while MIC_OPEN is in flight; deferring MIC_CLOSE until delayed reply", "BluetoothManager");
                                    CancelInFlightHostMicrophoneOpenLocked();
                                    StopKeepaliveTimer();
                                    StopSessionWatchdogTimer();
                                    _smartToggle.Reset();
                                    CancelSmartToggleReopenTimer();
                                    _hostOpenedStream = false;
                                    _lastEndedSessionId = sessionId;
                                    _lastEndedSessionTimeMs = smartNowMs;
                                    _sessionGeneration++;
                                    _activeOpeningOperationId++;
                                    var deferredOpenTcs = _audioStartTcs;
                                    _audioStartTcs = null;
                                    _audioPlayer.Stop();
                                    _sessionState = BluetoothSessionState.Idle;
                                    if (_voiceSessionStartedEmitted)
                                    {
                                        _voiceSessionStartedEmitted = false;
                                        EndVoiceSession(CurrentEventAddress);
                                    }
                                    else
                                    {
                                        _voiceArbiter?.Release(this);
                                    }
                                    if (deferredOpenTcs != null)
                                    {
                                        _voiceNotifications.Enqueue(() => deferredOpenTcs.TrySetResult(false));
                                    }
                                    return;
                                }

                                ClearHostMicrophoneOpenRequestLocked();
                                _smartToggle.EnterClosing();
                                CancelSmartToggleReopenTimer();
                                if (MicrophoneCommandSessionIdLocked != sessionId)
                                {
                                    _voiceNotifications.Enqueue(() => _ = SendClosePacketAsync(sessionId, capturedConnGen, observedSessionGeneration));
                                }
                                _voiceNotifications.Enqueue(() => _ = StopVoiceSessionAsync(capturedConnGen, observedSessionGeneration));
                                return;
                            }
                            if (_smartToggle.EnterHandsFreeActive().HasValue)
                            {
                                if (answersHostOpen && _hostMicrophoneOpenUsedCaptureMode && !_prefersCaptureModeMicrophoneOpen)
                                {
                                    _prefersCaptureModeMicrophoneOpen = true;
                                    AppLogger.Info("G9N9N answered capture-mode MIC_OPEN (0C 01); preferring capture mode for this connection", "BluetoothManager");
                                }
                                ClearHostMicrophoneOpenRequestLocked();
                                CancelSmartToggleReopenTimer();
                                _hostOpenedStream = answersHostOpen;
                                Volatile.Write(ref _lastAudioPacketTimeMs, smartNowMs);
                                _currentSessionId = sessionId;
                                _audioStopReceived = false;
                                Interlocked.Increment(ref _audioGeneration);
                                AppLogger.Info($"G9N9N smart-toggle reopened (SessionId={sessionId}, hostOpened={_hostOpenedStream}); hands-free speech active", "BluetoothManager");
                                if (_sessionState == BluetoothSessionState.Streaming)
                                {
                                    StartKeepaliveTimer();
                                    return;
                                }
                            }
                        }
                    }

                    // Xiaomi RC003 and certain G9N9N firmware revisions (e.g., A3 / 26.0) send
                    // AudioStart directly without StartSearch. Adopt that stream instead of closing it.
                    bool wasCancelledOrEnded = false;
                    bool canceledOpen = false;
                    bool canceledHostOpen = false;
                    bool remoteInitiated = false;
                    int remoteSessionGen = 0;

                    lock (_stateLock)
                    {
                        if (capturedConnGen != _connectionGeneration || observedSessionGeneration != _sessionGeneration) return;
                        long nowMs = CurrentTickMs;
                        bool hasSessionId = data.Length >= 4;
                        bool isStaleDuplicateSession = hasSessionId && _lastEndedSessionId == sessionId &&
                            (nowMs - _lastEndedSessionTimeMs) < 500;
                        canceledHostOpen = _sessionState == BluetoothSessionState.Idle &&
                            _hostMicrophoneOpenCanceled &&
                            IsAnswerToHostMicrophoneOpenLocked(interaction, nowMs);
                        if (canceledHostOpen)
                        {
                            ClearHostMicrophoneOpenRequestLocked();
                        }
                        canceledOpen = canceledHostOpen || (_sessionState == BluetoothSessionState.Idle &&
                            ShouldRejectCanceledOpen(sessionId, hasSessionId, nowMs));

                        if (canceledOpen || _sessionState == BluetoothSessionState.Draining ||
                            (_sessionState == BluetoothSessionState.Idle && (!IsReady || isStaleDuplicateSession)))
                        {
                            wasCancelledOrEnded = true;
                            _lastEndedSessionId = sessionId;
                            _lastEndedSessionTimeMs = nowMs;
                        }
                        else if (_sessionState == BluetoothSessionState.Idle)
                        {
                            if (!TryStartAudio())
                            {
                                wasCancelledOrEnded = true;
                                AppLogger.Error("Cannot accept remote AudioStart: audio output failed", component: "BluetoothManager");
                            }
                            else
                            {
                                _currentSessionId = sessionId;
                                _lastEndedSessionId = null;
                                _canceledVoiceOpen = null;
                                _audioStopReceived = false;
                                _hostOpenedStream = false;
                                ClearHostMicrophoneOpenRequestLocked();
                                _sessionState = BluetoothSessionState.Opening;
                                remoteSessionGen = ++_sessionGeneration;
                                Interlocked.Increment(ref _audioGeneration);
                                _activeOpeningOperationId++;
                                remoteInitiated = true;
                                Volatile.Write(ref _lastAudioPacketTimeMs, nowMs);
                                Volatile.Write(ref _sessionStartedTimeMs, nowMs);
                                if (IsSmartToggleEligible() && interaction == ATVVProtocol.InteractionHoldToTalk)
                                {
                                    _smartToggle.BeginPhysicalPress(nowMs);
                                }
                            }
                        }
                        else if (_sessionState == BluetoothSessionState.Opening)
                        {
                            bool openAnswered = IsAnswerToHostMicrophoneOpenLocked(interaction, nowMs);
                            if (openAnswered && _hostMicrophoneOpenUsedCaptureMode && !_prefersCaptureModeMicrophoneOpen)
                            {
                                _prefersCaptureModeMicrophoneOpen = true;
                                AppLogger.Info("G9N9N answered capture-mode MIC_OPEN (0C 01); preferring capture mode for this connection", "BluetoothManager");
                            }
                            ClearHostMicrophoneOpenRequestLocked();
                            if (_smartToggle.CurrentPhase != G9N9NSmartToggleSession.Phase.HandsFreeActive)
                            {
                                _hostOpenedStream = openAnswered;
                            }
                            _currentSessionId = sessionId;
                            if (_audioStartTcs != null)
                            {
                                if (IsSmartToggleEligible())
                                {
                                    if (_smartToggle.CurrentPhase == G9N9NSmartToggleSession.Phase.PhysicalPressed)
                                    {
                                        _smartToggle.RecordAudioStart(nowMs);
                                    }
                                    else if (!_smartToggle.IsActive && interaction == ATVVProtocol.InteractionHoldToTalk)
                                    {
                                        _smartToggle.BeginPhysicalPress(nowMs);
                                    }
                                }
                                _sessionState = BluetoothSessionState.Streaming;
                                _voiceSessionStartedEmitted = true;
                                Volatile.Write(ref _lastAudioPacketTimeMs, nowMs);
                                StartKeepaliveTimer();
                                StartSessionWatchdogTimer();
                                var confirmedOpenTcs = _audioStartTcs;
                                _audioStartTcs = null;
                                QueueVoiceStarted(CurrentEventAddress, confirmedOpenTcs);
                            }
                        }
                    }

                    if (wasCancelledOrEnded)
                    {
                        byte closeSessionId = canceledHostOpen ? ATVVProtocol.HostOpenedStreamId : sessionId;
                        AppLogger.Info($"AudioStart received while state={_sessionState}/cancelPending={canceledOpen}/canceledHostOpen={canceledHostOpen}, sending close (sessionId={closeSessionId})", "BluetoothManager");
                        _ = SendClosePacketAsync(closeSessionId, capturedConnGen, observedSessionGeneration);
                    }
                    else if (remoteInitiated)
                    {
                        try
                        {
                            bool rollbackSendClose = false;
                            G9N9NSmartToggleSession.Phase acceptedSmartTogglePhase = G9N9NSmartToggleSession.Phase.Idle;
                            lock (_stateLock)
                            {
                                if (capturedConnGen != _connectionGeneration || remoteSessionGen != _sessionGeneration)
                                {
                                    return;
                                }
                                if (_sessionState != BluetoothSessionState.Opening)
                                {
                                    _smartToggle.Reset();
                                    CancelSmartToggleReopenTimer();
                                    _audioPlayer.Stop();
                                    _sessionState = BluetoothSessionState.Idle;
                                    if (!_voiceSessionStartedEmitted) _voiceArbiter?.Release(this);
                                    rollbackSendClose = true;
                                }
                                else
                                {
                                    _sessionState = BluetoothSessionState.Streaming;
                                    _voiceSessionStartedEmitted = true;
                                    acceptedSmartTogglePhase = _smartToggle.CurrentPhase;
                                    StartKeepaliveTimer();
                                    StartSessionWatchdogTimer();
                                    ulong eventAddress = CurrentEventAddress;
                                    _voiceNotifications.Enqueue(() => VoiceButtonPressed?.Invoke(eventAddress));
                                    QueueVoiceStarted(eventAddress);
                                }
                            }
                            if (rollbackSendClose)
                            {
                                _ = SendClosePacketAsync(sessionId, capturedConnGen, remoteSessionGen);
                                return;
                            }
                            AppLogger.Info($"Accepted remote-initiated voice session {sessionId} (interaction=0x{interaction:X2}, smartTogglePhase={acceptedSmartTogglePhase}). State -> Streaming", "BluetoothManager");
                        }
                        catch (Exception ex)
                        {
                            AppLogger.Error("Exception while starting remote-initiated voice session", ex, "BluetoothManager");
                            bool shouldClose = false;
                            lock (_stateLock)
                            {
                                if (capturedConnGen == _connectionGeneration && remoteSessionGen == _sessionGeneration)
                                {
                                    StopKeepaliveTimer();
                                    StopSessionWatchdogTimer();
                                    _smartToggle.Reset();
                                    CancelSmartToggleReopenTimer();
                                    _audioPlayer.Stop();
                                    _sessionState = BluetoothSessionState.Idle;
                                    if (_voiceSessionStartedEmitted)
                                    {
                                        _voiceSessionStartedEmitted = false;
                                        EndVoiceSession(CurrentEventAddress);
                                    }
                                    else
                                    {
                                        _voiceArbiter?.Release(this);
                                    }
                                    shouldClose = true;
                                }
                            }
                            if (shouldClose) _ = SendClosePacketAsync(sessionId, capturedConnGen, remoteSessionGen);
                        }
                    }
                }
                break;

            case ATVVProtocol.OpcodeMicrophoneRefused: // 0x0C
                AppLogger.Warn("ATVV packet MicrophoneRefused (0x0C) received from remote", "BluetoothManager");
                TaskCompletionSource<bool>? refusedOpenTcs = null;
                lock (_stateLock)
                {
                    if (capturedConnGen != _connectionGeneration) return;
                    _activeOpeningOperationId++;
                    _smartToggle.Reset();
                    CancelSmartToggleReopenTimer();
                    bool preserveCanceledHostOpen = _sessionState == BluetoothSessionState.Idle &&
                        _hostMicrophoneOpenCanceled &&
                        _hostMicrophoneOpenSentAtMs.HasValue;
                    if (!preserveCanceledHostOpen)
                    {
                        ClearHostMicrophoneOpenRequestLocked();
                    }
                    _hostOpenedStream = false;
                    refusedOpenTcs = _audioStartTcs;
                    _audioStartTcs = null;
                    if (_sessionState == BluetoothSessionState.Opening || _sessionState == BluetoothSessionState.Streaming)
                    {
                        StopKeepaliveTimer();
                        StopSessionWatchdogTimer();
                        _audioPlayer.Stop();
                        _sessionState = BluetoothSessionState.Idle;
                        if (!_voiceSessionStartedEmitted) _voiceArbiter?.Release(this);
                        if (_voiceSessionStartedEmitted)
                        {
                            _voiceSessionStartedEmitted = false;
                            EndVoiceSession(CurrentEventAddress);
                        }
                    }
                }
                refusedOpenTcs?.TrySetResult(false);
                break;

            case ATVVProtocol.OpcodeAudioSync: // 0x0A
                if (ATVVProtocol.ParseAudioSync(data, out short predictor, out byte stepIndex, out ushort frameNumber))
                {
                    EnqueueAudioSync(capturedAudioGen, predictor, stepIndex, frameNumber);
                }
                break;

            case ATVVProtocol.OpcodeStartSearch: // 0x08
                AppLogger.Info("ATVV packet StartSearch (0x08) received from remote (voice key pressed)", "BluetoothManager");
                lock (_stateLock)
                {
                    if (capturedConnGen != _connectionGeneration) return;
                    ulong searchAddress = CurrentEventAddress;
                    _voiceNotifications.Enqueue(() => VoiceButtonPressed?.Invoke(searchAddress));
                    if (_voiceArbiter?.Owner is { } owner && owner != this ||
                        _sessionState == BluetoothSessionState.Draining) return;

                    if (_sessionState == BluetoothSessionState.Idle && _smartToggle.IsActive)
                    {
                        _smartToggle.Reset();
                        CancelSmartToggleReopenTimer();
                    }

                    if (IsSmartToggleEligible())
                    {
                        if (_smartToggle.ShouldStopOnRemoteOpenRequest())
                        {
                            AppLogger.Info("G9N9N smart-toggle voice key pressed again; stopping hands-free session", "BluetoothManager");
                            _smartToggle.EnterClosing();
                            CancelSmartToggleReopenTimer();
                            int closingSession = _sessionGeneration;
                            _voiceNotifications.Enqueue(() => _ = StopVoiceSessionAsync(capturedConnGen, closingSession));
                            return;
                        }
                        if (!_smartToggle.IsActive) _smartToggle.BeginPhysicalPress(CurrentTickMs);
                    }

                    if (_sessionState == BluetoothSessionState.Idle) _ = StartVoiceSessionAsync();
                }
                break;

            case ATVVProtocol.OpcodeAudioStop: // 0x00
                byte stopReason = data.Length > 1 ? data[1] : (byte)0xFF;
                string stopReasonText = data.Length > 1 ? $"0x{data[1]:X2}" : "missing";
                bool isRemotePhysicalStop = stopReason != 0x00;
                BluetoothSessionState stopObservedState;
                byte? stopObservedSessionId;
                int stopObservedSessionGeneration;
                ulong? reopenGeneration = null;
                long stopNowMs = 0;
                TaskCompletionSource<bool>? stopCompletion;
                lock (_stateLock)
                {
                    if (capturedConnGen != _connectionGeneration) return;
                    stopObservedState = _sessionState;
                    stopObservedSessionId = _currentSessionId;
                    stopObservedSessionGeneration = _sessionGeneration;
                    if (_sessionState == BluetoothSessionState.Idle)
                    {
                        _canceledVoiceOpen = null;
                        if (!(_hostMicrophoneOpenCanceled && _hostMicrophoneOpenSentAtMs.HasValue))
                        {
                            ClearHostMicrophoneOpenRequestLocked();
                        }
                        if (_smartToggle.IsActive)
                        {
                            _smartToggle.Reset();
                            CancelSmartToggleReopenTimer();
                        }
                        // The remote re-sends AudioStop for an already finished session and after
                        // ordinary button presses; nothing changes state here, so keep it at DEBUG.
                        AppLogger.Debug($"ATVV AudioStop received while idle: Reason={stopReasonText}, State={stopObservedState}, SessionId={(stopObservedSessionId.HasValue ? stopObservedSessionId.Value.ToString() : "none")}", "BluetoothManager");
                        return;
                    }
                    stopNowMs = CurrentTickMs;
                    _lastVoiceStopAtMs = stopNowMs;
                    _audioStopReceived = true;
                    stopCompletion = _audioStopTcs;

                    if (stopObservedState is BluetoothSessionState.Streaming or BluetoothSessionState.Opening &&
                        IsSmartToggleEligible() && _smartToggle.IsActive)
                    {
                        if (_smartToggle.TryBeginReopenOnPhysicalStop(isRemotePhysicalStop, _canceledVoiceOpen.HasValue,
                            stopNowMs, out ulong generation, out var phaseBeforeStop,
                            ConnectedDeviceInformation?.ProductVersion))
                        {
                            reopenGeneration = generation;
                            StopKeepaliveTimer();
                            ScheduleSmartToggleReopenTimeout(generation);
                        }
                        else
                        {
                            if (phaseBeforeStop == G9N9NSmartToggleSession.Phase.PhysicalPressed && isRemotePhysicalStop)
                            {
                                AppLogger.Info($"G9N9N smart-toggle stop without reopen (Phase={phaseBeforeStop}, Reason={stopReasonText}, pressElapsedMs={_smartToggle.GetPhysicalPressElapsedMs(stopNowMs)}); stopping hold-to-talk session", "BluetoothManager");
                            }
                            else
                            {
                                AppLogger.Info($"G9N9N smart-toggle session ended on AudioStop (Phase={phaseBeforeStop}, Reason={stopReasonText}); resetting smart-toggle state", "BluetoothManager");
                            }
                            _smartToggle.Reset();
                            CancelSmartToggleReopenTimer();
                            ClearHostMicrophoneOpenRequestLocked();
                        }
                    }
                }
                AppLogger.Info($"ATVV AudioStop received: Reason={stopReasonText}, State={stopObservedState}, SessionId={(stopObservedSessionId.HasValue ? stopObservedSessionId.Value.ToString() : "none")}", "BluetoothManager");
                stopCompletion?.TrySetResult(true);

                if (reopenGeneration is { } reopen)
                {
                    AppLogger.Info("G9N9N physical voice key short tap; reopening for hands-free smart-toggle", "BluetoothManager");
                    ScheduleSmartToggleReopen(capturedConnGen, stopObservedSessionGeneration, reopen, stopNowMs);
                    return;
                }

                if (stopObservedState == BluetoothSessionState.Streaming || stopObservedState == BluetoothSessionState.Opening)
                {
                    _ = StopVoiceSessionAsync(capturedConnGen, stopObservedSessionGeneration);
                }
                break;
        }
    }

    public void Disconnect() => Disconnect(string.Empty);

    private void Disconnect(string? disconnectReason, BluetoothLEDevice? expectedDevice = null,
        int? expectedConnectionGeneration = null, bool reportAttemptFailure = false)
    {
        bool hadConnection = false;
        ulong disconnectedAddress = 0;

        BluetoothLEDevice? devToDispose = null;
        CancellationTokenSource? ctsToCancel = null;
        TaskCompletionSource<bool>? openTcsToCancel = null;
        long disconnectAudioEpoch;

        lock (_stateLock)
        {
            if (expectedDevice != null && _connectedDevice != expectedDevice ||
                expectedConnectionGeneration.HasValue && expectedConnectionGeneration != _connectionGeneration)
                return;
            disconnectedAddress = _connectedDevice?.BluetoothAddress ?? (ulong)Volatile.Read(ref _deviceAddress);
            _connectionGeneration++;
            _sessionGeneration++;
            _activeOpeningOperationId++;
            Interlocked.Increment(ref _audioGeneration);
            disconnectAudioEpoch = Interlocked.Increment(ref _audioPlayerEpoch);
            ctsToCancel = _connectionCts;
            _connectionCts = null;
            openTcsToCancel = _audioStartTcs;
            _audioStartTcs = null;

            _sessionState = BluetoothSessionState.Idle;
            _canceledVoiceOpen = null;
            StopKeepaliveTimer();
            StopSessionWatchdogTimer();
            _smartToggle.Reset();
            CancelSmartToggleReopenTimer();
            ClearHostMicrophoneOpenRequestLocked();
            _prefersCaptureModeMicrophoneOpen = false;
            _hostOpenedStream = false;
            if (_voiceSessionStartedEmitted)
            {
                _voiceSessionStartedEmitted = false;
                EndVoiceSession(disconnectedAddress);
            }
            else
            {
                _voiceArbiter?.Release(this);
            }

            if (_connectedDevice != null)
            {
                hadConnection = true;
                devToDispose = _connectedDevice;
                _connectedDevice.ConnectionStatusChanged -= OnDeviceConnectionStatusChanged;
                _connectedDevice = null;
            }

            if (_audioCharacteristic != null)
            {
                try { _audioCharacteristic.ValueChanged -= OnAudioValueChanged; } catch { }
                _audioCharacteristic = null;
            }

            if (_controlCharacteristic != null)
            {
                try { _controlCharacteristic.ValueChanged -= OnControlValueChanged; } catch { }
                _controlCharacteristic = null;
            }

            if (_batteryCharacteristic != null)
            {
                try { _batteryCharacteristic.ValueChanged -= _batteryLevelChangedHandler!; } catch { }
                _batteryLevelChangedHandler = null;
                _batteryCharacteristic = null;
            }

            if (_batteryService != null)
            {
                try { _batteryService.Dispose(); } catch { }
                _batteryService = null;
            }

            _batteryLevel = -1;

            if (_vendorTvControlCharacteristic != null)
            {
                try { _vendorTvControlCharacteristic.ValueChanged -= _vendorTvControlChangedHandler!; } catch { }
                _vendorTvControlChangedHandler = null;
                _vendorTvControlCharacteristic = null;
            }

            if (_vendorTvControlService != null)
            {
                try { _vendorTvControlService.Dispose(); } catch { }
                _vendorTvControlService = null;
            }

            _vendorTvControlSubscriptionAttempted = false;

            if (_gattService != null)
            {
                try { _gattService.Dispose(); } catch { }
                _gattService = null;
            }

            _txCharacteristic = null;
            _capabilities = null;
            _currentSessionId = null;
            IsReady = false;
            _lastEndedSessionId = null;
            _lastVoiceStopAtMs = null;
            _audioStopReceived = false;
            ConnectedDeviceContainerId = null;
            ConnectedDeviceInformation = null;
            ConnectedEtwAttributeFilter = default;
            _capabilitiesTcs?.TrySetCanceled();
            _audioStopTcs?.TrySetCanceled();
        }

        // ConnectAsync resets the manager through this method before every attempt, so an
        // unconditional "Disconnect initiated" line made a fresh connect look like a dropped
        // link. Only report a teardown when there was something to tear down.
        if (hadConnection)
        {
            AppLogger.Info($"Disconnect initiated: cleaning up Bluetooth connection and audio resources (addr=0x{disconnectedAddress:X12})", "BluetoothManager");
        }
        else
        {
            AppLogger.Debug("Disconnect called with no active connection; nothing to tear down", "BluetoothManager");
        }

        try { ctsToCancel?.Cancel(); } catch { }
        ctsToCancel?.Dispose();
        openTcsToCancel?.TrySetResult(false);

        lock (_audioPlayerGate)
        {
            if (Volatile.Read(ref _audioPlayerEpoch) == disconnectAudioEpoch)
            {
                _audioPlayer.Stop();
            }
        }

        PublishVoiceNotifications();

        if (hadConnection || reportAttemptFailure)
        {
            ConnectionStatusChanged?.Invoke(disconnectedAddress, false, disconnectReason ?? string.Empty);
        }

        devToDispose?.Dispose();
    }

    // Call with _stateLock held. If startup queues AudioOutputFailed, the
    // caller must call PublishVoiceNotifications after leaving the outermost lock.
    private bool TryStartAudio()
    {
        if (_voiceArbiter?.TryAcquire(this) == false)
        {
            AppLogger.Info($"Ignoring voice from '{ConnectedDeviceName}': another session owns the microphone", "BluetoothManager");
            return false;
        }
        bool started = false;
        try
        {
            Interlocked.Increment(ref _audioPlayerEpoch);
            if (StartAudioHandlerForTest is { } testStartHandler)
            {
                started = testStartHandler();
            }
            else
            {
                lock (_audioPlayerGate)
                {
                    started = _audioPlayer.Start(waitForShortcut: true);
                }
            }
            if (!started)
            {
                ulong address = CurrentEventAddress;
                _voiceNotifications.Enqueue(() => AudioOutputFailed?.Invoke(address, AppLocalization.Get("Platform_Audio_CableNotReady")));
            }
            return started;
        }
        finally
        {
            if (!started) _voiceArbiter?.Release(this);
        }
    }

    private void EndVoiceSession(ulong bluetoothAddress)
    {
        _voiceArbiter?.Release(this);
        _voiceNotifications.Enqueue(() => VoiceSessionEnded?.Invoke(bluetoothAddress));
    }

    private void QueueVoiceStarted(ulong address, TaskCompletionSource<bool>? confirmation = null)
    {
        int connection = _connectionGeneration;
        int session = _sessionGeneration;
        _voiceNotifications.Enqueue(() =>
        {
            bool isCurrent;
            lock (_stateLock)
            {
                isCurrent = connection == _connectionGeneration && session == _sessionGeneration &&
                    _sessionState == BluetoothSessionState.Streaming;
            }

            try
            {
                if (isCurrent) VoiceSessionStarted?.Invoke(address);
            }
            finally
            {
                confirmation?.TrySetResult(isCurrent);
            }
        });
    }

    // State changes enqueue under _stateLock. A single caller publishes them in
    // FIFO order after leaving the lock, including events queued by subscribers.
    private void PublishVoiceNotifications()
    {
        if (Monitor.IsEntered(_stateLock)) return;
        lock (_stateLock)
        {
            if (_publishingVoiceNotifications || _voiceNotifications.Count == 0) return;
            _publishingVoiceNotifications = true;
        }

        while (true)
        {
            Action notify;
            lock (_stateLock)
            {
                if (!_voiceNotifications.TryDequeue(out notify!))
                {
                    _publishingVoiceNotifications = false;
                    return;
                }
            }

            try { notify(); }
            catch (Exception ex)
            {
                AppLogger.Error("Voice event subscriber failed", ex, "BluetoothManager");
            }
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _audioPlayer.PlaybackRecoveryFailed -= OnAudioPlayerRecoveryFailed;
        StopScanning();
        _watcher.Received -= OnAdvertisementReceived;
        Disconnect();
        _audioChannel.Writer.TryComplete();
        try { _audioWorkerTask.Wait(2000); } catch { }
        lock (_audioLock)
        {
            lock (_audioPlayerGate)
            {
                _audioPlayer.Dispose();
            }
        }
    }
}
