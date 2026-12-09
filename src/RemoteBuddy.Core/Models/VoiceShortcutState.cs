// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

namespace RemoteBuddy.Core.Models;

/// <summary>
/// Formalizes the runtime primary/secondary voice shortcut slot.
/// The secondary shortcut is a session-only override and never mutates
/// the persisted primary <see cref="InputToolConfig.Shortcut"/>.
/// </summary>
public readonly struct VoiceShortcutState : IEquatable<VoiceShortcutState>
{
    public static VoiceShortcutState Primary => default;

    public string? SecondaryShortcut { get; }

    public bool IsPrimary => SecondaryShortcut is null;
    public bool IsSecondary => SecondaryShortcut is not null;

    private VoiceShortcutState(string? secondaryShortcut)
    {
        SecondaryShortcut = secondaryShortcut;
    }

    public static VoiceShortcutState Secondary(string shortcut)
    {
        if (string.IsNullOrWhiteSpace(shortcut))
            throw new ArgumentException("Secondary voice shortcut must not be empty.", nameof(shortcut));
        return new VoiceShortcutState(shortcut.Trim());
    }

    /// <summary>
    /// Computes the next slot state when a mapped secondary voice shortcut button is pressed.
    /// Pressing the active secondary shortcut (or any shortcut equivalent to the primary)
    /// returns to <see cref="Primary"/>; pressing a different secondary shortcut switches
    /// directly to that secondary slot.
    /// </summary>
    public VoiceShortcutState Toggle(
        string targetShortcut,
        string? primaryShortcut,
        Func<string?, string?, bool> areEquivalent)
    {
        ArgumentNullException.ThrowIfNull(areEquivalent);
        string trimmed = targetShortcut.Trim();
        if (string.IsNullOrEmpty(trimmed))
            return Primary;

        if (areEquivalent(trimmed, primaryShortcut))
            return Primary;

        if (SecondaryShortcut is { } current && areEquivalent(current, trimmed))
            return Primary;

        return Secondary(trimmed);
    }

    /// <summary>
    /// Returns the effective shortcut string for dispatching voice input.
    /// </summary>
    public string ResolveEffectiveShortcut(string primaryShortcut) => SecondaryShortcut ?? primaryShortcut;

    public bool EquivalentTo(VoiceShortcutState other, Func<string?, string?, bool> areEquivalent)
    {
        ArgumentNullException.ThrowIfNull(areEquivalent);
        if (IsPrimary && other.IsPrimary) return true;
        if (IsPrimary || other.IsPrimary) return false;
        return areEquivalent(SecondaryShortcut, other.SecondaryShortcut);
    }

    public bool Equals(VoiceShortcutState other) =>
        string.Equals(SecondaryShortcut, other.SecondaryShortcut, StringComparison.Ordinal);

    public override bool Equals(object? obj) => obj is VoiceShortcutState other && Equals(other);

    public override int GetHashCode() =>
        SecondaryShortcut is null ? 0 : StringComparer.Ordinal.GetHashCode(SecondaryShortcut);

    public static bool operator ==(VoiceShortcutState left, VoiceShortcutState right) => left.Equals(right);
    public static bool operator !=(VoiceShortcutState left, VoiceShortcutState right) => !left.Equals(right);

    public override string ToString() => SecondaryShortcut is null ? "Primary" : $"Secondary({SecondaryShortcut})";
}
