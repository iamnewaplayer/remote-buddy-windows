// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.Reflection;
using System.Runtime.InteropServices;
using RemoteBuddy.Platform.Windows.Input;
using Xunit;

namespace RemoteBuddy.Tests;

public class RemoteVoiceKeyGuardTests
{
    [Fact]
    public void LongVoiceSession_ContinuesToBlockPhysicalF5Repeats()
    {
        using var guard = new RemoteVoiceKeyGuard(() => true) { IsSuppressionEnabled = false };
        guard.BeginShortcutHold("Ctrl+F5");
        typeof(RemoteVoiceKeyGuard).GetField("_holdStartedAt", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(guard, Environment.TickCount64 - 6000);
        var callback = typeof(RemoteVoiceKeyGuard).GetMethod("OnKeyboard", BindingFlags.Instance | BindingFlags.NonPublic)!;
        IntPtr packet = Marshal.AllocHGlobal(24);
        try
        {
            for (int i = 0; i < 24; i++) Marshal.WriteByte(packet, i, 0);
            Marshal.WriteInt32(packet, 0, 0x74);
            Assert.Equal((IntPtr)1, (IntPtr)callback.Invoke(guard, [0, (IntPtr)0x100, packet])!);
            Assert.Equal((IntPtr)1, (IntPtr)callback.Invoke(guard, [0, (IntPtr)0x101, packet])!);
        }
        finally { Marshal.FreeHGlobal(packet); }
    }

    [Theory]
    [InlineData(0x100, 0, true)]
    [InlineData(0x101, 0x80, true)]
    [InlineData(0x100, 0x10, false)]
    [InlineData(0x101, 0x90, false)]
    public void OwnedF5_BlocksPhysicalEventsButPassesInjectedEvents_AndRestoresOnClear(int message, int flags, bool blocked)
    {
        using var guard = new RemoteVoiceKeyGuard(() => false) { IsSuppressionEnabled = false };
        guard.BeginShortcutHold("Ctrl+F5");
        var callback = typeof(RemoteVoiceKeyGuard).GetMethod("OnKeyboard", BindingFlags.Instance | BindingFlags.NonPublic)!;
        IntPtr packet = Marshal.AllocHGlobal(24);
        try
        {
            for (int i = 0; i < 24; i++) Marshal.WriteByte(packet, i, 0);
            Marshal.WriteInt32(packet, 0, 0x74);
            Marshal.WriteInt32(packet, 8, flags);
            Assert.Equal(blocked, (IntPtr)callback.Invoke(guard, [0, (IntPtr)message, packet])! == (IntPtr)1);
            guard.Clear();
            Assert.NotEqual((IntPtr)1, (IntPtr)callback.Invoke(guard, [0, (IntPtr)message, packet])!);
            guard.BeginShortcutHold("Ctrl+Win");
            Assert.NotEqual((IntPtr)1, (IntPtr)callback.Invoke(guard, [0, (IntPtr)message, packet])!);
        }
        finally { Marshal.FreeHGlobal(packet); }
    }

    [Fact]
    public void ActiveGuard_BlocksF5Repeat_ButPreservesPhysicalRelease()
    {
        // Do not install a system hook or inject input in this test.
        bool sessionActive = true;
        using var guard = new RemoteVoiceKeyGuard(() => sessionActive);
        typeof(RemoteVoiceKeyGuard).GetField("_armed", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(guard, true);
        var callback = typeof(RemoteVoiceKeyGuard).GetMethod("OnKeyboard", BindingFlags.Instance | BindingFlags.NonPublic)!;
        IntPtr packet = Marshal.AllocHGlobal(24);
        try
        {
            for (int i = 0; i < 24; i++) Marshal.WriteByte(packet, i, 0);
            Marshal.WriteInt32(packet, 0, 0x74);
            Assert.Equal((IntPtr)1, (IntPtr)callback.Invoke(guard, [0, (IntPtr)0x100, packet])!);
            callback.Invoke(guard, [0, (IntPtr)0x101, packet]);
            Assert.False((bool)typeof(RemoteVoiceKeyGuard).GetField("_armed", BindingFlags.Instance | BindingFlags.NonPublic)!
                .GetValue(guard)!);
            sessionActive = false;
            Assert.NotEqual((IntPtr)1, (IntPtr)callback.Invoke(guard, [0, (IntPtr)0x100, packet])!);
        }
        finally
        {
            Marshal.FreeHGlobal(packet);
        }
    }

    [Theory]
    [InlineData(true, 0x74, 0, true)]
    [InlineData(false, 0x74, 0, false)]
    [InlineData(true, 0x74, 0x10, false)]
    [InlineData(true, 0x41, 0, false)]
    public void SessionGuard_BeforeRawInputArms_OnlyBlocksPhysicalF5DuringSession(
        bool active, int key, int flags, bool blocked)
    {
        using var guard = new RemoteVoiceKeyGuard(() => active);
        var callback = typeof(RemoteVoiceKeyGuard).GetMethod("OnKeyboard", BindingFlags.Instance | BindingFlags.NonPublic)!;
        IntPtr packet = Marshal.AllocHGlobal(24);
        try
        {
            for (int i = 0; i < 24; i++) Marshal.WriteByte(packet, i, 0);
            Marshal.WriteInt32(packet, 0, key);
            Marshal.WriteInt32(packet, 8, flags);
            var result = (IntPtr)callback.Invoke(guard, [0, (IntPtr)0x100, packet])!;
            Assert.Equal(blocked, result == (IntPtr)1);
        }
        finally
        {
            Marshal.FreeHGlobal(packet);
        }
    }

    [Fact]
    public void Guard_WhenSuppressionDisabled_DoesNotArmOrBlockF5()
    {
        using var guard = new RemoteVoiceKeyGuard(() => true)
        {
            IsSuppressionEnabled = false
        };
        guard.Arm();
        Assert.False((bool)typeof(RemoteVoiceKeyGuard).GetField("_armed", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(guard)!);

        var callback = typeof(RemoteVoiceKeyGuard).GetMethod("OnKeyboard", BindingFlags.Instance | BindingFlags.NonPublic)!;
        IntPtr packet = Marshal.AllocHGlobal(24);
        try
        {
            for (int i = 0; i < 24; i++) Marshal.WriteByte(packet, i, 0);
            Marshal.WriteInt32(packet, 0, 0x74);
            Assert.NotEqual((IntPtr)1, (IntPtr)callback.Invoke(guard, [0, (IntPtr)0x100, packet])!);
        }
        finally
        {
            Marshal.FreeHGlobal(packet);
        }
    }

    [Fact]
    public void OwnedF5_ExpiresAfterAbsoluteCeilingEvenIfSessionAppearsActive()
    {
        using var guard = new RemoteVoiceKeyGuard(() => true) { IsSuppressionEnabled = false };
        guard.BeginShortcutHold("Ctrl+F5");
        typeof(RemoteVoiceKeyGuard).GetField("_holdStartedAt", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(guard, Environment.TickCount64 - 315_000);
        var callback = typeof(RemoteVoiceKeyGuard).GetMethod("OnKeyboard", BindingFlags.Instance | BindingFlags.NonPublic)!;
        IntPtr packet = Marshal.AllocHGlobal(24);
        try
        {
            for (int i = 0; i < 24; i++) Marshal.WriteByte(packet, i, 0);
            Marshal.WriteInt32(packet, 0, 0x74);
            Assert.NotEqual((IntPtr)1, (IntPtr)callback.Invoke(guard, [0, (IntPtr)0x100, packet])!);
        }
        finally { Marshal.FreeHGlobal(packet); }
    }

    [Fact]
    public void UsbF5Hold_AllowsInitialVirtualCtrlF5_BlocksRemoteF5RepeatsAndRelease_UntilCleared()
    {
        bool leftCtrlDown = false;
        using var guard = new RemoteVoiceKeyGuard(() => true)
        {
            IsSuppressionEnabled = false,
            IsKeyDownForTest = vk => vk == NativeInputSender.VK_LCONTROL && leftCtrlDown
        };
        guard.BeginUsbShortcutHold("Ctrl+F5", isHoldToTalk: true);

        var callback = typeof(RemoteVoiceKeyGuard).GetMethod("OnKeyboard", BindingFlags.Instance | BindingFlags.NonPublic)!;
        IntPtr packet = Marshal.AllocHGlobal(24);
        try
        {
            for (int i = 0; i < 24; i++) Marshal.WriteByte(packet, i, 0);
            Marshal.WriteInt32(packet, 0, 0x74);

            // Physical RC003 F5 arriving before USB/IP Ctrl goes down must be blocked without consuming the permit
            Assert.Equal((IntPtr)1, (IntPtr)callback.Invoke(guard, [0, (IntPtr)0x100, packet])!);

            // USB/IP Ctrl+F5 press (LCtrl held) is permitted once
            leftCtrlDown = true;
            Assert.NotEqual((IntPtr)1, (IntPtr)callback.Invoke(guard, [0, (IntPtr)0x100, packet])!);

            // Subsequent RC003 F5 repeats and premature RC003 F5 key-up are blocked
            Assert.Equal((IntPtr)1, (IntPtr)callback.Invoke(guard, [0, (IntPtr)0x100, packet])!);
            Assert.Equal((IntPtr)1, (IntPtr)callback.Invoke(guard, [0, (IntPtr)0x100, packet])!);
            Assert.Equal((IntPtr)1, (IntPtr)callback.Invoke(guard, [0, (IntPtr)0x101, packet])!);

            // Clearing guard at session end allows USB/IP F5 release through
            guard.Clear();
            Assert.NotEqual((IntPtr)1, (IntPtr)callback.Invoke(guard, [0, (IntPtr)0x101, packet])!);
        }
        finally { Marshal.FreeHGlobal(packet); }
    }

    [Theory]
    [InlineData(0x100, 0x101)]
    [InlineData(0x104, 0x105)]
    public void T1SearchGuard_BlocksOnlyPhysicalSearchWhileReady(int down, int up)
    {
        using var guard = new RemoteVoiceKeyGuard(() => false);
        var callback = typeof(RemoteVoiceKeyGuard).GetMethod("OnKeyboard", BindingFlags.Instance | BindingFlags.NonPublic)!;
        IntPtr packet = Marshal.AllocHGlobal(24);
        try
        {
            for (int i = 0; i < 24; i++) Marshal.WriteByte(packet, i, 0);

            bool IsBlocked(int message, int key, int flags = 0)
            {
                Marshal.WriteInt32(packet, 0, key);
                Marshal.WriteInt32(packet, 8, flags);
                return (IntPtr)callback.Invoke(guard, [0, (IntPtr)message, packet])! == (IntPtr)1;
            }

            const int search = 0xAA;
            Assert.False(IsBlocked(down, search));

            guard.IsT1SearchSuppressionEnabled = true;
            Assert.False(IsBlocked(up, search)); // The press arrived before the remote was ready.
            Assert.False(IsBlocked(down, 0x5B)); // Left Windows key
            Assert.False(IsBlocked(down, 0xA5)); // Right Alt
            Assert.False(IsBlocked(down, search, 0x10)); // SendInput
            Assert.False(IsBlocked(up, search, 0x10));

            Assert.True(IsBlocked(down, search));
            Assert.True(IsBlocked(down, search));
            Assert.True(IsBlocked(up, search));
            Assert.True(IsBlocked(down, search));

            guard.IsT1SearchSuppressionEnabled = false;
            Assert.True(IsBlocked(up, search)); // Finish consuming the already blocked press.
            Assert.False(IsBlocked(down, search));
            Assert.False(IsBlocked(up, search));
        }
        finally
        {
            Marshal.FreeHGlobal(packet);
        }
    }

    [Theory]
    [InlineData(0x100, 0x101)]
    [InlineData(0x104, 0x105)]
    public void BrowserHomeGuard_BlocksOnlyPhysicalBrowserHomeWhileReady(int down, int up)
    {
        using var guard = new RemoteVoiceKeyGuard(() => false);
        var callback = typeof(RemoteVoiceKeyGuard).GetMethod("OnKeyboard", BindingFlags.Instance | BindingFlags.NonPublic)!;
        IntPtr packet = Marshal.AllocHGlobal(24);
        try
        {
            for (int i = 0; i < 24; i++) Marshal.WriteByte(packet, i, 0);

            bool IsBlocked(int message, int key, int flags = 0)
            {
                Marshal.WriteInt32(packet, 0, key);
                Marshal.WriteInt32(packet, 8, flags);
                return (IntPtr)callback.Invoke(guard, [0, (IntPtr)message, packet])! == (IntPtr)1;
            }

            const int browserHome = 0xAC;
            const int standardHome = NativeInputSender.VK_HOME;
            const int browserSearch = 0xAA;

            Assert.False(IsBlocked(down, browserHome));

            guard.IsBrowserHomeSuppressionEnabled = true;
            Assert.False(IsBlocked(up, browserHome)); // The press arrived before the remote was ready.
            Assert.False(IsBlocked(down, standardHome)); // Physical keyboard Home (VK_HOME)
            Assert.False(IsBlocked(up, standardHome));
            Assert.False(IsBlocked(down, browserSearch));
            Assert.False(IsBlocked(down, browserHome, 0x10)); // SendInput
            Assert.False(IsBlocked(up, browserHome, 0x10));

            Assert.True(IsBlocked(down, browserHome));
            Assert.True(IsBlocked(down, browserHome));
            Assert.True(IsBlocked(up, browserHome));
            Assert.True(IsBlocked(down, browserHome));

            guard.IsBrowserHomeSuppressionEnabled = false;
            Assert.True(IsBlocked(up, browserHome)); // Finish consuming the already blocked press.
            Assert.False(IsBlocked(down, browserHome));
            Assert.False(IsBlocked(up, browserHome));
        }
        finally
        {
            Marshal.FreeHGlobal(packet);
        }
    }

    [Fact]
    public void AppsKey_AllowsKeyboardAndInjectedPressAndRelease()
    {
        using var guard = new RemoteVoiceKeyGuard(() => true);
        guard.Arm();
        var callback = typeof(RemoteVoiceKeyGuard).GetMethod("OnKeyboard", BindingFlags.Instance | BindingFlags.NonPublic)!;
        IntPtr packet = Marshal.AllocHGlobal(24);
        try
        {
            for (int i = 0; i < 24; i++) Marshal.WriteByte(packet, i, 0);
            Marshal.WriteInt32(packet, 0, NativeInputSender.VK_APPS);

            Assert.NotEqual((IntPtr)1, (IntPtr)callback.Invoke(guard, [0, (IntPtr)0x100, packet])!);
            Assert.NotEqual((IntPtr)1, (IntPtr)callback.Invoke(guard, [0, (IntPtr)0x101, packet])!);

            Marshal.WriteInt32(packet, 8, 0x10);
            Assert.NotEqual((IntPtr)1, (IntPtr)callback.Invoke(guard, [0, (IntPtr)0x100, packet])!);
            Assert.NotEqual((IntPtr)1, (IntPtr)callback.Invoke(guard, [0, (IntPtr)0x101, packet])!);
        }
        finally { Marshal.FreeHGlobal(packet); }
    }
}
