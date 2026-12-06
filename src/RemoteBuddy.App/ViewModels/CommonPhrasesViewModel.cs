// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RemoteBuddy.Core.Config;
using RemoteBuddy.Core.Localization;
using RemoteBuddy.Core.Models;

namespace RemoteBuddy.App.ViewModels;

public sealed record CommonPhraseButtonBadge(RemoteButton Button, string ShortText);

public sealed class CommonPhraseItemViewModel
{
    public string Id { get; init; } = string.Empty;
    public string Label { get; init; } = string.Empty;
    public string Text { get; init; } = string.Empty;
    public bool IsSelected { get; init; }
    public IReadOnlyList<CommonPhraseButtonBadge> AssignedBadges { get; init; } = [];
}

public sealed class CommonPhrasePositionItem
{
    public RemoteButton Button { get; init; }
    public string ShortTitle { get; init; } = string.Empty;
    public string AssignedLabel { get; init; } = string.Empty;
    public bool IsAssigned { get; init; }
    public bool IsSelected { get; init; }
}

public sealed class CommonPhrasePositionRow
{
    public CommonPhrasePositionItem? Left { get; init; }
    public CommonPhrasePositionItem? Right { get; init; }
    public bool HasLeft => Left != null;
    public bool HasRight => Right != null;
}

