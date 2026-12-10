// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.Collections.Concurrent;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using RemoteBuddy.Core.Models;
using RemoteBuddy.Core.Bluetooth;
using RemoteBuddy.Core.Diagnostics;
using RemoteBuddy.Core.Protocols;
using RemoteBuddy.Core.Remotes;
using RemoteBuddy.Platform.Windows.Bluetooth;
using Xunit;

namespace RemoteBuddy.Tests;

public class G9N9NSmartToggleTests
{
    [Fact]
    public void ShortPress_TriggersReopen_AndEntersHandsFreeActive()
    {
        var session = new G9N9NSmartToggleSession();
        Assert.Equal(G9N9NSmartToggleSession.Phase.Idle, session.CurrentPhase);

        long startMs = 1000;
        session.BeginPhysicalPress(startMs);
        Assert.Equal(G9N9NSmartToggleSession.Phase.PhysicalPressed, session.CurrentPhase);
        Assert.True(session.IsActive);

        // Released at 300ms (< 700ms hold threshold)
        long releaseMs = startMs + 300;
        bool shouldReopen = session.ShouldReopenOnPhysicalStop(isRemoteStop: true, localCloseRequested: false, releaseMs);
        Assert.True(shouldReopen);

        ulong reopenGen = session.EnterAwaitingReopen();
        Assert.Equal(G9N9NSmartToggleSession.Phase.AwaitingReopen, session.CurrentPhase);
        Assert.True(session.IsAwaitingReopen);
        Assert.Equal(session.Generation, reopenGen);

        // Remote responds with AudioStart
        var activeGen = session.EnterHandsFreeActive();
        Assert.NotNull(activeGen);
        Assert.Equal(G9N9NSmartToggleSession.Phase.HandsFreeActive, session.CurrentPhase);
        Assert.True(session.IsHandsFreeActive);
    }

    [Fact]
    public void LongPress_BehavesAsHoldToTalk_DoesNotReopen()
    {
        var session = new G9N9NSmartToggleSession();
        long startMs = 1000;
        session.BeginPhysicalPress(startMs);

        // Released at 1200ms (> 700ms hold threshold)
        long releaseMs = startMs + 1200;
        bool shouldReopen = session.ShouldReopenOnPhysicalStop(isRemoteStop: true, localCloseRequested: false, releaseMs);
        Assert.False(shouldReopen);

        session.Reset();
        Assert.Equal(G9N9NSmartToggleSession.Phase.Idle, session.CurrentPhase);
        Assert.False(session.IsActive);
    }

    [Theory]
    [InlineData(699, 0x011B, true, true, false, true)]
    [InlineData(700, 0x011B, false, true, false, false)]
    [InlineData(999, 0x011B, false, true, false, false)]
    [InlineData(1000, 0x011B, false, true, false, true)]
    [InlineData(1290, 0x011B, false, true, false, true)]
    [InlineData(1500, 0x011B, false, true, false, true)]
    [InlineData(1501, 0x011B, false, true, false, false)]
    [InlineData(1290, 0x011B, true, true, false, false)]
    [InlineData(1290, 0x0110, false, true, false, false)]
    [InlineData(1290, null, false, true, false, false)]
    [InlineData(1290, 0x011B, false, false, false, false)]
    [InlineData(1290, 0x011B, false, true, true, false)]
    public void DelayedTap_ReopensOnlyForMatchingFirmwareWithoutAudio(
        long elapsed, int? hidVersion, bool receivedAudio, bool isRemoteStop, bool localCloseRequested, bool expected)
    {
        var session = new G9N9NSmartToggleSession();
        session.BeginPhysicalPress(5000);
        if (receivedAudio) session.RecordAudioPacket();

        bool reopened = session.TryBeginReopenOnPhysicalStop(
            isRemoteStop, localCloseRequested, 5000 + elapsed, out _, out _, (ushort?)hidVersion);

        Assert.Equal(expected, reopened);
        Assert.Equal(expected, session.IsAwaitingReopen);
    }

    [Fact]
    public void DelayedTap_AudioFromPreviousPressDoesNotPreventReopen()
    {
        var session = new G9N9NSmartToggleSession();
        session.BeginPhysicalPress(1000);
        session.RecordAudioPacket();
        session.BeginPhysicalPress(5000);

        Assert.True(session.RecordShortReleaseDuringPreparation(true, false, 6290, 0x011B));
        Assert.True(session.ShouldReopenOnPhysicalStop(true, false, 6600, 0x011B));
    }

    [Fact]
    public void SecondPressDuringHandsFree_RequestsClose()
    {
        var session = new G9N9NSmartToggleSession();
        session.BeginPhysicalPress(1000);
        session.EnterAwaitingReopen();
        session.EnterHandsFreeActive();

        Assert.True(session.IsHandsFreeActive);
        Assert.True(session.ShouldStopOnRemoteOpenRequest());

        var closeGen = session.EnterClosing();
        Assert.NotNull(closeGen);
        Assert.Equal(G9N9NSmartToggleSession.Phase.Closing, session.CurrentPhase);
        Assert.True(session.IsClosing);
    }

    [Fact]
    public void PreparationRelease_PreservesShortPressState()
    {
        var session = new G9N9NSmartToggleSession();
        long start = 5000;
        session.BeginPhysicalPress(start);

        // Record early release during audio pipeline preparation (200ms)
        bool recorded = session.RecordShortReleaseDuringPreparation(isRemoteStop: true, localCloseRequested: false, start + 200);
        Assert.True(recorded);
        Assert.True(session.IsAwaitingReopenWithPendingPreparationRelease);

        // When physical stop later arrives, should still reopen
        bool shouldReopen = session.ShouldReopenOnPhysicalStop(isRemoteStop: true, localCloseRequested: false, start + 250);
        Assert.True(shouldReopen);
    }

    [Fact]
    public void VoiceButtonMode_HoldToTalk_DisablesSmartToggleEligibility()
    {
        using var manager = new WinRtBluetoothManager();
        manager.ConnectedDeviceNameOverride = "Chromecast Remote";

        manager.VoiceButtonMode = G9N9NVoiceButtonMode.SmartToggle;
        Assert.True(manager.IsSmartToggleEligible());

        manager.VoiceButtonMode = G9N9NVoiceButtonMode.HoldToTalk;
        Assert.False(manager.IsSmartToggleEligible());
    }

    [Fact]
    public void G9N9NSmartToggleSession_ConcurrentTransitions_MaintainsPhaseConsistency()
    {
        var session = new G9N9NSmartToggleSession();
        var exceptions = new System.Collections.Concurrent.ConcurrentBag<Exception>();

        Parallel.For(0, 500, i =>
        {
            try
            {
                long now = i * 10;
                session.BeginPhysicalPress(now);
                _ = session.RecordShortReleaseDuringPreparation(true, false, now + 100);
                _ = session.ShouldReopenOnPhysicalStop(true, false, now + 200);
                _ = session.EnterAwaitingReopen();
                _ = session.EnterHandsFreeActive();
                _ = session.ShouldStopOnRemoteOpenRequest();
                _ = session.ShouldStopOnRemoteAudioStart(0x03, 1, 2);
                _ = session.EnterClosing();
                session.Reset();
            }
            catch (Exception ex)
            {
                exceptions.Add(ex);
            }
        });

        Assert.Empty(exceptions);
        Assert.True(Enum.IsDefined(session.CurrentPhase));
        Assert.True(session.Generation > 0);
        session.Reset();
        Assert.Equal(G9N9NSmartToggleSession.Phase.Idle, session.CurrentPhase);
    }

    [Fact]
    public void G9N9NSmartToggleSession_PhaseGuardsAndNullSessionId_AreSafe()
    {
        var session = new G9N9NSmartToggleSession();

        // EnterAwaitingReopen must reject non-PhysicalPressed phases
        Assert.Equal(0UL, session.EnterAwaitingReopen());
        Assert.Equal(G9N9NSmartToggleSession.Phase.Idle, session.CurrentPhase);

        // Atomic TryBeginReopenOnPhysicalStop transitions in one step
        session.BeginPhysicalPress(1000);
        Assert.True(session.TryBeginReopenOnPhysicalStop(isRemoteStop: true, localCloseRequested: false, 1200, out ulong gen));
        Assert.True(gen >= 2);
        Assert.Equal(G9N9NSmartToggleSession.Phase.AwaitingReopen, session.CurrentPhase);

        // Null activeSessionId with non-0x03 interaction must not falsely stop HandsFreeActive
        Assert.NotNull(session.EnterHandsFreeActive());
        Assert.False(session.ShouldStopOnRemoteAudioStart(interaction: 0x01, activeSessionId: null, incomingSessionId: 5));
        Assert.True(session.ShouldStopOnRemoteAudioStart(interaction: 0x01, activeSessionId: 1, incomingSessionId: 5));
    }

