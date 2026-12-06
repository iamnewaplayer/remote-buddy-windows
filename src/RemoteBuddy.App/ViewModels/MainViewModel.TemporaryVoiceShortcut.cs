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
    private sealed record PendingVoiceShortcut(string? Shortcut);

    private string? _temporaryVoiceShortcut;
    private PendingVoiceShortcut? _pendingTemporaryVoiceShortcut;
    private DispatcherTimer? _temporaryVoiceShortcutTimer;

    public string? TemporaryVoiceShortcutStatus => _pendingTemporaryVoiceShortcut is { } pending
        ? pending.Shortcut is { } next
            ? AppLocalization.Format("TempVoice_PendingSet", next)
            : AppLocalization.Get("TempVoice_PendingRestore")
        : _temporaryVoiceShortcut is { } active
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

        string? selected = _pendingTemporaryVoiceShortcut is { } pending ? pending.Shortcut : _temporaryVoiceShortcut;
        bool matchesDefault = NativeInputSender.AreShortcutsEquivalent(shortcut, _configService.Current.InputTool.Shortcut);
        string? next = matchesDefault || NativeInputSender.AreShortcutsEquivalent(shortcut, selected) ? null : shortcut;
        if (next == _temporaryVoiceShortcut || NativeInputSender.AreShortcutsEquivalent(next, _temporaryVoiceShortcut))
        {
            bool cancelled = _pendingTemporaryVoiceShortcut != null;
            _pendingTemporaryVoiceShortcut = null;
            _temporaryVoiceShortcutTimer?.Stop();
            OnPropertyChanged(nameof(TemporaryVoiceShortcutStatus));
            if (cancelled)
                ActionFeedbackCenter.RecordStatus(actionId, action, AppLocalization.Get("TempVoice_PendingCancelled"));
            else if (matchesDefault)
                ActionFeedbackCenter.RecordFailure(actionId, action, AppLocalization.Get("TempVoice_SameAsDefault"));
            return;
        }

        _pendingTemporaryVoiceShortcut = new(next);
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
        if (_pendingTemporaryVoiceShortcut is not { } pending || ActiveOnboardingVm != null) return;

        lock (_voiceLifecycleLock)
        {
            if (_liveVoiceToken != 0 || _activeVoiceSession != null || _bluetoothManager.IsStreaming ||
                _bluetoothManager.SessionState != BluetoothSessionState.Idle) return;

            _temporaryVoiceShortcut = pending.Shortcut;
            _pendingTemporaryVoiceShortcut = null;
        }

        _temporaryVoiceShortcutTimer?.Stop();
        UpdateVoiceKeyGuard();
        OnPropertyChanged(nameof(TemporaryVoiceShortcutStatus));
        ActionFeedbackCenter.RecordStatus(
            nameof(ButtonAction.TemporaryVoiceShortcut),
            ButtonActionCatalog.GetDisplayName(ButtonAction.TemporaryVoiceShortcut),
            TemporaryVoiceShortcutStatus ?? AppLocalization.Format("TempVoice_Restored", _configService.Current.InputTool.Shortcut));
    }

    private void ClearTemporaryVoiceShortcut()
    {
        _temporaryVoiceShortcut = null;
        _pendingTemporaryVoiceShortcut = null;
        _temporaryVoiceShortcutTimer?.Stop();
        OnPropertyChanged(nameof(TemporaryVoiceShortcutStatus));
    }
}
