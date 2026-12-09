// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.Windows.Threading;
using RemoteBuddy.App.Services;
using RemoteBuddy.Core.Bluetooth;
using RemoteBuddy.Core.Localization;
using RemoteBuddy.Core.Models;
using RemoteBuddy.Platform.Windows.Input;

namespace RemoteBuddy.App.ViewModels;

public partial class MainViewModel
{
    private sealed record PendingVoiceShortcut(VoiceShortcutState TargetState, ulong ResetGeneration);

    private VoiceShortcutState _voiceShortcutState = VoiceShortcutState.Primary;
    private ulong _voiceShortcutResetGeneration;
    private PendingVoiceShortcut? _pendingTemporaryVoiceShortcut;
    private DispatcherTimer? _temporaryVoiceShortcutTimer;

    public VoiceShortcutState VoiceShortcutState => _voiceShortcutState;

    public string? TemporaryVoiceShortcutStatus => _pendingTemporaryVoiceShortcut is { } pending
        ? pending.TargetState.SecondaryShortcut is { } next
            ? AppLocalization.Format("TempVoice_PendingSet", next)
            : AppLocalization.Get("TempVoice_PendingRestore")
        : _voiceShortcutState.SecondaryShortcut is { } active
            ? AppLocalization.Format("TempVoice_Active", active)
            : null;

    private void ToggleTemporaryVoiceShortcut(string? shortcut)
    {
        string action = ButtonActionCatalog.GetDisplayName(ButtonAction.TemporaryVoiceShortcut);
        string actionId = nameof(ButtonAction.TemporaryVoiceShortcut);
        if (string.IsNullOrWhiteSpace(shortcut) || !NativeInputSender.TryParseShortcut(shortcut, out _, out _))
        {
            ActionFeedbackCenter.RecordFailure(actionId, action, AppLocalization.Get("TempVoice_MissingShortcut"));
            return;
        }

        string primaryShortcut = _configService.Current.InputTool.Shortcut;
        var currentState = _pendingTemporaryVoiceShortcut is { } pending ? pending.TargetState : _voiceShortcutState;
        bool matchesPrimary = NativeInputSender.AreShortcutsEquivalent(shortcut, primaryShortcut);
        var nextState = currentState.Toggle(shortcut, primaryShortcut, NativeInputSender.AreShortcutsEquivalent);
        if (nextState.EquivalentTo(_voiceShortcutState, NativeInputSender.AreShortcutsEquivalent))
        {
            bool cancelled = _pendingTemporaryVoiceShortcut != null;
            _pendingTemporaryVoiceShortcut = null;
            _temporaryVoiceShortcutTimer?.Stop();
            OnPropertyChanged(nameof(TemporaryVoiceShortcutStatus));
            if (cancelled)
                ActionFeedbackCenter.RecordStatus(actionId, action, AppLocalization.Get("TempVoice_PendingCancelled"));
            else if (matchesPrimary)
                ActionFeedbackCenter.RecordFailure(actionId, action, AppLocalization.Get("TempVoice_SameAsDefault"));
            return;
        }

        lock (_voiceLifecycleLock)
        {
            _pendingTemporaryVoiceShortcut = new(nextState, _voiceShortcutResetGeneration);
        }

        ApplyPendingTemporaryVoiceShortcut();
        if (_pendingTemporaryVoiceShortcut == null) return;

        OnPropertyChanged(nameof(TemporaryVoiceShortcutStatus));
        ActionFeedbackCenter.RecordStatus(actionId, action, TemporaryVoiceShortcutStatus!);
        if (System.Windows.Application.Current?.Dispatcher is { } dispatcher)
        {
            // An opening attempt can return to Idle without raising VoiceSessionEnded.
            if (_temporaryVoiceShortcutTimer == null)
            {
                _temporaryVoiceShortcutTimer = new DispatcherTimer(DispatcherPriority.Background, dispatcher)
                {
                    Interval = TimeSpan.FromMilliseconds(100)
                };
                _temporaryVoiceShortcutTimer.Tick += (_, _) => ApplyPendingTemporaryVoiceShortcut();
            }
            _temporaryVoiceShortcutTimer.Start();
        }
    }

    private void ApplyPendingTemporaryVoiceShortcut()
    {
        if (ActiveOnboardingVm != null) return;

        VoiceShortcutState appliedState;
        bool droppedStale = false;
        lock (_voiceLifecycleLock)
        {
            if (_pendingTemporaryVoiceShortcut is not { } pending) return;
            if (pending.ResetGeneration != _voiceShortcutResetGeneration)
            {
                _pendingTemporaryVoiceShortcut = null;
                droppedStale = true;
                appliedState = _voiceShortcutState;
            }
            else
            {
                if (_liveVoiceToken != 0 || _activeVoiceSession != null || _bluetoothManager.IsStreaming ||
                    _bluetoothManager.SessionState != BluetoothSessionState.Idle) return;

                _voiceShortcutState = pending.TargetState;
                _pendingTemporaryVoiceShortcut = null;
                appliedState = _voiceShortcutState;
            }
        }

        _temporaryVoiceShortcutTimer?.Stop();
        if (droppedStale)
        {
            OnPropertyChanged(nameof(TemporaryVoiceShortcutStatus));
            return;
        }

        UpdateVoiceKeyGuard();
        OnPropertyChanged(nameof(VoiceShortcutState));
        OnPropertyChanged(nameof(TemporaryVoiceShortcutStatus));
        ActionFeedbackCenter.RecordStatus(
            nameof(ButtonAction.TemporaryVoiceShortcut),
            ButtonActionCatalog.GetDisplayName(ButtonAction.TemporaryVoiceShortcut),
            appliedState.IsSecondary
                ? TemporaryVoiceShortcutStatus!
                : AppLocalization.Format("TempVoice_Restored", _configService.Current.InputTool.Shortcut));
    }

    internal void ResetVoiceShortcutToPrimary()
    {
        bool changed;
        bool hadSecondary;
        lock (_voiceLifecycleLock)
        {
            _voiceShortcutResetGeneration++;
            hadSecondary = _voiceShortcutState.IsSecondary;
            changed = hadSecondary || _pendingTemporaryVoiceShortcut != null;
            _voiceShortcutState = VoiceShortcutState.Primary;
            _pendingTemporaryVoiceShortcut = null;
        }

        _temporaryVoiceShortcutTimer?.Stop();
        if (changed)
        {
            if (hadSecondary) UpdateVoiceKeyGuard();
            OnPropertyChanged(nameof(VoiceShortcutState));
            OnPropertyChanged(nameof(TemporaryVoiceShortcutStatus));
        }
    }
}
