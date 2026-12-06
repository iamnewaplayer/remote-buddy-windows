// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using RemoteBuddy.App.ViewModels;
using RemoteBuddy.Core.Config;
using RemoteBuddy.Core.Models;
using Xunit;

namespace RemoteBuddy.Tests;

public sealed class CommonPhraseStoreTests : IDisposable
{
    private readonly string _tempDir;

    public CommonPhraseStoreTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "rb-phrases-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true); } catch { }
    }

    [Fact]
    public void Store_Initializes12BuiltInsAndModelButtons()
    {
        var store = new CommonPhraseStore(Path.Combine(_tempDir, "phrases.json"));
        Assert.Equal(12, store.Archive.Entries.Count);
        Assert.Equal("好的", store.GetPhrase(RemoteButton.Ok)?.Text);
        Assert.Equal("继续", store.GetPhrase(RemoteButton.Left)?.Text);
        Assert.Equal("按这个方案执行", store.GetPhrase(RemoteButton.Right)?.Text);
        Assert.Equal("解释清楚一点", store.GetPhrase(RemoteButton.Up)?.Text);
        Assert.Equal("先给我一个计划", store.GetPhrase(RemoteButton.Down)?.Text);

        Assert.Contains(RemoteButton.YouTube, CommonPhraseStore.GetButtons(RemoteModelType.GoogleG9N9N));
        Assert.Contains(RemoteButton.Custom, CommonPhraseStore.GetButtons(RemoteModelType.GoogleGY3LE));
        Assert.True(CommonPhraseStore.SupportsBaseButtons(RemoteModelType.GoogleG9N9N));
        Assert.True(CommonPhraseStore.SupportsBaseButtons(RemoteModelType.GoogleGY3LE));

        Assert.False(CommonPhraseStore.SupportsBaseButtons(RemoteModelType.XiaomiRC003));
        Assert.DoesNotContain(RemoteButton.Ok, CommonPhraseStore.GetButtons(RemoteModelType.XiaomiRC003));
        Assert.DoesNotContain(RemoteButton.Up, CommonPhraseStore.GetButtons(RemoteModelType.XiaomiRC003));
        Assert.DoesNotContain(RemoteButton.Menu, CommonPhraseStore.GetButtons(RemoteModelType.XiaomiRC003));

        Assert.False(CommonPhraseStore.SupportsBaseButtons(RemoteModelType.T1Remote));
        Assert.DoesNotContain(RemoteButton.Ok, CommonPhraseStore.GetButtons(RemoteModelType.T1Remote));
        Assert.DoesNotContain(RemoteButton.Power, CommonPhraseStore.GetButtons(RemoteModelType.T1Remote));
        Assert.DoesNotContain(RemoteButton.Menu, CommonPhraseStore.GetButtons(RemoteModelType.T1Remote));
    }

    [Fact]
    public void EditingBuiltInForksToUserEntryAndRebindsAssignedButtons()
    {
        string path = Path.Combine(_tempDir, "phrases.json");
        var store = new CommonPhraseStore(path);

        string newId = store.SavePhrase(new CommonPhrase { Label = "收到", Text = "收到，马上处理" }, "builtin-1");
        Assert.StartsWith("user-", newId);
        Assert.Equal("收到，马上处理", store.GetPhrase(RemoteButton.Ok)?.Text);

        var reloaded = new CommonPhraseStore(path);
        Assert.Equal("收到，马上处理", reloaded.GetPhrase(RemoteButton.Ok)?.Text);
    }

    [Fact]
    public void ExportImportRoundTrip_AndValidationRejectsInvalidData()
    {
        var store = new CommonPhraseStore(Path.Combine(_tempDir, "phrases.json"));
        string addedId = store.SavePhrase(new CommonPhrase { Label = "测试", Text = "测试内容 " }, null);
        store.Assign(RemoteButton.Home, addedId);

        string exported = store.ExportJson();
        Assert.Contains("remote.zfdang.com", exported);

        var secondStore = new CommonPhraseStore(Path.Combine(_tempDir, "phrases2.json"));
        secondStore.ImportJson(exported);
        Assert.Equal("测试内容 ", secondStore.GetPhrase(RemoteButton.Home)?.Text);
        Assert.Equal(CommonPhraseBoundaryWhitespace.TrailingOnly,
            CommonPhrase.GetBoundaryWhitespaceState(secondStore.GetPhrase(RemoteButton.Home)?.Text));

        Assert.Throws<InvalidDataException>(() => secondStore.ImportJson("{ \"schemaVersion\": 99, \"entries\": [] }"));
    }

    [Fact]
    public async Task LargestLegalArchive_CanBeExportedAndImportedFromFile()
    {
        string text = new string('中', CommonPhrase.MaximumTextLength - 2) + "𠮷";
        var entries = Enumerable.Range(0, CommonPhraseStore.MaximumEntries).Select(index => new CommonPhrase
        {
            Id = $"{index:D3}" + new string('中', CommonPhrase.MaximumIdLength - 3),
            Label = new string('&', CommonPhrase.MaximumLabelLength),
            Text = text
        }).ToList();
        var archive = new CommonPhraseArchive { Entries = entries, Bindings = { ["home"] = entries[0].Id } };
        var source = new CommonPhraseStore(Path.Combine(_tempDir, "source.json"));
        source.ImportJson(System.Text.Json.JsonSerializer.Serialize(archive));
        string exportedFile = Path.Combine(_tempDir, "exported.json");
        var exporting = new CommonPhrasesViewModel(source, () => null, () => { });
        await exporting.ExportFileAsync(exportedFile);

        Assert.False(exporting.IsStatusError);
        Assert.InRange(new FileInfo(exportedFile).Length, 4_000_001L, CommonPhraseStore.MaximumImportBytes);

        var destination = new CommonPhraseStore(Path.Combine(_tempDir, "restored.json"));
        var importing = new CommonPhrasesViewModel(destination, () => null, () => { });
        await importing.ImportFileAsync(exportedFile);

        Assert.False(importing.IsStatusError);
        Assert.Equal(CommonPhraseStore.MaximumEntries, destination.Archive.Entries.Count);
        Assert.Equal(text, destination.GetPhrase(RemoteButton.Home)?.Text);
    }

    [Fact]
    public void EditingAfterMalformedArchivePreservesOriginalBytes()
    {
        string path = Path.Combine(_tempDir, "phrases.json");
        var original = new CommonPhraseStore(path);
        original.SavePhrase(new CommonPhrase { Label = "保留", Text = "可以恢复的内容" }, null);
        File.AppendAllText(path, "invalid trailing data");
        byte[] damagedBytes = File.ReadAllBytes(path);

        var store = new CommonPhraseStore(path);
        var vm = new CommonPhrasesViewModel(store, () => null, () => { });
        Assert.True(store.HasDamagedArchive);
        Assert.True(vm.HasArchiveNotice);
        Assert.Null(store.DamagedArchiveBackupPath);
        Assert.Equal(damagedBytes, File.ReadAllBytes(path));

        store.SavePhrase(new CommonPhrase { Label = "新的", Text = "新的内容" }, null);

        string backup = Assert.IsType<string>(store.DamagedArchiveBackupPath);
        Assert.Equal(damagedBytes, File.ReadAllBytes(backup));
        Assert.Contains(Path.GetFileName(backup), vm.ArchiveNotice);
        Assert.Contains(new CommonPhraseStore(path).Archive.Entries, phrase => phrase.Text == "新的内容");
    }

    [Fact]
    public void UnreadableArchiveBlocksWritesUntilItCanBeRead()
    {
        string path = Path.Combine(_tempDir, "phrases.json");
        var original = new CommonPhraseStore(path);
        original.SavePhrase(new CommonPhrase { Label = "保留", Text = "原有短语" }, null);

        CommonPhraseStore store;
        CommonPhrasesViewModel vm;
        using (File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            store = new CommonPhraseStore(path);
            vm = new CommonPhrasesViewModel(store, () => null, () => { });
            Assert.True(vm.IsArchiveReadBlocked);
            Assert.NotNull(vm.SelectedPhraseId);
            Assert.False(vm.CanDelete);
            string statusBeforeDelete = vm.StatusMessage;
            vm.DeletePhrase();
            Assert.Equal(statusBeforeDelete, vm.StatusMessage);
            Assert.Throws<IOException>(() => store.Move("builtin-1", 1));
            Assert.False(store.RetryRead());
        }

        vm.RetryArchiveReadCommand.Execute(null);
        Assert.False(vm.IsArchiveReadBlocked);
        Assert.False(vm.HasArchiveNotice);
        Assert.Contains(store.Archive.Entries, phrase => phrase.Text == "原有短语");
        Assert.Null(store.DamagedArchiveBackupPath);
    }

    [Fact]
    public void ReorderWriteFailurePreservesOrderAndEditorState()
    {
        string path = Path.Combine(_tempDir, "phrases.json");
        var store = new CommonPhraseStore(path);
        var vm = new CommonPhrasesViewModel(store, () => null, () => { });
        var originalOrder = store.Archive.Entries.Select(phrase => phrase.Id).ToArray();
        string? originalSelection = vm.SelectedPhraseId;
        vm.EditText = "尚未保存的编辑";
        Directory.CreateDirectory(path);

        vm.MoveDownCommand.Execute(null);

        Assert.Equal(originalOrder, store.Archive.Entries.Select(phrase => phrase.Id));
        Assert.Equal(originalSelection, vm.SelectedPhraseId);
        Assert.Equal("尚未保存的编辑", vm.EditText);
        Assert.True(vm.IsStatusError);

        Directory.Delete(path);
        vm.MoveDownCommand.Execute(null);
        Assert.Equal(originalSelection, store.Archive.Entries[1].Id);
        Assert.False(vm.IsStatusError);
    }

    [Fact]
    public void Routing_ClaimsInsertAndExitButtons_AndConsumesHeldReleases()
    {
        var routing = new CommonPhraseRouting();
        routing.Open("hid:01", CommonPhraseStore.GetButtons(RemoteModelType.GoogleG9N9N));

        Assert.True(routing.Claims(RemoteButton.Ok, "hid:01"));
        Assert.True(routing.Claims(RemoteButton.Back, "hid:01"));
        Assert.False(routing.Claims(RemoteButton.Ok, "hid:02"));

        var insert = routing.Handle(RemoteButton.Ok, isDown: true, "hid:01");
        Assert.Equal(CommonPhraseRoutingAction.Insert, insert.Action);
        Assert.Equal(RemoteButton.Ok, insert.Button);

        // Held release after selection must still be consumed
        Assert.True(routing.Claims(RemoteButton.Ok, "hid:01"));
        var release = routing.Handle(RemoteButton.Ok, isDown: false, "hid:01");
        Assert.Equal(CommonPhraseRoutingAction.Consumed, release.Action);
        Assert.False(routing.Claims(RemoteButton.Ok, "hid:01"));

        // Xiaomi excludes native-keyboard Ok/arrows from phrase claims while keeping non-keyboard buttons and exit keys
        routing.Open("hid:mi", CommonPhraseStore.GetButtons(RemoteModelType.XiaomiRC003));
        Assert.False(routing.Claims(RemoteButton.Ok, "hid:mi"));
        Assert.False(routing.Claims(RemoteButton.Up, "hid:mi"));
        Assert.False(routing.Claims(RemoteButton.Menu, "hid:mi"));
        Assert.True(routing.Claims(RemoteButton.Back, "hid:mi"));
    }

    [Fact]
    public void CommonPhrasesViewModel_AssignAndSearchWorkTogether()
    {
        var store = new CommonPhraseStore(Path.Combine(_tempDir, "phrases-vm.json"));
        bool returned = false;
        var vm = new CommonPhrasesViewModel(store, () => RemoteModelType.XiaomiRC003, () => returned = true);

        Assert.Equal(3, vm.ExtraButtonRows.Count);
        Assert.Null(vm.ExtraButtonRows[0].Left);
        Assert.Equal(RemoteButton.VolumeUp, vm.ExtraButtonRows[0].Right?.Button);
        Assert.Equal(RemoteButton.Home, vm.ExtraButtonRows[1].Left?.Button);
        Assert.Equal(RemoteButton.VolumeDown, vm.ExtraButtonRows[1].Right?.Button);
        Assert.Null(vm.ExtraButtonRows[2].Left);
        Assert.Equal(RemoteButton.LiveTv, vm.ExtraButtonRows[2].Right?.Button);

        vm.SelectPosition(RemoteButton.LiveTv);
        vm.ChoosePhrase("builtin-12");
        Assert.Equal("builtin-12", store.GetPhrase(RemoteButton.LiveTv)?.Id);

        vm.SearchText = "补充";
        Assert.Single(vm.FilteredPhrases);

        vm.Return();
        Assert.True(returned);
    }

    [Fact]
    public void Gy3leExtraRowsAndStarImportAlias_WorkCleanly()
    {
        var rows = CommonPhraseStore.GetExtraButtonRows(RemoteModelType.GoogleGY3LE);
        Assert.Equal(3, rows.Count);
        Assert.Equal([RemoteButton.Mute, RemoteButton.Home], rows[0]);
        Assert.Equal([RemoteButton.YouTube, RemoteButton.Netflix], rows[1]);
        Assert.Equal([RemoteButton.Power, RemoteButton.Custom], rows[2]);

        Assert.True(CommonPhraseStore.TryFromKey("star", out var mapped));
        Assert.Equal(RemoteButton.Custom, mapped);
        Assert.Equal("custom", CommonPhraseStore.ToKey(RemoteButton.Custom));

        var store = new CommonPhraseStore(Path.Combine(_tempDir, "star-import.json"));
        const string macImportJson = """
        {
          "schemaVersion": 2,
          "entries": [
            { "id": "user-star", "label": "星标语", "text": "来自 macOS 的常用语" }
          ],
          "bindings": {
            "star": "user-star"
          }
        }
        """;
        store.ImportJson(macImportJson);
        Assert.Equal("来自 macOS 的常用语", store.GetPhrase(RemoteButton.Custom)?.Text);
    }
}
