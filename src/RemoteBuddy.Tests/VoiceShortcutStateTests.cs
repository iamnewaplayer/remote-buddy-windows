// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using RemoteBuddy.Core.Models;
using RemoteBuddy.Platform.Windows.Input;
using Xunit;

namespace RemoteBuddy.Tests;

public class VoiceShortcutStateTests
{
    [Fact]
    public void Toggle_PrimaryToSecondary_SwitchBetweenSecondaries_AndReturnToPrimary()
    {
        var state = VoiceShortcutState.Primary;
        Assert.True(state.IsPrimary);
        Assert.False(state.IsSecondary);
        Assert.Null(state.SecondaryShortcut);
        Assert.Equal("Ctrl+F5", state.ResolveEffectiveShortcut("Ctrl+F5"));

        // Pressing a shortcut equivalent to the primary keeps Primary.
        var sameAsPrimary = state.Toggle("ctrl+f5", "Ctrl+F5", NativeInputSender.AreShortcutsEquivalent);
        Assert.Equal(VoiceShortcutState.Primary, sameAsPrimary);

        // Pressing secondary #1 activates secondary #1.
        var first = state.Toggle("Ctrl+Win", "Ctrl+F5", NativeInputSender.AreShortcutsEquivalent);
        Assert.True(first.IsSecondary);
        Assert.Equal("Ctrl+Win", first.SecondaryShortcut);
        Assert.Equal("Ctrl+Win", first.ResolveEffectiveShortcut("Ctrl+F5"));

        // Pressing a different secondary switches directly to secondary #2.
        var second = first.Toggle("Alt+F8", "Ctrl+F5", NativeInputSender.AreShortcutsEquivalent);
        Assert.True(second.IsSecondary);
        Assert.Equal("Alt+F8", second.SecondaryShortcut);
        Assert.Equal("Alt+F8", second.ResolveEffectiveShortcut("Ctrl+F5"));

        // Pressing the active secondary again (even with different casing/modifier order) returns to Primary.
        var backToPrimary = second.Toggle("alt+f8", "Ctrl+F5", NativeInputSender.AreShortcutsEquivalent);
        Assert.Equal(VoiceShortcutState.Primary, backToPrimary);
    }

    [Fact]
    public void EquivalentTo_ComparesSecondaryShortcutsUsingNormalizedEquivalence()
    {
        var a = VoiceShortcutState.Secondary("Ctrl+Shift+V");
        var b = VoiceShortcutState.Secondary("Shift+Ctrl+V");
        var c = VoiceShortcutState.Secondary("Alt+V");

        Assert.True(a.EquivalentTo(b, NativeInputSender.AreShortcutsEquivalent));
        Assert.False(a.EquivalentTo(c, NativeInputSender.AreShortcutsEquivalent));
        Assert.False(a.EquivalentTo(VoiceShortcutState.Primary, NativeInputSender.AreShortcutsEquivalent));
        Assert.True(VoiceShortcutState.Primary.EquivalentTo(VoiceShortcutState.Primary, NativeInputSender.AreShortcutsEquivalent));
    }
}