    [Fact]
    public async Task Draining_TrailingStartSearchAndHostAudioStop_DoesNotTriggerPhantomReopenOrLockout()
    {
        using var manager = new WinRtBluetoothManager();
        manager.ConnectedDeviceNameOverride = "Chromecast Remote";
        manager.VoiceButtonMode = G9N9NVoiceButtonMode.SmartToggle;
        manager.SetSessionStateForTest(
            BluetoothSessionState.Streaming,
            sessionId: 0,
            smartTogglePhase: G9N9NSmartToggleSession.Phase.HandsFreeActive);

        // Second voice press initiates stop: AudioStart(SessionId=104) while HandsFreeActive -> Closing & Draining
        manager.HandleControlPacketForTest([ATVVProtocol.OpcodeAudioStart, 0x03, 0x02, 104]);
        Assert.Equal(BluetoothSessionState.Draining, manager.SessionStateForTest);
        Assert.Equal(G9N9NSmartToggleSession.Phase.Closing, manager.SmartTogglePhaseForTest);

        // 1ms later, StartSearch(0x08) arrives while Draining: must NOT re-arm PhysicalPressed
        manager.HandleControlPacketForTest([ATVVProtocol.OpcodeStartSearch]);
        Assert.Equal(G9N9NSmartToggleSession.Phase.Closing, manager.SmartTogglePhaseForTest);

        // Host close ACK AudioStop(Reason=0x00) arrives while Draining: must NOT trigger AwaitingReopen
        manager.HandleControlPacketForTest([ATVVProtocol.OpcodeAudioStop, 0x00]);
        Assert.Equal(G9N9NSmartToggleSession.Phase.Closing, manager.SmartTogglePhaseForTest);

        // Once Draining settles to Idle, StopVoiceSessionAsync/AudioStop resets any Closing phase cleanly
        manager.SetSessionStateForTest(BluetoothSessionState.Idle, sessionId: 0);
        await manager.StopVoiceSessionAsync();
        Assert.Equal(G9N9NSmartToggleSession.Phase.Idle, manager.SmartTogglePhaseForTest);
    }

    [Fact]
    public async Task StopVoiceSessionAsync_WhenIdle_HealsStuckSmartTogglePhase()
    {
        using var manager = new WinRtBluetoothManager();
        manager.ConnectedDeviceNameOverride = "Chromecast Remote";
        manager.VoiceButtonMode = G9N9NVoiceButtonMode.SmartToggle;
        manager.SetSessionStateForTest(
            BluetoothSessionState.Idle,
            sessionId: 0,
            smartTogglePhase: G9N9NSmartToggleSession.Phase.HandsFreeActive);

        bool stopped = await manager.StopVoiceSessionAsync();
        Assert.False(stopped);
        Assert.Equal(G9N9NSmartToggleSession.Phase.Idle, manager.SmartTogglePhaseForTest);

        // Also ensure AudioStart / StartSearch while Idle never stay stuck in HandsFreeActive
        manager.SetSessionStateForTest(
            BluetoothSessionState.Idle,
            sessionId: 0,
            smartTogglePhase: G9N9NSmartToggleSession.Phase.HandsFreeActive);
        manager.HandleControlPacketForTest([ATVVProtocol.OpcodeStartSearch]);
        Assert.NotEqual(G9N9NSmartToggleSession.Phase.HandsFreeActive, manager.SmartTogglePhaseForTest);
    }

    [Theory]
    [InlineData((byte)0x00, G9N9NSmartToggleSession.Phase.Idle)]
    [InlineData((byte)0x02, G9N9NSmartToggleSession.Phase.AwaitingReopen)]
    public void AudioStop_OnlyPhysicalReleaseTriggersSmartToggleReopen(
        byte reason, G9N9NSmartToggleSession.Phase expected)
    {
        using var manager = new WinRtBluetoothManager();
        manager.ConnectedDeviceNameOverride = "Chromecast Remote";
        manager.VoiceButtonMode = G9N9NVoiceButtonMode.SmartToggle;

        manager.SetSessionStateForTest(
            BluetoothSessionState.Streaming,
            sessionId: 103,
            smartTogglePhase: G9N9NSmartToggleSession.Phase.PhysicalPressed);

        // Each reason gets a fresh manager. The host-close path drains
        // asynchronously and can reset a later session on the same test instance.
        manager.HandleControlPacketForTest([ATVVProtocol.OpcodeAudioStop, reason]);
        Assert.Equal(expected, manager.SmartTogglePhaseForTest);
    }

    [Theory]
    [InlineData(0x00, G9N9NSmartToggleSession.Phase.HandsFreeActive)]
    [InlineData(0x03, G9N9NSmartToggleSession.Phase.Closing)]
    public void SmartToggle_AudioStartWhileAwaitingReopen_DistinguishesPhysicalVoicePress(
        byte interaction, G9N9NSmartToggleSession.Phase expected)
    {
        using var manager = new WinRtBluetoothManager { ConnectedDeviceNameOverride = "Chromecast Remote" };
        var releaseClose = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var closedSessions = new List<byte>();
        manager.SendClosePacketHandlerForTest = session =>
        {
            closedSessions.Add(session);
            return releaseClose.Task;
        };
        manager.SetSessionStateForTest(BluetoothSessionState.Streaming, 103,
            G9N9NSmartToggleSession.Phase.AwaitingReopen);

        try
        {
            manager.HandleControlPacketForTest([ATVVProtocol.OpcodeAudioStart, interaction, 0x02, 104]);

            Assert.Equal(expected, manager.SmartTogglePhaseForTest);
            if (interaction == 0x03)
            {
                Assert.Equal(new byte[] { 104, 103 }, closedSessions);
                Assert.Equal(BluetoothSessionState.Draining, manager.SessionStateForTest);
            }
            else
            {
                Assert.Empty(closedSessions);
                Assert.Equal(BluetoothSessionState.Streaming, manager.SessionStateForTest);
            }
        }
        finally
        {
            releaseClose.TrySetResult();
        }
    }