public partial class CommonPhrasesViewModel : ObservableObject
{
    private readonly CommonPhraseStore _store;
    private readonly Func<RemoteModelType?> _getRemoteModel;
    private readonly Action _returnToMapping;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AssignInstructionText))]
    private RemoteButton? _selectedButton;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanDelete))]
    [NotifyPropertyChangedFor(nameof(CanMoveSelected))]
    private string? _selectedPhraseId;

    [ObservableProperty]
    private string _searchText = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSave))]
    private string _editLabel = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSave))]
    [NotifyPropertyChangedFor(nameof(CharacterCountText))]
    [NotifyPropertyChangedFor(nameof(IsOverCharacterLimit))]
    [NotifyPropertyChangedFor(nameof(WhitespaceHint))]
    [NotifyPropertyChangedFor(nameof(HasWhitespaceHint))]
    private string _editText = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStatusMessage))]
    private string _statusMessage = string.Empty;

    [ObservableProperty]
    private bool _isStatusError;

    public ObservableCollection<CommonPhraseItemViewModel> FilteredPhrases { get; } = new();
    public ObservableCollection<CommonPhrasePositionItem> ExtraButtons { get; } = new();
    public ObservableCollection<CommonPhrasePositionRow> ExtraButtonRows { get; } = new();

    public CommonPhrasePositionItem? PadOk { get; private set; }
    public CommonPhrasePositionItem? PadUp { get; private set; }
    public CommonPhrasePositionItem? PadDown { get; private set; }
    public CommonPhrasePositionItem? PadLeft { get; private set; }
    public CommonPhrasePositionItem? PadRight { get; private set; }

    public bool HasStatusMessage => !string.IsNullOrEmpty(StatusMessage);
    public bool ShowBasePadButtons => CommonPhraseStore.SupportsBaseButtons(_getRemoteModel());
    public bool IsArchiveReadBlocked => _store.IsReadBlocked;
    public bool CanUseArchive => !IsArchiveReadBlocked;
    public string ArchiveNotice => IsArchiveReadBlocked
        ? AppLocalization.Get("CommonPhrases_ReadBlocked")
        : _store.DamagedArchiveBackupPath is { } backup
            ? AppLocalization.Format("CommonPhrases_BackupKept", Path.GetFileName(backup))
            : _store.HasDamagedArchive
                ? AppLocalization.Get("CommonPhrases_DamagedArchive")
                : string.Empty;
    public bool HasArchiveNotice => !string.IsNullOrEmpty(ArchiveNotice);
    public bool CanDelete => CanUseArchive && !string.IsNullOrEmpty(SelectedPhraseId);
    public bool CanMoveSelected => CanDelete;
    public bool IsOverCharacterLimit => EditText.Length > CommonPhrase.MaximumTextLength;
    public string CharacterCountText => AppLocalization.Format("CommonPhrases_CharCount", EditText.Length, CommonPhrase.MaximumTextLength);

    public string WhitespaceHint => CommonPhrase.GetBoundaryWhitespaceState(EditText) switch
    {
        CommonPhraseBoundaryWhitespace.TrailingOnly => AppLocalization.Get("CommonPhrases_Whitespace_Trailing"),
        CommonPhraseBoundaryWhitespace.LeadingOnly => AppLocalization.Get("CommonPhrases_Whitespace_Leading"),
        CommonPhraseBoundaryWhitespace.Both => AppLocalization.Get("CommonPhrases_Whitespace_Both"),
        _ => string.Empty
    };

    public bool HasWhitespaceHint => !string.IsNullOrEmpty(WhitespaceHint);

    public bool CanSave =>
        CanUseArchive &&
        !string.IsNullOrWhiteSpace(EditText) &&
        !string.IsNullOrWhiteSpace(EditLabel) &&
        EditText.Length <= CommonPhrase.MaximumTextLength &&
        EditLabel.Length <= CommonPhrase.MaximumLabelLength;

    public string AssignInstructionText => SelectedButton == null
        ? AppLocalization.Get("CommonPhrases_SelectSlotFirst")
        : AppLocalization.Get("CommonPhrases_ChooseToAssign");

    internal void RefreshLocalization()
    {
        OnPropertyChanged(nameof(CharacterCountText));
        OnPropertyChanged(nameof(WhitespaceHint));
        OnPropertyChanged(nameof(AssignInstructionText));
        Refresh();
    }

    public CommonPhrasesViewModel(CommonPhraseStore store, Func<RemoteModelType?> getRemoteModel, Action returnToMapping)
    {
        _store = store;
        _getRemoteModel = getRemoteModel;
        _returnToMapping = returnToMapping;
        _store.Changed += Refresh;

        var first = _store.Archive.Entries.FirstOrDefault();
        if (first != null)
        {
            SelectedPhraseId = first.Id;
            EditLabel = first.Label;
            EditText = first.Text;
        }
        Refresh();
    }

    partial void OnSearchTextChanged(string value) => RebuildLibrary();

    public void Refresh()
    {
        OnPropertyChanged(nameof(IsArchiveReadBlocked));
        OnPropertyChanged(nameof(CanUseArchive));
        OnPropertyChanged(nameof(ArchiveNotice));
        OnPropertyChanged(nameof(HasArchiveNotice));
        OnPropertyChanged(nameof(CanDelete));
        OnPropertyChanged(nameof(CanMoveSelected));
        OnPropertyChanged(nameof(CanSave));

        var model = _getRemoteModel();
        if (SelectedButton is { } btn && !CommonPhraseStore.GetButtons(model).Contains(btn))
        {
            SelectedButton = null;
        }

        PadOk = BuildPositionItem(RemoteButton.Ok);
        PadUp = BuildPositionItem(RemoteButton.Up);
        PadDown = BuildPositionItem(RemoteButton.Down);
        PadLeft = BuildPositionItem(RemoteButton.Left);
        PadRight = BuildPositionItem(RemoteButton.Right);
        OnPropertyChanged(nameof(ShowBasePadButtons));
        OnPropertyChanged(nameof(PadOk));
        OnPropertyChanged(nameof(PadUp));
        OnPropertyChanged(nameof(PadDown));
        OnPropertyChanged(nameof(PadLeft));
        OnPropertyChanged(nameof(PadRight));

        ExtraButtons.Clear();
        ExtraButtonRows.Clear();
        foreach (var row in CommonPhraseStore.GetExtraButtonRows(model))
        {
            var left = row.Length > 0 && row[0] is { } leftButton ? BuildPositionItem(leftButton) : null;
            var right = row.Length > 1 && row[1] is { } rightButton ? BuildPositionItem(rightButton) : null;
            if (left != null) ExtraButtons.Add(left);
            if (right != null) ExtraButtons.Add(right);
            ExtraButtonRows.Add(new CommonPhrasePositionRow
            {
                Left = left,
                Right = right
            });
        }

        RebuildLibrary();
    }

    [RelayCommand]
    public void SelectPosition(RemoteButton button)
    {
        var model = _getRemoteModel();
        if (!CommonPhraseStore.GetButtons(model).Contains(button))
        {
            SelectedButton = null;
            Refresh();
            return;
        }

        SelectedButton = button;
        var assigned = _store.GetPhrase(button);
        LoadIntoEditor(assigned);
        StatusMessage = string.Empty;
        Refresh();
    }

    [RelayCommand]
    public void ChoosePhrase(string phraseId)
    {
        var phrase = _store.Archive.Entries.FirstOrDefault(e => string.Equals(e.Id, phraseId, StringComparison.Ordinal));
        if (phrase == null) return;

        LoadIntoEditor(phrase);
        if (CanUseArchive && SelectedButton is { } button &&
            CommonPhraseStore.GetButtons(_getRemoteModel()).Contains(button))
        {
            try
            {
                _store.Assign(button, phrase.Id);
                SetStatus(AppLocalization.Get("CommonPhrases_Saved"), isError: false);
            }
            catch
            {
                SetStatus(AppLocalization.Get("CommonPhrases_AssignFailed"), isError: true);
            }
        }
        else
        {
            StatusMessage = string.Empty;
        }
        Refresh();
    }

    [RelayCommand]
    public void NewPhrase()
    {
        SelectedButton = null;
        LoadIntoEditor(null);
        StatusMessage = string.Empty;
        Refresh();
    }

    [RelayCommand]
    public void SavePhrase()
    {
        if (!CanSave) return;
        try
        {
            var phrase = new CommonPhrase
            {
                Id = SelectedPhraseId ?? ("user-" + Guid.NewGuid().ToString("N")),
                Label = EditLabel.Trim(),
                Text = EditText
            };
            string savedId = _store.SavePhrase(phrase, SelectedPhraseId);
            var saved = _store.Archive.Entries.FirstOrDefault(e => e.Id == savedId);
            LoadIntoEditor(saved);
            SetStatus(AppLocalization.Get("CommonPhrases_Saved"), isError: false);
            Refresh();
        }
        catch
        {
            SetStatus(AppLocalization.Get("CommonPhrases_SaveFailed"), isError: true);
        }
    }

    [RelayCommand]
    public void DeletePhrase()
    {
        if (!CanDelete) return;
        try
        {
            _store.Delete(SelectedPhraseId!);
            LoadIntoEditor(_store.Archive.Entries.FirstOrDefault());
            SetStatus(AppLocalization.Get("CommonPhrases_Deleted"), isError: false);
            Refresh();
        }
        catch
        {
            SetStatus(AppLocalization.Get("CommonPhrases_DeleteFailed"), isError: true);
        }
    }

    [RelayCommand]
    public void MoveUp() => MoveSelectedPhrase(-1);

    [RelayCommand]
    public void MoveDown() => MoveSelectedPhrase(1);

    private void MoveSelectedPhrase(int offset)
    {
        if (!CanUseArchive || string.IsNullOrEmpty(SelectedPhraseId)) return;
        try
        {
            _store.Move(SelectedPhraseId, offset);
            SetStatus(AppLocalization.Get("CommonPhrases_Saved"), isError: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SetStatus(AppLocalization.Get("CommonPhrases_OrderSaveFailed"), isError: true);
        }
    }

    public bool TryImportJson(string json)
    {
        try
        {
            _store.ImportJson(json);
            SelectedButton = null;
            LoadIntoEditor(_store.Archive.Entries.FirstOrDefault());
            SetStatus(AppLocalization.Get("CommonPhrases_Imported"), isError: false);
            Refresh();
            return true;
        }
        catch
        {
            SetStatus(AppLocalization.Get("CommonPhrases_ImportInvalid"), isError: true);
            return false;
        }
    }

    public async Task ImportFileAsync(string path)
    {
        try
        {
            string? json = await Task.Run(() =>
            {
                using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                long length = file.Length;
                if (length > CommonPhraseStore.MaximumImportBytes) return null;

                var content = new byte[(int)length];
                file.ReadExactly(content);
                using var reader = new StreamReader(new MemoryStream(content));
                return reader.ReadToEnd();
            });

            if (json == null)
                SetStatus(AppLocalization.Get("CommonPhrases_ImportTooLarge"), isError: true);
            else
                TryImportJson(json);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SetStatus(AppLocalization.Get("CommonPhrases_ImportReadFailed"), isError: true);
        }
    }

    public async Task ExportFileAsync(string path)
    {
        try
        {
            string json = _store.ExportJson();
            await Task.Run(() => File.WriteAllText(path, json));
            SetStatus(AppLocalization.Get("CommonPhrases_Exported"), isError: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SetStatus(AppLocalization.Get("CommonPhrases_ExportWriteFailed"), isError: true);
        }
    }

    [RelayCommand]
    public void RetryArchiveRead()
    {
        if (!IsArchiveReadBlocked || !_store.RetryRead()) return;

        SelectedButton = null;
        LoadIntoEditor(_store.Archive.Entries.FirstOrDefault());
        StatusMessage = string.Empty;
        Refresh();
    }

    [RelayCommand]
    public void Return() => _returnToMapping();

    public static string GetShortButtonGlyph(RemoteButton button) => button switch
    {
        RemoteButton.Ok => "OK",
        RemoteButton.Up => "▲",
        RemoteButton.Down => "▼",
        RemoteButton.Left => "◀",
        RemoteButton.Right => "▶",
        RemoteButton.Home => "⌂",
        RemoteButton.Mute => "🔇",
        RemoteButton.VolumeUp => "🔊+",
        RemoteButton.VolumeDown => "🔉−",
        RemoteButton.Menu => "≡",
        RemoteButton.LiveTv => "TV",
        RemoteButton.YouTube => "YT",
        RemoteButton.Netflix => "NF",
        RemoteButton.Power => "⏻",
        RemoteButton.Input => "⏏",
        RemoteButton.Custom => "★",
        _ => button.ToString()
    };

    private CommonPhrasePositionItem BuildPositionItem(RemoteButton button)
    {
        var phrase = _store.GetPhrase(button);
        return new CommonPhrasePositionItem
        {
            Button = button,
            ShortTitle = GetShortButtonGlyph(button),
            AssignedLabel = phrase?.Label ?? AppLocalization.Get("CommonPhrases_Unassigned"),
            IsAssigned = phrase != null,
            IsSelected = SelectedButton == button
        };
    }

    private void RebuildLibrary()
    {
        var buttons = CommonPhraseStore.GetButtons(_getRemoteModel());
        string query = SearchText.Trim();
        FilteredPhrases.Clear();

        foreach (var entry in _store.Archive.Entries)
        {
            if (!string.IsNullOrEmpty(query) &&
                !entry.Label.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                !entry.Text.Contains(query, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var badges = buttons
                .Where(btn => _store.GetPhrase(btn)?.Id == entry.Id)
                .Select(btn => new CommonPhraseButtonBadge(btn, GetShortButtonGlyph(btn)))
                .ToArray();

            FilteredPhrases.Add(new CommonPhraseItemViewModel
            {
                Id = entry.Id,
                Label = entry.Label,
                Text = entry.Text,
                IsSelected = string.Equals(SelectedPhraseId, entry.Id, StringComparison.Ordinal),
                AssignedBadges = badges
            });
        }
    }

    private void LoadIntoEditor(CommonPhrase? phrase)
    {
        SelectedPhraseId = phrase?.Id;
        EditLabel = phrase?.Label ?? string.Empty;
        EditText = phrase?.Text ?? string.Empty;
    }

    private void SetStatus(string message, bool isError)
    {
        StatusMessage = message;
        IsStatusError = isError;
    }
}
