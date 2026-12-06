// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RemoteBuddy.App.Services;
using RemoteBuddy.Core.Diagnostics;
using RemoteBuddy.Core.Localization;

namespace RemoteBuddy.App.ViewModels;

public partial class AboutViewModel
{
    private enum UpdateCheckState
    {
        None,
        Checking,
        NoVersion,
        NewerThanGitHub,
        NewerThanWebsite,
        UpToDate,
        Failed
    }

    private readonly Func<CancellationToken, Task<WindowsRelease>> _fetchRelease;
    private CancellationTokenSource? _updateCheck;
    private bool _updatePageActive;
    private bool _receiveUpdateNotifications;
    private UpdateCheckState _updateCheckState;

    public bool ReceiveUpdateNotifications
    {
        get => _receiveUpdateNotifications;
        set
        {
            if (!SetProperty(ref _receiveUpdateNotifications, value)) return;

            _config?.Update(cfg => cfg.ReceiveUpdateNotifications = value);
            if (!value) HasUpdateBadge = false;
            ResetUpdateCheck();
            if (_updatePageActive) _ = CheckForUpdateReminderAsync();
        }
    }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CheckForUpdatesCommand))]
    private bool _isCheckingForUpdates;

    [ObservableProperty]
    private string _updateStatus = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UpdateBadgeDescription))]
    private bool _hasUpdateBadge;

    public string UpdateBadgeDescription => HasUpdateBadge ? AppLocalization.Get("About_Update_Badge") : string.Empty;

    private WindowsRelease? _availableRelease;
    internal WindowsRelease? AvailableRelease
    {
        get => _availableRelease;
        private set
        {
            if (!SetProperty(ref _availableRelease, value)) return;
            OnPropertyChanged(nameof(AvailableVersionText));
            OnPropertyChanged(nameof(AvailablePackageText));
            OnPropertyChanged(nameof(HasAvailableRelease));
        }
    }

    public bool HasAvailableRelease => AvailableRelease != null;

    public string AvailableVersionText => AvailableRelease is { } release
        ? AppLocalization.Format(
            "About_Update_Available",
            AppLocalization.Get(release.FromGitHub ? "About_Update_Source_GitHub" : "About_Update_Source_Website"),
            release.Tag)
        : string.Empty;

    public string AvailablePackageText => AvailableRelease?.PackageDescription ?? string.Empty;

    internal Task SetUpdatePageActiveAsync(bool active)
    {
        if (_updatePageActive == active) return Task.CompletedTask;
        _updatePageActive = active;
        ResetUpdateCheck();
        return active ? CheckForUpdateReminderAsync() : Task.CompletedTask;
    }

    internal Task CheckForUpdateReminderAsync() =>
        ReceiveUpdateNotifications ? QueryReleaseAsync(manual: false) : Task.CompletedTask;

    internal void ResetUpdateCheck()
    {
        var pending = _updateCheck;
        _updateCheck = null;
        pending?.Cancel();
        IsCheckingForUpdates = false;
        AvailableRelease = null;
        SetUpdateState(UpdateCheckState.None, showStatus: false);
    }

    private bool CanCheckForUpdates() => !IsCheckingForUpdates;

    [RelayCommand(CanExecute = nameof(CanCheckForUpdates))]
    private Task CheckForUpdatesAsync() => QueryReleaseAsync(manual: true);

    private void SetUpdateState(UpdateCheckState state, bool showStatus)
    {
        _updateCheckState = showStatus ? state : UpdateCheckState.None;
        UpdateStatus = showStatus ? FormatUpdateState(state) : string.Empty;
    }

    private static string FormatUpdateState(UpdateCheckState state) => state switch
    {
        UpdateCheckState.Checking => AppLocalization.Get("About_Update_Checking"),
        UpdateCheckState.NoVersion => AppLocalization.Get("About_Update_NoVersion"),
        UpdateCheckState.NewerThanGitHub => AppLocalization.Get("About_Update_NewerThanGitHub"),
        UpdateCheckState.NewerThanWebsite => AppLocalization.Get("About_Update_NewerThanWebsite"),
        UpdateCheckState.UpToDate => AppLocalization.Get("About_Update_UpToDate"),
        UpdateCheckState.Failed => AppLocalization.Get("About_Update_Failed"),
        _ => string.Empty
    };

    private async Task QueryReleaseAsync(bool manual)
    {
        if (_updateCheck != null) return;

        using var request = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        _updateCheck = request;
        IsCheckingForUpdates = true;
        AvailableRelease = null;
        SetUpdateState(UpdateCheckState.Checking, showStatus: manual);

        try
        {
            var latest = await _fetchRelease(request.Token);
            if (!ReferenceEquals(_updateCheck, request)) return;

            if (WindowsRelease.ParseVersion(AppVersion) is not { } installed)
            {
                HasUpdateBadge = false;
                SetUpdateState(UpdateCheckState.NoVersion, showStatus: manual);
                return;
            }

            int comparison = latest.Version.CompareTo(installed);
            HasUpdateBadge = comparison > 0;
            if (comparison > 0)
            {
                AvailableRelease = latest;
            }
            var state = comparison switch
            {
                < 0 => latest.FromGitHub ? UpdateCheckState.NewerThanGitHub : UpdateCheckState.NewerThanWebsite,
                0 => UpdateCheckState.UpToDate,
                _ => UpdateCheckState.None
            };
            SetUpdateState(state, showStatus: manual && state != UpdateCheckState.None);
        }
        catch (Exception error)
        {
            if (!ReferenceEquals(_updateCheck, request)) return;

            AppLogger.Warn($"Could not check for a Windows release: {error.Message}", "AboutViewModel");
            SetUpdateState(UpdateCheckState.Failed, showStatus: manual);
        }
        finally
        {
            if (ReferenceEquals(_updateCheck, request))
            {
                _updateCheck = null;
                IsCheckingForUpdates = false;
            }
        }
    }

    [RelayCommand]
    private void OpenUpdateDownload()
    {
        if (AvailableRelease is { } release) OpenUrl(release.DownloadPage);
    }
}