    [Theory]
    [InlineData(BluetoothSessionState.Opening)]
    [InlineData(BluetoothSessionState.Streaming)]
    public void SmartToggle_ReopenRejectsUnsupportedCodec(BluetoothSessionState state)
    {
        using var manager = new WinRtBluetoothManager
        {
            ConnectedDeviceNameOverride = "Chromecast Remote"
        };
        manager.SetSessionStateForTest(state, 103, G9N9NSmartToggleSession.Phase.PhysicalPressed);
        manager.HandleControlPacketForTest([ATVVProtocol.OpcodeAudioStop, 0x02]);
        Assert.Equal(G9N9NSmartToggleSession.Phase.AwaitingReopen, manager.SmartTogglePhaseForTest);

        object stateLock = typeof(WinRtBluetoothManager).GetField("_stateLock",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(manager)!;
        var closes = new List<(byte Session, bool LockHeld)>();
        manager.SendClosePacketHandlerForTest = session =>
        {
            closes.Add((session, Monitor.IsEntered(stateLock)));
            return Task.CompletedTask;
        };
        // 0x01 is a valid 8 kHz codec (ZTKA-IR57); 0x03 is genuinely unsupported.
        manager.HandleControlPacketForTest([ATVVProtocol.OpcodeAudioStart, 0x01, 0x03, 104]);

        Assert.Equal([((byte)104, false)], closes);
        Assert.Equal(BluetoothSessionState.Idle, manager.SessionStateForTest);
        Assert.Equal(G9N9NSmartToggleSession.Phase.Idle, manager.SmartTogglePhaseForTest);
    }

    [Fact]
    public async Task WinRtBluetoothManager_LateCloseCannotWriteToReplacementSession()
    {
        using var manager = new WinRtBluetoothManager();
        var writes = new List<byte>();
        manager.SendClosePacketHandlerForTest = session =>
        {
            writes.Add(session);
            return Task.CompletedTask;
        };

        manager.Disconnect();
        manager.SetSessionStateForTest(BluetoothSessionState.Streaming, sessionId: 42);
        await manager.SendClosePacketAsync(41, connection: 0, session: 0);
        await manager.SendClosePacketAsync(41, connection: 1, session: 0);
        await manager.SendClosePacketAsync(42, connection: 1, session: 1);

        Assert.Equal([(byte)42], writes);
        Assert.Equal(BluetoothSessionState.Streaming, manager.SessionStateForTest);
    }

    [Fact]
    public async Task WinRtBluetoothManager_LateOpenWriteFailure_PreservesAcknowledgedVoiceSession()
    {
        var arbiter = new VoiceSessionArbiter();
        using var manager = new WinRtBluetoothManager(arbiter);
        Assert.True(arbiter.TryAcquire(manager));
        manager.SetSessionStateForTest(BluetoothSessionState.Opening);
        var opening = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        typeof(WinRtBluetoothManager).GetField("_audioStartTcs",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.SetValue(manager, opening);
        var events = new List<string>();
        var lockStates = new List<bool>();
        object stateLock = typeof(WinRtBluetoothManager).GetField("_stateLock",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(manager)!;
        manager.VoiceSessionStarted += _ => { events.Add("start"); lockStates.Add(Monitor.IsEntered(stateLock)); };
        manager.VoiceSessionEnded += _ => { events.Add("end"); lockStates.Add(Monitor.IsEntered(stateLock)); };

        manager.HandleControlPacketForTest([ATVVProtocol.OpcodeAudioStart, 0x03, 0x02, 104]);
        Assert.True(await opening.Task.WaitAsync(TimeSpan.FromSeconds(1)));
        Assert.True(manager.HandleMicrophoneOpenWriteFailure(0, 0, opening));
        Assert.Equal(BluetoothSessionState.Streaming, manager.SessionStateForTest);
        Assert.Same(manager, arbiter.Owner);
        Assert.Equal(["start"], events);

        manager.Disconnect();
        Assert.Equal(["start", "end"], events);
        Assert.Equal([false, false], lockStates);
        Assert.Null(arbiter.Owner);
        Assert.False(manager.HandleMicrophoneOpenWriteFailure(0, 0, opening));

        manager.SetSessionStateForTest(BluetoothSessionState.Opening);
        typeof(WinRtBluetoothManager).GetMethod("ProcessControlPacket",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .Invoke(manager, [new byte[] { ATVVProtocol.OpcodeAudioStart, 0x03, 0x02, 104 }, 0, 0, (byte)0x02]);
        Assert.Equal(["start", "end"], events);
    }

    [Fact]
    public async Task WinRtBluetoothManager_CanceledOpenRejectsOnlyOriginalResponseWithoutAudioStop()
    {
        using var manager = new WinRtBluetoothManager();
        manager.SetSessionStateForTest(BluetoothSessionState.Opening);
        Assert.True(await manager.StopVoiceSessionAsync());
        long now = Environment.TickCount64;

        Assert.True(manager.ShouldRejectCanceledOpen(104, hasSessionId: true, now));
        Assert.False(manager.ShouldRejectCanceledOpen(105, hasSessionId: true, now));
        Assert.True(manager.ShouldRejectCanceledOpen(104, hasSessionId: true, now));
        Assert.False(manager.ShouldRejectCanceledOpen(104, hasSessionId: true, now + 3000));
    }

    [Fact]
    public async Task WinRtBluetoothManager_CanceledOneByteOpenDoesNotRejectAnotherPress()
    {
        using var manager = new WinRtBluetoothManager();
        manager.SetSessionStateForTest(BluetoothSessionState.Opening);
        Assert.True(await manager.StopVoiceSessionAsync());
        long now = Environment.TickCount64;

        Assert.True(manager.ShouldRejectCanceledOpen(0, hasSessionId: false, now));
        Assert.False(manager.ShouldRejectCanceledOpen(0, hasSessionId: false, now));
    }

    [Fact]
    public async Task WinRtBluetoothManager_CancelOpening_DistinguishesMissingSessionIdFromSessionIdZero()
    {
        if (!OperatingSystem.IsWindows()) return;

        // 1. Missing SessionId (null) during Opening must NOT send MIC_CLOSE immediately;
        // a late AudioStart(SessionId=0) after cancellation must still receive MIC_CLOSE(0).
        using (var managerMissing = new WinRtBluetoothManager())
        {
            var sentCloseIds = new ConcurrentQueue<byte>();
            var lateCloseTcs = new TaskCompletionSource<byte>(TaskCreationOptions.RunContinuationsAsynchronously);
            managerMissing.SendClosePacketHandlerForTest = id =>
            {
                sentCloseIds.Enqueue(id);
                lateCloseTcs.TrySetResult(id);
                return Task.CompletedTask;
            };
            managerMissing.SetSessionStateForTest(BluetoothSessionState.Opening, sessionId: null);

            bool stopped = await managerMissing.StopVoiceSessionAsync();
            Assert.True(stopped);
            Assert.Equal(BluetoothSessionState.Idle, managerMissing.SessionStateForTest);
            Assert.Empty(sentCloseIds);

            managerMissing.HandleControlPacketForTest([ATVVProtocol.OpcodeAudioStart, 0x03, 0x02, 0x00]);
            Assert.Equal((byte)0, await lateCloseTcs.Task.WaitAsync(TimeSpan.FromSeconds(2)));
        }

        // 2. Received SessionId == 0 during Opening IS a valid session ID and MUST send MIC_CLOSE(0).
        using (var managerZero = new WinRtBluetoothManager())
        {
            var closeTcs = new TaskCompletionSource<byte>(TaskCreationOptions.RunContinuationsAsynchronously);
            managerZero.SendClosePacketHandlerForTest = id =>
            {
                closeTcs.TrySetResult(id);
                return Task.CompletedTask;
            };
            managerZero.SetSessionStateForTest(BluetoothSessionState.Opening, sessionId: 0);

            bool stopped = await managerZero.StopVoiceSessionAsync();
            Assert.True(stopped);
            Assert.Equal(BluetoothSessionState.Idle, managerZero.SessionStateForTest);
            Assert.Equal((byte)0, await closeTcs.Task.WaitAsync(TimeSpan.FromSeconds(2)));
        }
    }

    private static WinRtBluetoothManager CreateReadyBluetoothManager(
        string deviceName,
        Func<long> tickProvider,
        G9N9NVoiceButtonMode voiceButtonMode = G9N9NVoiceButtonMode.SmartToggle)
    {
        var manager = new WinRtBluetoothManager
        {
            ConnectedDeviceNameOverride = deviceName,
            VoiceButtonMode = voiceButtonMode,
            StartAudioHandlerForTest = () => true,
            TickCountProviderForTest = tickProvider
        };
        typeof(WinRtBluetoothManager).GetProperty(nameof(WinRtBluetoothManager.IsReady))!
            .SetValue(manager, true);
        return manager;
    }

    [Fact]
    public void G9N9NSmartToggleSession_RecordAudioStart_AnchorsOnlyUnpublishedPhysicalPress()
    {
        var session = new G9N9NSmartToggleSession();

        // No-op while Idle
        session.RecordAudioStart(1400);
        Assert.Equal(-1, session.GetPhysicalPressElapsedMs(1500));

        // Updates start timestamp while PhysicalPressed before release
        session.BeginPhysicalPress(1000);
        session.RecordAudioStart(1400);
        Assert.Equal(500, session.GetPhysicalPressElapsedMs(1900));
        Assert.True(session.ShouldReopenOnPhysicalStop(isRemoteStop: true, localCloseRequested: false, nowMs: 1900));

        // Once released during preparation, RecordAudioStart must not overwrite start timestamp
        Assert.True(session.RecordShortReleaseDuringPreparation(isRemoteStop: true, localCloseRequested: false, nowMs: 1850));
        session.RecordAudioStart(1800);
        Assert.Equal(450, session.GetPhysicalPressElapsedMs(2500));

        // No-op in AwaitingReopen, HandsFreeActive, and Closing
        Assert.NotEqual(0UL, session.EnterAwaitingReopen());
        session.RecordAudioStart(2600);
        Assert.NotNull(session.EnterHandsFreeActive());
        session.RecordAudioStart(2700);
        Assert.NotNull(session.EnterClosing());
        session.RecordAudioStart(2800);
        Assert.Equal(G9N9NSmartToggleSession.Phase.Closing, session.CurrentPhase);
    }

    [Fact]
    public async Task DirectAudioStart_ShortTap_ReopensHandsFreeAndSecondPressStops()
    {
        long now = 1000;
        using var manager = CreateReadyBluetoothManager("Chromecast Remote", () => now);
        var reopenPackets = new ConcurrentQueue<byte[]>();
        var reopenTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        manager.SendReopenPacketHandlerForTest = packet =>
        {
            reopenPackets.Enqueue(packet);
            reopenTcs.TrySetResult(true);
            return Task.FromResult(GattCommunicationStatus.Success);
        };
        var releaseClose = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var closedSessions = new ConcurrentQueue<byte>();
        manager.SendClosePacketHandlerForTest = session =>
        {
            closedSessions.Enqueue(session);
            return releaseClose.Task;
        };

        var events = new List<string>();
        manager.VoiceButtonPressed += _ => events.Add("button");
        manager.VoiceSessionStarted += _ => events.Add("start");
        manager.VoiceSessionEnded += _ => events.Add("end");

        try
        {
            // 1. Direct AudioStart (0x04) without prior StartSearch (0x08), e.g., G9N9N A3 / FW 26.0
            manager.HandleControlPacketForTest([ATVVProtocol.OpcodeAudioStart, 0x03, 0x02, 0x5F]);
            Assert.Equal(BluetoothSessionState.Streaming, manager.SessionStateForTest);
            Assert.Equal(G9N9NSmartToggleSession.Phase.PhysicalPressed, manager.SmartTogglePhaseForTest);
            Assert.Equal(["button", "start"], events);

            // 2. Short tap release (+282ms): AudioStop(0x02) -> AwaitingReopen, sends MIC_OPEN (0x0C 0x00)
            now = 1282;
            manager.HandleControlPacketForTest([ATVVProtocol.OpcodeAudioStop, 0x02]);
            Assert.True(await reopenTcs.Task.WaitAsync(TimeSpan.FromSeconds(2)));
            Assert.Equal(G9N9NSmartToggleSession.Phase.AwaitingReopen, manager.SmartTogglePhaseForTest);
            Assert.Equal(BluetoothSessionState.Streaming, manager.SessionStateForTest);
            Assert.True(reopenPackets.TryDequeue(out byte[]? reopenPacket));
            Assert.Equal(new byte[] { 0x0C, 0x00 }, reopenPacket);
            Assert.Empty(reopenPackets);
            Assert.Equal(["button", "start"], events);

            // 3. Remote responds with 04 00 02 00 -> enters HandsFreeActive
            now = 1313;
            manager.HandleControlPacketForTest([ATVVProtocol.OpcodeAudioStart, 0x00, 0x02, 0x00]);
            Assert.Equal(G9N9NSmartToggleSession.Phase.HandsFreeActive, manager.SmartTogglePhaseForTest);
            Assert.Equal(BluetoothSessionState.Streaming, manager.SessionStateForTest);

            // 4. Second press sends direct AudioStart (04 03 02 60) -> Closing & Draining, closes 0x60 and 0x00
            now = 5000;
            manager.HandleControlPacketForTest([ATVVProtocol.OpcodeAudioStart, 0x03, 0x02, 0x60]);
            Assert.Equal(G9N9NSmartToggleSession.Phase.Closing, manager.SmartTogglePhaseForTest);
            Assert.Equal(BluetoothSessionState.Draining, manager.SessionStateForTest);
            Assert.Equal(new byte[] { 0x60, 0x00 }, closedSessions.ToArray());
        }
        finally
        {
            releaseClose.TrySetResult();
        }
    }

    [Fact]
    public async Task DirectAudioStart_LongHold_StopsWithoutReopen()
    {
        long now = 1000;
        using var manager = CreateReadyBluetoothManager("Chromecast Remote", () => now);
        var reopenPackets = new ConcurrentQueue<byte[]>();
        manager.SendReopenPacketHandlerForTest = packet =>
        {
            reopenPackets.Enqueue(packet);
            return Task.FromResult(GattCommunicationStatus.Success);
        };
        var closedTcs = new TaskCompletionSource<byte>(TaskCreationOptions.RunContinuationsAsynchronously);
        manager.SendClosePacketHandlerForTest = session =>
        {
            closedTcs.TrySetResult(session);
            return Task.CompletedTask;
        };

        manager.HandleControlPacketForTest([ATVVProtocol.OpcodeAudioStart, 0x03, 0x02, 0x61]);
        Assert.Equal(BluetoothSessionState.Streaming, manager.SessionStateForTest);
        Assert.Equal(G9N9NSmartToggleSession.Phase.PhysicalPressed, manager.SmartTogglePhaseForTest);

        // Held >= 700ms (3781ms): must NOT reopen
        now = 4781;
        manager.HandleControlPacketForTest([ATVVProtocol.OpcodeAudioStop, 0x02]);
        Assert.Equal(G9N9NSmartToggleSession.Phase.Idle, manager.SmartTogglePhaseForTest);
        Assert.Empty(reopenPackets);
        Assert.Equal((byte)0x61, await closedTcs.Task.WaitAsync(TimeSpan.FromSeconds(2)));
    }

    [Fact]
    public async Task DirectAudioStart_HoldToTalkMode_StopsImmediatelyOnShortRelease()
    {
        long now = 1000;
        using var manager = CreateReadyBluetoothManager(
            "Chromecast Remote",
            () => now,
            voiceButtonMode: G9N9NVoiceButtonMode.HoldToTalk);
        var reopenPackets = new ConcurrentQueue<byte[]>();
        manager.SendReopenPacketHandlerForTest = packet =>
        {
            reopenPackets.Enqueue(packet);
            return Task.FromResult(GattCommunicationStatus.Success);
        };
        var closedTcs = new TaskCompletionSource<byte>(TaskCreationOptions.RunContinuationsAsynchronously);
        manager.SendClosePacketHandlerForTest = session =>
        {
            closedTcs.TrySetResult(session);
            return Task.CompletedTask;
        };

        manager.HandleControlPacketForTest([ATVVProtocol.OpcodeAudioStart, 0x03, 0x02, 0x5F]);
        Assert.Equal(BluetoothSessionState.Streaming, manager.SessionStateForTest);
        Assert.Equal(G9N9NSmartToggleSession.Phase.Idle, manager.SmartTogglePhaseForTest);

        now = 1282;
        manager.HandleControlPacketForTest([ATVVProtocol.OpcodeAudioStop, 0x02]);
        Assert.Equal(G9N9NSmartToggleSession.Phase.Idle, manager.SmartTogglePhaseForTest);
        Assert.Empty(reopenPackets);
        Assert.Equal((byte)0x5F, await closedTcs.Task.WaitAsync(TimeSpan.FromSeconds(2)));
    }

    [Theory]
    [InlineData("T1-Remote", RemoteModelType.T1Remote)]
    [InlineData("小米蓝牙语音遥控器", RemoteModelType.XiaomiRC003)]
    public async Task DirectAudioStart_NonSmartToggleRemotes_AreUnaffected(string deviceName, RemoteModelType expectedModel)
    {
        long now = 1000;
        using var manager = CreateReadyBluetoothManager(deviceName, () => now);
        var reopenPackets = new ConcurrentQueue<byte[]>();
        manager.SendReopenPacketHandlerForTest = packet =>
        {
            reopenPackets.Enqueue(packet);
            return Task.FromResult(GattCommunicationStatus.Success);
        };
        var closedTcs = new TaskCompletionSource<byte>(TaskCreationOptions.RunContinuationsAsynchronously);
        manager.SendClosePacketHandlerForTest = session =>
        {
            closedTcs.TrySetResult(session);
            return Task.CompletedTask;
        };

        Assert.Equal(expectedModel, RemoteCatalog.DetectModelTypeByName(deviceName));
        Assert.False(manager.IsSmartToggleEligible());
        manager.HandleControlPacketForTest([ATVVProtocol.OpcodeAudioStart, 0x03, 0x02, 0x5F]);
        Assert.Equal(BluetoothSessionState.Streaming, manager.SessionStateForTest);
        Assert.Equal(G9N9NSmartToggleSession.Phase.Idle, manager.SmartTogglePhaseForTest);

        now = 1250;
        manager.HandleControlPacketForTest([ATVVProtocol.OpcodeAudioStop, 0x02]);
        Assert.Equal(G9N9NSmartToggleSession.Phase.Idle, manager.SmartTogglePhaseForTest);
        Assert.Empty(reopenPackets);
        Assert.Equal((byte)0x5F, await closedTcs.Task.WaitAsync(TimeSpan.FromSeconds(2)));
    }

    [Fact]
    public void DirectAudioStart_OnRequestInteraction0x00_DoesNotArmSmartToggle()
    {
        long now = 1000;
        using var manager = CreateReadyBluetoothManager("Chromecast Remote", () => now);

        manager.HandleControlPacketForTest([ATVVProtocol.OpcodeAudioStart, 0x00, 0x02, 0x00]);
        Assert.Equal(BluetoothSessionState.Streaming, manager.SessionStateForTest);
        Assert.Equal(G9N9NSmartToggleSession.Phase.Idle, manager.SmartTogglePhaseForTest);
    }

    [Fact]
    public async Task StartSearchThenAudioStart_UsesActualAudioStartTimeForThreshold()
    {
        // 1. Short tap with 400ms BLE RTT: 0x08 at 1000, AudioStart at 1400, AudioStop at 1900 (500ms audio, 900ms since 0x08) -> reopens
        long now = 1000;
        using (var manager = CreateReadyBluetoothManager("Chromecast Remote", () => now))
        {
            var reopenTcs = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
            manager.SendReopenPacketHandlerForTest = packet =>
            {
                reopenTcs.TrySetResult(packet);
                return Task.FromResult(GattCommunicationStatus.Success);
            };

            manager.HandleControlPacketForTest([ATVVProtocol.OpcodeStartSearch]);
            Assert.Equal(G9N9NSmartToggleSession.Phase.PhysicalPressed, manager.SmartTogglePhaseForTest);

            manager.SetSessionStateForTest(BluetoothSessionState.Opening);
            var openingTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            typeof(WinRtBluetoothManager).GetField("_audioStartTcs",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.SetValue(manager, openingTcs);

            now = 1400;
            manager.HandleControlPacketForTest([ATVVProtocol.OpcodeAudioStart, 0x03, 0x02, 0x24]);
            Assert.True(await openingTcs.Task.WaitAsync(TimeSpan.FromSeconds(1)));
            Assert.Equal(BluetoothSessionState.Streaming, manager.SessionStateForTest);

            now = 1900;
            manager.HandleControlPacketForTest([ATVVProtocol.OpcodeAudioStop, 0x02]);
            Assert.Equal(G9N9NSmartToggleSession.Phase.AwaitingReopen, manager.SmartTogglePhaseForTest);
            Assert.Equal(new byte[] { 0x0C, 0x00 }, await reopenTcs.Task.WaitAsync(TimeSpan.FromSeconds(2)));
        }

        // 2. Long hold with 400ms BLE RTT: 0x08 at 1000, AudioStart at 1400, AudioStop at 2150 (750ms audio) -> does NOT reopen
        now = 1000;
        using (var managerLong = CreateReadyBluetoothManager("Chromecast Remote", () => now))
        {
            var reopenPackets = new ConcurrentQueue<byte[]>();
            managerLong.SendReopenPacketHandlerForTest = packet =>
            {
                reopenPackets.Enqueue(packet);
                return Task.FromResult(GattCommunicationStatus.Success);
            };
            var closedTcs = new TaskCompletionSource<byte>(TaskCreationOptions.RunContinuationsAsynchronously);
            managerLong.SendClosePacketHandlerForTest = session =>
            {
                closedTcs.TrySetResult(session);
                return Task.CompletedTask;
            };

            managerLong.HandleControlPacketForTest([ATVVProtocol.OpcodeStartSearch]);
            managerLong.SetSessionStateForTest(BluetoothSessionState.Opening);
            var openingTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            typeof(WinRtBluetoothManager).GetField("_audioStartTcs",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.SetValue(managerLong, openingTcs);

            now = 1400;
            managerLong.HandleControlPacketForTest([ATVVProtocol.OpcodeAudioStart, 0x03, 0x02, 0x25]);
            Assert.True(await openingTcs.Task.WaitAsync(TimeSpan.FromSeconds(1)));

            now = 2150;
            managerLong.HandleControlPacketForTest([ATVVProtocol.OpcodeAudioStop, 0x02]);
            Assert.Equal(G9N9NSmartToggleSession.Phase.Idle, managerLong.SmartTogglePhaseForTest);
            Assert.Empty(reopenPackets);
            Assert.Equal((byte)0x25, await closedTcs.Task.WaitAsync(TimeSpan.FromSeconds(2)));
        }
    }

    [Fact]
    public async Task DirectAudioStart_A3_265_CaptureModeFallback_ReopensAddressesStreamZeroAndLatches()
    {
        long now = 1000;
        using var manager = CreateReadyBluetoothManager("Chromecast Remote", () => now);
        manager.CaptureModeFallbackDelayMsForTest = 25;

        var reopenPackets = new ConcurrentQueue<byte[]>();
        var firstOpenTcs = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        var fallbackOpenTcs = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        var latchedOpenTcs = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        int sendCount = 0;

        manager.SendReopenPacketHandlerForTest = packet =>
        {
            reopenPackets.Enqueue(packet);
            int n = Interlocked.Increment(ref sendCount);
            if (n == 1) firstOpenTcs.TrySetResult(packet);
            else if (n == 2) fallbackOpenTcs.TrySetResult(packet);
            else if (n == 3) latchedOpenTcs.TrySetResult(packet);
            return Task.FromResult(GattCommunicationStatus.Success);
        };

        var releaseClose = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var closedSessions = new ConcurrentQueue<byte>();
        manager.SendClosePacketHandlerForTest = session =>
        {
            closedSessions.Enqueue(session);
            return releaseClose.Task;
        };

        try
        {
            // 1. First short tap on A3 / 26.5: direct AudioStart (0x37) -> AudioStop(0x02) -> sends 0C 00
            manager.HandleControlPacketForTest([ATVVProtocol.OpcodeAudioStart, 0x03, 0x02, 0x37]);
            Assert.Equal(BluetoothSessionState.Streaming, manager.SessionStateForTest);
            Assert.Equal(G9N9NSmartToggleSession.Phase.PhysicalPressed, manager.SmartTogglePhaseForTest);

            now = 1250;
            manager.HandleControlPacketForTest([ATVVProtocol.OpcodeAudioStop, 0x02]);
            Assert.Equal(new byte[] { 0x0C, 0x00 }, await firstOpenTcs.Task.WaitAsync(TimeSpan.FromSeconds(2)));

            // 2. No answer to 0C 00 -> fallback timer fires and sends capture-mode 0C 01
            now = 2250;
            Assert.Equal(new byte[] { 0x0C, 0x01 }, await fallbackOpenTcs.Task.WaitAsync(TimeSpan.FromSeconds(2)));
            Assert.Equal(G9N9NSmartToggleSession.Phase.AwaitingReopen, manager.SmartTogglePhaseForTest);

            // 3. A3 / 26.5 answers 0C 01 with 04 03 02 38 within 250ms -> enters HandsFreeActive, latches capture mode, addresses stream 0x00
            now = 2290;
            manager.HandleControlPacketForTest([ATVVProtocol.OpcodeAudioStart, 0x03, 0x02, 0x38]);
            Assert.Equal(G9N9NSmartToggleSession.Phase.HandsFreeActive, manager.SmartTogglePhaseForTest);
            Assert.Equal(BluetoothSessionState.Streaming, manager.SessionStateForTest);
            Assert.True(manager.PrefersCaptureModeMicrophoneOpenForTest);
            Assert.Equal(ATVVProtocol.HostOpenedStreamId, manager.EffectiveMicrophoneCommandSessionIdForTest);

            // 4. Second press sends 04 03 02 39 -> closes 0x39 and host-opened stream 0x00 (not 0x38)
            now = 6000;
            manager.HandleControlPacketForTest([ATVVProtocol.OpcodeAudioStart, 0x03, 0x02, 0x39]);
            Assert.Equal(G9N9NSmartToggleSession.Phase.Closing, manager.SmartTogglePhaseForTest);
            Assert.Equal(BluetoothSessionState.Draining, manager.SessionStateForTest);
            Assert.Equal(new byte[] { 0x39, 0x00 }, closedSessions.ToArray());

            // 5. Next short tap on same connection uses 0C 01 immediately without retrying from 0C 00
            manager.SetSessionStateForTest(BluetoothSessionState.Idle);
            now = 9000;
            manager.HandleControlPacketForTest([ATVVProtocol.OpcodeAudioStart, 0x03, 0x02, 0x3A]);
            releaseClose.TrySetResult();
            now = 9200;
            manager.HandleControlPacketForTest([ATVVProtocol.OpcodeAudioStop, 0x02]);
            Assert.Equal(new byte[] { 0x0C, 0x01 }, await latchedOpenTcs.Task.WaitAsync(TimeSpan.FromSeconds(2)));

            // 6. Disconnect clears per-connection capture-mode latch
            manager.Disconnect();
            Assert.False(manager.PrefersCaptureModeMicrophoneOpenForTest);
        }
        finally
        {
            releaseClose.TrySetResult();
        }
    }

    [Fact]
    public async Task DirectAudioStart_PlaybackModeAnswer_CancelsCaptureFallbackAndKeepsPlaybackMode()
    {
        long now = 1000;
        using var manager = CreateReadyBluetoothManager("Chromecast Remote", () => now);
        manager.CaptureModeFallbackDelayMsForTest = 40;

        var sentPackets = new ConcurrentQueue<byte[]>();
        var firstOpenTcs = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        manager.SendReopenPacketHandlerForTest = packet =>
        {
            sentPackets.Enqueue(packet);
            firstOpenTcs.TrySetResult(packet);
            return Task.FromResult(GattCommunicationStatus.Success);
        };

        manager.HandleControlPacketForTest([ATVVProtocol.OpcodeAudioStart, 0x03, 0x02, 0x50]);
        now = 1200;
        manager.HandleControlPacketForTest([ATVVProtocol.OpcodeAudioStop, 0x02]);
        Assert.Equal(new byte[] { 0x0C, 0x00 }, await firstOpenTcs.Task.WaitAsync(TimeSpan.FromSeconds(2)));

        // Normal remote answers 0C 00 with 04 00 02 00 before fallback fires
        now = 1230;
        manager.HandleControlPacketForTest([ATVVProtocol.OpcodeAudioStart, 0x00, 0x02, 0x00]);
        Assert.Equal(G9N9NSmartToggleSession.Phase.HandsFreeActive, manager.SmartTogglePhaseForTest);

        // Wait past fallback delay to verify 0C 01 is never sent
        await Task.Delay(100);
        Assert.Single(sentPackets);
        Assert.False(manager.PrefersCaptureModeMicrophoneOpenForTest);
        Assert.Equal(ATVVProtocol.HostOpenedStreamId, manager.EffectiveMicrophoneCommandSessionIdForTest);
    }

    [Fact]
    public async Task HostInitiatedVoiceSession_A3_265_CaptureModeFallback_OpensLatchesAndAddressesStreamZero()
    {
        long now = 1000;
        using var manager = CreateReadyBluetoothManager("Chromecast Remote", () => now);
        manager.CaptureModeFallbackDelayMsForTest = 25;

        var firstOpenTcs = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        var fallbackOpenTcs = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondSessionOpenTcs = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        int sendCount = 0;

        manager.SendMicrophoneOpenPacketHandlerForTest = packet =>
        {
            int n = Interlocked.Increment(ref sendCount);
            if (n == 1) firstOpenTcs.TrySetResult(packet);
            else if (n == 2) fallbackOpenTcs.TrySetResult(packet);
            else if (n == 3) secondSessionOpenTcs.TrySetResult(packet);
            return Task.FromResult(GattCommunicationStatus.Success);
        };

        var closedSessions = new ConcurrentQueue<byte>();
        manager.SendClosePacketHandlerForTest = session =>
        {
            closedSessions.Enqueue(session);
            return Task.CompletedTask;
        };

        // 1. Initial host-initiated voice session (no prior smart toggle): sends 0C 00
        var startTask = manager.StartVoiceSessionAsync();
        Assert.Equal(new byte[] { 0x0C, 0x00 }, await firstOpenTcs.Task.WaitAsync(TimeSpan.FromSeconds(2)));

        // 2. No answer to 0C 00 -> fallback timer sends capture-mode 0C 01
        now = 2000;
        Assert.Equal(new byte[] { 0x0C, 0x01 }, await fallbackOpenTcs.Task.WaitAsync(TimeSpan.FromSeconds(2)));

        // 3. A3 / 26.5 answers 0C 01 with 04 03 02 44 within 250ms -> session starts, latches capture mode, addresses stream 0x00
        now = 2040;
        manager.HandleControlPacketForTest([ATVVProtocol.OpcodeAudioStart, 0x03, 0x02, 0x44]);
        Assert.True(await startTask.WaitAsync(TimeSpan.FromSeconds(2)));
        Assert.Equal(BluetoothSessionState.Streaming, manager.SessionStateForTest);
        Assert.True(manager.PrefersCaptureModeMicrophoneOpenForTest);
        Assert.Equal(ATVVProtocol.HostOpenedStreamId, manager.EffectiveMicrophoneCommandSessionIdForTest);

        // 4. Stopping the host-opened session closes stream 0x00 (not 0x44)
        var stopTask = manager.StopVoiceSessionAsync();
        manager.HandleControlPacketForTest([ATVVProtocol.OpcodeAudioStop, 0x00]);
        Assert.True(await stopTask.WaitAsync(TimeSpan.FromSeconds(2)));
        Assert.Equal(new byte[] { 0x00 }, closedSessions.ToArray());

        // 5. Subsequent host-initiated voice session on the same connection uses 0C 01 directly
        now = 5000;
        var secondStartTask = manager.StartVoiceSessionAsync();
        Assert.Equal(new byte[] { 0x0C, 0x01 }, await secondSessionOpenTcs.Task.WaitAsync(TimeSpan.FromSeconds(2)));
        now = 5040;
        manager.HandleControlPacketForTest([ATVVProtocol.OpcodeAudioStart, 0x03, 0x02, 0x45]);
        Assert.True(await secondStartTask.WaitAsync(TimeSpan.FromSeconds(2)));
        Assert.Equal(BluetoothSessionState.Streaming, manager.SessionStateForTest);
    }

    [Fact]
    public void SegmentRollover_StateTransitionsAndSecondPressGuards()
    {
        var session = new G9N9NSmartToggleSession();

        Assert.Null(session.EnterSegmentRollover());
        Assert.False(session.TryBeginReopenOnSegmentRolloverStop(out _));

        session.BeginPhysicalPress(1000);
        Assert.Null(session.EnterSegmentRollover());
        Assert.NotEqual(0UL, session.EnterAwaitingReopen());
        Assert.Null(session.EnterSegmentRollover());
        Assert.NotNull(session.EnterHandsFreeActive());

        ulong? rolloverGen = session.EnterSegmentRollover();
        Assert.NotNull(rolloverGen);
        Assert.True(session.IsRollingOverSegment);
        Assert.Equal(G9N9NSmartToggleSession.Phase.RollingOverSegment, session.CurrentPhase);
        Assert.True(session.ShouldStopOnRemoteOpenRequest());
        Assert.True(session.ShouldStopOnRemoteAudioStart(ATVVProtocol.InteractionHoldToTalk, 0, 1));

        // AudioStop during RollingOverSegment reopens into AwaitingReopen -> HandsFreeActive.
        Assert.True(session.TryBeginReopenOnSegmentRolloverStop(out ulong reopenGen));
        Assert.True(reopenGen > rolloverGen.Value);
        Assert.True(session.IsAwaitingReopen);
        Assert.NotNull(session.EnterHandsFreeActive());

        // Second press during RollingOverSegment transitions cleanly into Closing.
        Assert.NotNull(session.EnterSegmentRollover());
        Assert.NotNull(session.EnterClosing());
        Assert.True(session.IsClosing);
        Assert.False(session.TryBeginReopenOnSegmentRolloverStop(out _));
    }

    [Fact]
    public async Task HandsFree011B_ProactivelyRollsOverBefore60sAndAllowsSecondPressAfterRollover()
    {
        long now = 1000;
        using var manager = CreateReadyBluetoothManager("Chromecast Remote", () => now);
        manager.SetConnectedDeviceInformationForTest(new RemoteDeviceInformation(0x112233445566)
        {
            ProductVersion = 0x011B
        });
        manager.SegmentRolloverIntervalMsForTest = 30;

        var firstReopenTcs = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        var rolloverReopenTcs = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        int reopenCount = 0;
        manager.SendReopenPacketHandlerForTest = packet =>
        {
            int n = Interlocked.Increment(ref reopenCount);
            if (n == 1) firstReopenTcs.TrySetResult(packet);
            else if (n == 2) rolloverReopenTcs.TrySetResult(packet);
            return Task.FromResult(GattCommunicationStatus.Success);
        };

        var rolloverCloseTcs = new TaskCompletionSource<byte>(TaskCreationOptions.RunContinuationsAsynchronously);
        var finalCloseTcs = new TaskCompletionSource<byte>(TaskCreationOptions.RunContinuationsAsynchronously);
        int closeCount = 0;
        manager.SendClosePacketHandlerForTest = session =>
        {
            int n = Interlocked.Increment(ref closeCount);
            if (n == 1) rolloverCloseTcs.TrySetResult(session);
            else if (n == 2) finalCloseTcs.TrySetResult(session);
            return Task.CompletedTask;
        };

        int startedEvents = 0;
        int endedEvents = 0;
        manager.VoiceSessionStarted += _ => Interlocked.Increment(ref startedEvents);
        manager.VoiceSessionEnded += _ => Interlocked.Increment(ref endedEvents);

        // 1. Short tap on 0x011B -> delayed zero-audio stop -> hands-free reopen.
        manager.HandleControlPacketForTest([ATVVProtocol.OpcodeAudioStart, 0x03, 0x02, 0x01]);
        now = 2290;
        manager.HandleControlPacketForTest([ATVVProtocol.OpcodeAudioStop, 0x02]);
        Assert.Equal(new byte[] { 0x0C, 0x00 }, await firstReopenTcs.Task.WaitAsync(TimeSpan.FromSeconds(2)));
        now = 2320;
        manager.HandleControlPacketForTest([ATVVProtocol.OpcodeAudioStart, 0x00, 0x02, 0x00]);
        Assert.Equal(G9N9NSmartToggleSession.Phase.HandsFreeActive, manager.SmartTogglePhaseForTest);
        Assert.Equal(1, startedEvents);
        Assert.Equal(0, endedEvents);

        // 2. Rollover timer fires: sends MIC_CLOSE(0x00) and transitions to RollingOverSegment without ending session.
        Assert.Equal((byte)0x00, await rolloverCloseTcs.Task.WaitAsync(TimeSpan.FromSeconds(2)));
        Assert.Equal(G9N9NSmartToggleSession.Phase.RollingOverSegment, manager.SmartTogglePhaseForTest);
        Assert.Equal(BluetoothSessionState.Streaming, manager.SessionStateForTest);
        Assert.Equal(0, endedEvents);

        // 3. Hardware replies AUDIO_STOP (00 00) -> immediately reopens via MIC_OPEN (0C 00).
        now = 57350;
        manager.HandleControlPacketForTest([ATVVProtocol.OpcodeAudioStop, 0x00]);
        Assert.Equal(new byte[] { 0x0C, 0x00 }, await rolloverReopenTcs.Task.WaitAsync(TimeSpan.FromSeconds(2)));
        Assert.Equal(G9N9NSmartToggleSession.Phase.AwaitingReopen, manager.SmartTogglePhaseForTest);
        Assert.Equal(BluetoothSessionState.Streaming, manager.SessionStateForTest);
        Assert.Equal(0, endedEvents);

        // 4. Hardware replies AUDIO_START (04 00 02 00) -> back to HandsFreeActive with no duplicate VoiceSessionStarted.
        now = 57380;
        manager.HandleControlPacketForTest([ATVVProtocol.OpcodeAudioStart, 0x00, 0x02, 0x00]);
        Assert.Equal(G9N9NSmartToggleSession.Phase.HandsFreeActive, manager.SmartTogglePhaseForTest);
        Assert.Equal(1, startedEvents);
        Assert.Equal(0, endedEvents);

        // 5. Second press stops cleanly after rollover.
        now = 70000;
        manager.HandleControlPacketForTest([ATVVProtocol.OpcodeStartSearch]);
        Assert.Equal(G9N9NSmartToggleSession.Phase.Closing, manager.SmartTogglePhaseForTest);
        Assert.Equal((byte)0x00, await finalCloseTcs.Task.WaitAsync(TimeSpan.FromSeconds(2)));
    }

    [Fact]
    public async Task HandsFree011B_Rollover_ReopensOnRemoteNotificationAudioStop0002()
    {
        long now = 1000;
        using var manager = CreateReadyBluetoothManager("Chromecast Remote", () => now);
        manager.SetConnectedDeviceInformationForTest(new RemoteDeviceInformation(0x112233445566)
        {
            ProductVersion = 0x011B
        });
        manager.SegmentRolloverIntervalMsForTest = 30;

        var firstReopenTcs = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        var rolloverReopenTcs = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        int reopenCount = 0;
        manager.SendReopenPacketHandlerForTest = packet =>
        {
            int n = Interlocked.Increment(ref reopenCount);
            if (n == 1) firstReopenTcs.TrySetResult(packet);
            else if (n == 2) rolloverReopenTcs.TrySetResult(packet);
            return Task.FromResult(GattCommunicationStatus.Success);
        };

        var rolloverCloseTcs = new TaskCompletionSource<byte>(TaskCreationOptions.RunContinuationsAsynchronously);
        manager.SendClosePacketHandlerForTest = session =>
        {
            rolloverCloseTcs.TrySetResult(session);
            return Task.CompletedTask;
        };

        int startedEvents = 0;
        int endedEvents = 0;
        manager.VoiceSessionStarted += _ => Interlocked.Increment(ref startedEvents);
        manager.VoiceSessionEnded += _ => Interlocked.Increment(ref endedEvents);

        // 1. Short tap on 0x011B -> delayed zero-audio stop -> hands-free reopen.
        manager.HandleControlPacketForTest([ATVVProtocol.OpcodeAudioStart, 0x03, 0x02, 0x01]);
        now = 2290;
        manager.HandleControlPacketForTest([ATVVProtocol.OpcodeAudioStop, 0x02]);
        Assert.Equal(new byte[] { 0x0C, 0x00 }, await firstReopenTcs.Task.WaitAsync(TimeSpan.FromSeconds(2)));
        now = 2320;
        manager.HandleControlPacketForTest([ATVVProtocol.OpcodeAudioStart, 0x00, 0x02, 0x00]);
        Assert.Equal(G9N9NSmartToggleSession.Phase.HandsFreeActive, manager.SmartTogglePhaseForTest);

        // 2. Rollover timer fires: sends MIC_CLOSE(0x00) and enters RollingOverSegment.
        Assert.Equal((byte)0x00, await rolloverCloseTcs.Task.WaitAsync(TimeSpan.FromSeconds(2)));
        Assert.Equal(G9N9NSmartToggleSession.Phase.RollingOverSegment, manager.SmartTogglePhaseForTest);

        // 3. Hardware replies AUDIO_STOP (00 02) -> reopens via MIC_OPEN (0C 00) without ending session.
        now = 57350;
        manager.HandleControlPacketForTest([ATVVProtocol.OpcodeAudioStop, 0x02]);
        Assert.Equal(new byte[] { 0x0C, 0x00 }, await rolloverReopenTcs.Task.WaitAsync(TimeSpan.FromSeconds(2)));
        Assert.Equal(G9N9NSmartToggleSession.Phase.AwaitingReopen, manager.SmartTogglePhaseForTest);
        Assert.Equal(BluetoothSessionState.Streaming, manager.SessionStateForTest);
        Assert.Equal(0, endedEvents);

        // 4. Hardware replies AUDIO_START (04 00 02 00) -> back to HandsFreeActive with no duplicate session events.
        now = 57380;
        manager.HandleControlPacketForTest([ATVVProtocol.OpcodeAudioStart, 0x00, 0x02, 0x00]);
        Assert.Equal(G9N9NSmartToggleSession.Phase.HandsFreeActive, manager.SmartTogglePhaseForTest);
        Assert.Equal(1, startedEvents);
        Assert.Equal(0, endedEvents);
    }

    [Fact]
    public async Task HandsFree011B_SecondPressDuringSegmentRollover_StopsInsteadOfReopening()
    {
        long now = 1000;
        using var manager = CreateReadyBluetoothManager("Chromecast Remote", () => now);
        manager.SetConnectedDeviceInformationForTest(new RemoteDeviceInformation(0x112233445566)
        {
            ProductVersion = 0x011B
        });
        manager.SegmentRolloverIntervalMsForTest = 25;

        int reopenCount = 0;
        var firstReopenTcs = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        manager.SendReopenPacketHandlerForTest = packet =>
        {
            if (Interlocked.Increment(ref reopenCount) == 1) firstReopenTcs.TrySetResult(packet);
            return Task.FromResult(GattCommunicationStatus.Success);
        };

        var rolloverCloseTcs = new TaskCompletionSource<byte>(TaskCreationOptions.RunContinuationsAsynchronously);
        manager.SendClosePacketHandlerForTest = session =>
        {
            rolloverCloseTcs.TrySetResult(session);
            return Task.CompletedTask;
        };

        var sessionEndedTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        manager.VoiceSessionEnded += _ => sessionEndedTcs.TrySetResult(true);

        manager.HandleControlPacketForTest([ATVVProtocol.OpcodeAudioStart, 0x03, 0x02, 0x01]);
        now = 2290;
        manager.HandleControlPacketForTest([ATVVProtocol.OpcodeAudioStop, 0x02]);
        await firstReopenTcs.Task.WaitAsync(TimeSpan.FromSeconds(2));
        now = 2320;
        manager.HandleControlPacketForTest([ATVVProtocol.OpcodeAudioStart, 0x00, 0x02, 0x00]);

        // Wait for rollover to enter RollingOverSegment.
        Assert.Equal((byte)0x00, await rolloverCloseTcs.Task.WaitAsync(TimeSpan.FromSeconds(2)));
        Assert.Equal(G9N9NSmartToggleSession.Phase.RollingOverSegment, manager.SmartTogglePhaseForTest);

        // User presses voice button before 00 00 arrives -> Closing; subsequent 00 00 must NOT reopen.
        now = 57335;
        manager.HandleControlPacketForTest([ATVVProtocol.OpcodeStartSearch]);
        Assert.Equal(G9N9NSmartToggleSession.Phase.Closing, manager.SmartTogglePhaseForTest);

        now = 57350;
        manager.HandleControlPacketForTest([ATVVProtocol.OpcodeAudioStop, 0x00]);
        Assert.True(await sessionEndedTcs.Task.WaitAsync(TimeSpan.FromSeconds(2)));
        Assert.Equal(1, reopenCount);
        Assert.Equal(BluetoothSessionState.Idle, manager.SessionStateForTest);
        Assert.Equal(G9N9NSmartToggleSession.Phase.Idle, manager.SmartTogglePhaseForTest);
    }

    [Fact]
    public async Task Standard0110_DoesNotTriggerHandsFreeSegmentRollover()
    {
        long now = 1000;
        using var manager = CreateReadyBluetoothManager("Chromecast Remote", () => now);
        manager.SetConnectedDeviceInformationForTest(new RemoteDeviceInformation(0x112233445566)
        {
            ProductVersion = 0x0110
        });
        manager.SegmentRolloverIntervalMsForTest = 25;

        var firstReopenTcs = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        manager.SendReopenPacketHandlerForTest = packet =>
        {
            firstReopenTcs.TrySetResult(packet);
            return Task.FromResult(GattCommunicationStatus.Success);
        };

        var closedSessions = new ConcurrentQueue<byte>();
        manager.SendClosePacketHandlerForTest = session =>
        {
            closedSessions.Enqueue(session);
            return Task.CompletedTask;
        };

        manager.HandleControlPacketForTest([ATVVProtocol.OpcodeAudioStart, 0x03, 0x02, 0x01]);
        now = 1200;
        manager.HandleControlPacketForTest([ATVVProtocol.OpcodeAudioStop, 0x02]);
        await firstReopenTcs.Task.WaitAsync(TimeSpan.FromSeconds(2));
        now = 1230;
        manager.HandleControlPacketForTest([ATVVProtocol.OpcodeAudioStart, 0x00, 0x02, 0x00]);
        Assert.Equal(G9N9NSmartToggleSession.Phase.HandsFreeActive, manager.SmartTogglePhaseForTest);

        await Task.Delay(100);
        Assert.Equal(G9N9NSmartToggleSession.Phase.HandsFreeActive, manager.SmartTogglePhaseForTest);
        Assert.Empty(closedSessions);
    }

    public static IEnumerable<object[]> DelayedCaptureModeAnswers()
    {
        // Community A3 / 26.5 samples: answer to capture-mode 0C 01 arrives well after the old
        // 250ms window. Both must be credited to the open request, not treated as a second press.
        yield return new object[] { 282L };
        yield return new object[] { 1489L };
    }

    [Theory]
    [MemberData(nameof(DelayedCaptureModeAnswers))]
    public async Task DelayedCaptureModeAnswer_WithinWindow_ReopensInsteadOfStopping(long answerDelayMs)
    {
        long now = 1000;
        using var manager = CreateReadyBluetoothManager("Chromecast Remote", () => now);
        manager.CaptureModeFallbackDelayMsForTest = 25;

        var reopenPackets = new ConcurrentQueue<byte[]>();
        var secondOpenTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int sendCount = 0;
        manager.SendReopenPacketHandlerForTest = packet =>
        {
            reopenPackets.Enqueue(packet);
            if (Interlocked.Increment(ref sendCount) == 2) secondOpenTcs.TrySetResult();
            return Task.FromResult(GattCommunicationStatus.Success);
        };
        var closeCalls = new ConcurrentQueue<byte>();
        manager.SendClosePacketHandlerForTest = session =>
        {
            closeCalls.Enqueue(session);
            return Task.FromResult(GattCommunicationStatus.Success);
        };

        // Short press -> direct AudioStart then AudioStop triggers playback-mode 0C 00.
        manager.HandleControlPacketForTest([ATVVProtocol.OpcodeAudioStart, 0x03, 0x02, 0x37]);
        now = 1250;
        manager.HandleControlPacketForTest([ATVVProtocol.OpcodeAudioStop, 0x02]);
        Assert.Equal(new byte[] { 0x0C, 0x00 }, await waitForFirstPacket(reopenPackets));

        // No answer to 0C 00 -> capture-mode 0C 01 fallback.
        long fallbackSentAt = 2250;
        now = fallbackSentAt;
        await secondOpenTcs.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(new byte[] { 0x0C, 0x01 }, Assert.Single(reopenPackets, p => p[1] == 0x01));
        Assert.Equal(G9N9NSmartToggleSession.Phase.AwaitingReopen, manager.SmartTogglePhaseForTest);

        // Interaction=0x03 answer arrives after the old 250ms window but within HostOpenAnswerWindowMs.
        now = fallbackSentAt + answerDelayMs;
        manager.HandleControlPacketForTest([ATVVProtocol.OpcodeAudioStart, 0x03, 0x02, 0x38]);

        Assert.Equal(G9N9NSmartToggleSession.Phase.HandsFreeActive, manager.SmartTogglePhaseForTest);
        Assert.Equal(BluetoothSessionState.Streaming, manager.SessionStateForTest);
        Assert.True(manager.PrefersCaptureModeMicrophoneOpenForTest);
        Assert.Equal(ATVVProtocol.HostOpenedStreamId, manager.EffectiveMicrophoneCommandSessionIdForTest);
        Assert.Empty(closeCalls);
    }

    private static async Task<byte[]> waitForFirstPacket(ConcurrentQueue<byte[]> packets)
    {
        for (int i = 0; i < 100 && packets.IsEmpty; i++) await Task.Delay(10);
        Assert.True(packets.TryPeek(out var packet));
        return packet;
    }
}

[Collection("AppLogger")]
public class G9N9NAudioStopLoggingTests
{
    [Fact]
    public void WinRtBluetoothManager_AudioStopInHandsFreeActive_LogsPhaseAndReasonInsteadOfLongHold()
    {
        if (!OperatingSystem.IsWindows()) return;

        string tempLogDir = Path.Combine(Path.GetTempPath(), $"vib-audiostop-log-{Guid.NewGuid():N}");
        try
        {
            AppLogger.ResetForTesting();
            AppLogger.Initialize(tempLogDir);

            using var manager = new WinRtBluetoothManager();
            manager.ConnectedDeviceNameOverride = "Chromecast Remote";
            manager.VoiceButtonMode = G9N9NVoiceButtonMode.SmartToggle;
            manager.SetSessionStateForTest(
                BluetoothSessionState.Streaming,
                sessionId: 0,
                smartTogglePhase: G9N9NSmartToggleSession.Phase.HandsFreeActive);

            manager.HandleControlPacketForTest([ATVVProtocol.OpcodeAudioStop, 0x04]);

            string logText = File.ReadAllText(AppLogger.CurrentLogFilePath);
            Assert.Contains("Phase=HandsFreeActive", logText);
            Assert.Contains("Reason=0x04", logText);
            Assert.DoesNotContain("after 0.7s hold", logText);
            Assert.DoesNotContain("after >= 0.7s hold", logText);
        }
        finally
        {
            AppLogger.ResetForTesting();
            if (Directory.Exists(tempLogDir)) Directory.Delete(tempLogDir, recursive: true);
        }
    }
    [Fact]
    public void PhysicalPressElapsed_TracksPressAndRecordedRelease()
    {
        var session = new G9N9NSmartToggleSession();
        Assert.Equal(-1, session.GetPhysicalPressElapsedMs(2000));

        session.BeginPhysicalPress(1000);
        Assert.Equal(300, session.GetPhysicalPressElapsedMs(1300));
        Assert.True(session.RecordShortReleaseDuringPreparation(isRemoteStop: true, localCloseRequested: false, nowMs: 1250));
        Assert.Equal(250, session.GetPhysicalPressElapsedMs(3000));

        session.Reset();
        Assert.Equal(-1, session.GetPhysicalPressElapsedMs(4000));
    }
}
