using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace AtlasEditor;

public partial class MainWindow
{
    private readonly ConditionalWeakTable<Sprite[], Dictionary<PackSettings, AtlasPage[]>> _previewCache = new();
    private CancellationTokenSource? _previewCancellation;
    private AtlasPage[] _previewPages = [];
    private string? _previewMessage;
    private AtlasPage[] DisplayedPages => _pages.Length > 0 ? _pages : _previewPages;
    private bool PreviewStale => _pages.Length == 0 && _previewPages.Length > 0 && _previewCancellation is not null;

    private void AttachFolderMenu()
    {
        var export = EditorChrome.Item("导出当前图集", async (_, _) =>
        {
            if (FolderList.SelectedItem is FolderRow folder)
                await ExportAsync(folder.Id);
        });
        AttachListMenu(FolderList, EditorChrome.Item("重命名文件夹", RenameFolder_Click, "F2"),
            export, EditorChrome.Item("删除文件夹…", DeleteFolder_Click, "Delete"));
        FolderList.ContextMenu.Opened += (_, _) => export.IsEnabled = FolderList.SelectedItem is FolderRow { Count: > 0 };
    }

    private void AttachSpriteMenu()
    {
        var rename = EditorChrome.Item("重命名", Rename_Click, "F2");
        var replace = EditorChrome.Item("替换源图…", Replace_Click);
        var locate = EditorChrome.Item("定位到画布", Locate_Click);
        var move = new MenuItem { Header = "移动到图集文件夹" };
        var extract = EditorChrome.Item("拆出所选 PNG…", async (_, _) => await ExtractAsync(false));
        var extractAll = EditorChrome.Item("拆出全部 PNG…", async (_, _) => await ExtractAsync(true));
        var delete = EditorChrome.Item("删除所选精灵…", Delete_Click, "Delete");
        AttachListMenu(SpriteList, rename, replace, locate, move, extract, extractAll, delete);
        SpriteList.ContextMenu.Opened += (_, _) =>
        {
            rename.Header = _selected.Count > 1 ? "批量重命名…" : "重命名";
            replace.IsEnabled = Selected is not null;
            locate.IsEnabled = Selected is { } sprite && DisplayedSprite(sprite)?.Position is not null;
            PopulateMoveMenu(move);
        };
    }

    private void AttachListMenu(ListBox list, params MenuItem[] items)
    {
        list.ContextMenu = new ContextMenu();
        foreach (var item in items)
            list.ContextMenu.Items.Add(item);
        list.PreviewMouseRightButtonDown += (_, e) => e.Handled = true;
        list.ContextMenuOpening += (_, e) =>
        {
            if (_operation is not null)
            {
                e.Handled = true;
                return;
            }
            if (e.CursorLeft != -1 || e.CursorTop != -1)
            {
                var hit = list.InputHitTest(Mouse.GetPosition(list)) as DependencyObject;
                var row = hit is null ? null : ItemsControl.ContainerFromElement(list, hit) as ListBoxItem;
                if (row is null)
                {
                    e.Handled = true;
                    return;
                }
                SelectContextRow(list, row.Content);
                list.Focus();
            }
            e.Handled = list.SelectedItem is null;
        };
    }

    private void SelectContextRow(ListBox list, object item)
    {
        if (!list.SelectedItems.Contains(item))
            list.SelectedItem = item;
    }

    private void RestoreLibrarySplit()
    {
        var ratio = _preferences.LibraryFolderRatio;
        FolderPaneRow.Height = new GridLength(ratio, GridUnitType.Star);
        SpritePaneRow.Height = new GridLength(1 - ratio, GridUnitType.Star);
    }

    private void LibrarySplitter_DragCompleted(object sender, DragCompletedEventArgs e)
    {
        if (!e.Canceled)
            RememberLibrarySplit();
    }

    private void LibrarySplitter_KeyUp(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.Up or Key.Down)
            RememberLibrarySplit();
    }

    private void RememberLibrarySplit()
    {
        UpdateLayout();
        var height = FolderPaneRow.ActualHeight + SpritePaneRow.ActualHeight;
        if (height > 0)
            _preferences.SaveLibraryFolderRatio(FolderPaneRow.ActualHeight / height);
    }

    private void FocusFolder(Guid id)
    {
        ClearInspectorDrafts();
        _activeFolderId = id;
        _selected.Clear();
        _pageNumber = 1;
        IssuePanel.Visibility = Visibility.Collapsed;
        ImportNotice.Visibility = Visibility.Collapsed;
        var wasUpdating = _updating;
        _updating = true;
        SearchBox.Clear();
        _updating = wasUpdating;
    }

    private void SelectFolder(Guid id)
    {
        if (_activeFolderId == id)
            return;
        ApplyPendingInspectorEdits();
        FocusFolder(id);
        UpdateView(reset: true);
    }

    private void FolderList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_ready && !_updating && _operation is null && FolderList.SelectedItem is FolderRow folder)
            SelectFolder(folder.Id);
    }

    private void NewFolder_Click(object sender, RoutedEventArgs e)
    {
        ApplyPendingInspectorEdits();
        var suffix = 2;
        while (FolderNameExists($"atlas_{suffix}"))
            suffix++;
        var name = PromptWindow.Ask(this, "新建图集文件夹", "图集名称", _library.Folders.Length == 0 ? "atlas" : $"atlas_{suffix}");
        if (name is not null)
            TryUi(() => CreateFolder(name));
    }

    private void CreateFolder(string name)
    {
        ValidateFolderName(name);
        var folder = new AtlasFolder(Guid.NewGuid(), CreateAtlas(name));
        CommitLibrary(_library with { Folders = [.. _library.Folders, folder] }, $"已新建图集文件夹「{name}」", folder.Id);
    }

    private AtlasProject CreateAtlas(string name = "atlas") => new(name, _preferences.Current.NewAtlas, []);

    private void AddImportedSprites(Sprite[] sprites, string status)
    {
        _operation?.Token.ThrowIfCancellationRequested();
        if (sprites.Length == 0)
            return;
        if (ActiveFolder is { } folder)
        {
            Commit(folder.Atlas with { Sprites = [.. folder.Atlas.Sprites, .. sprites] }, status);
            return;
        }
        var first = new AtlasFolder(Guid.NewGuid(), CreateAtlas() with { Sprites = sprites });
        CommitLibrary(_library with { Folders = [first] }, $"已创建「{first.Atlas.Name}」 · {status}", first.Id);
    }

    private void RenameFolder_Click(object sender, RoutedEventArgs e)
    {
        ApplyPendingInspectorEdits();
        if (ActiveFolder is null)
            return;
        AtlasNameBox.BringIntoView();
        AtlasNameBox.Focus();
        AtlasNameBox.SelectAll();
    }

    private void DeleteFolder_Click(object sender, RoutedEventArgs e)
    {
        ApplyPendingInspectorEdits();
        if (ActiveFolder is not { } folder)
            return;
        var name = folder.Atlas.Name;
        if (NoticeWindow.Ask(this, "删除图集文件夹", $"删除「{name}」及其中的 {folder.Atlas.Sprites.Length} 张精灵？此操作可撤销。",
                "删除", cancelIsDefault: true) != true)
            return;
        var remaining = _library.Folders.Where(item => item.Id != folder.Id).ToArray();
        CommitLibrary(_library with { Folders = remaining }, $"已删除图集文件夹「{name}」", remaining.FirstOrDefault()?.Id ?? Guid.Empty);
    }

    private bool FolderNameExists(string name, Guid? except = null) => _library.Folders.Any(folder =>
        folder.Id != except && string.Equals(folder.Atlas.Name, name, StringComparison.OrdinalIgnoreCase));

    private void ValidateFolderName(string name, Guid? except = null)
    {
        CocosAtlas.ValidatePrefix(name);
        if (FolderNameExists(name, except))
            throw new InvalidDataException($"图集文件夹「{name}」已存在。");
    }

    private void PopulateMoveMenu(MenuItem menu)
    {
        menu.Items.Clear();
        foreach (var target in _library.Folders.Where(folder => folder.Id != _activeFolderId))
            menu.Items.Add(EditorChrome.Item(target.Atlas.Name, (_, _) => MoveSelectedToFolder(target.Id)));
        menu.IsEnabled = _selected.Count > 0 && menu.Items.Count > 0;
    }

    private void MoveSelectedToFolder(Guid targetId)
    {
        var moved = _project.Sprites.Where(sprite => _selected.Contains(sprite.Id))
            .Select(sprite => sprite with { Position = null }).ToArray();
        if (moved.Length == 0 || _library.Folders.FirstOrDefault(folder => folder.Id == targetId) is not { } target ||
            targetId == _activeFolderId)
            return;

        var source = _project with { Sprites = _project.Sprites.Where(sprite => !_selected.Contains(sprite.Id)).ToArray() };
        var destination = target.Atlas with { Sprites = [.. target.Atlas.Sprites, .. moved] };
        var folders = _library.Folders.Select(folder => folder.Id == _activeFolderId ? folder with { Atlas = source } :
            folder.Id == targetId ? folder with { Atlas = destination } : folder).ToArray();
        CommitLibrary(_library with { Folders = folders }, $"已将 {moved.Length} 张精灵移动到「{destination.Name}」");
    }

    private void PreparePreview(AtlasPage[] oldPages, bool reset)
    {
        var atlas = _project;
        _previewCancellation?.Cancel();
        _previewCancellation = null;
        _previewPages = [];
        _previewMessage = null;
        if (_pages.Length > 0 || atlas.Sprites.Length == 0)
            return;
        var cache = _previewCache.GetOrCreateValue(atlas.Sprites);
        if (cache.TryGetValue(atlas.Settings, out var pages))
        {
            _previewPages = pages;
            return;
        }

        if (!reset)
            _previewPages = oldPages;
        _previewMessage = _previewPages.Length == 0 ? "正在生成图集预览…" : "正在更新图集预览…";
        _previewCancellation = new CancellationTokenSource();
        _ = LoadPreviewAsync(atlas, _previewCancellation);
    }

    private static AtlasPage[] ReusePages(AtlasPage[] previous, AtlasPage[] next)
    {
        if (previous.Length == 0 || next.Length == 0)
            return next;
        var byNumber = previous.ToDictionary(page => page.Number);
        for (var i = 0; i < next.Length; i++)
        {
            var page = next[i];
            if (byNumber.TryGetValue(page.Number, out var old) && old.Width == page.Width && old.Height == page.Height &&
                old.Sprites.SequenceEqual(page.Sprites))
                next[i] = old;
        }
        return previous.SequenceEqual(next) ? previous : next;
    }

    private async Task LoadPreviewAsync(AtlasProject atlas, CancellationTokenSource cancellation)
    {
        try
        {
            var token = cancellation.Token;
            var pages = await Task.Run(() => Packing.GetPages(Packing.Pack(atlas, null, token)), token);
            if (cancellation != _previewCancellation || token.IsCancellationRequested)
                return;
            pages = ReusePages(_previewPages, pages);
            _previewCache.GetOrCreateValue(atlas.Sprites)[atlas.Settings] = pages;
            _previewCancellation = null;
            _previewPages = pages;
            _previewMessage = null;
            RefreshPages(false);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (InvalidDataException)
        {
            if (cancellation == _previewCancellation && !cancellation.IsCancellationRequested)
            {
                _previewCancellation = null;
                _previewPages = [];
                _previewMessage = "当前设置无法生成预览，请检查图集尺寸和分页设置。";
                RefreshPages(false);
            }
        }
        finally
        {
            if (cancellation == _previewCancellation)
                _previewCancellation = null;
            cancellation.Dispose();
        }
    }

    private void RefreshPages(bool fit)
    {
        var pages = DisplayedPages;
        if (pages.All(page => page.Number != _pageNumber))
            _pageNumber = pages.FirstOrDefault()?.Number ?? 1;
        var wasUpdating = _updating;
        _updating = true;
        try
        {
            var existing = _pageRows.ToDictionary(row => row.Number);
            UpdateRows(_pageRows, pages.Select(page => existing.GetValueOrDefault(page.Number) ?? new PageRow(page.Number)).ToArray());
            if (PageBox.SelectedItem is not PageRow selected || selected.Number != _pageNumber)
                PageBox.SelectedValue = _pageNumber;
            PageBox.IsEnabled = pages.Length > 0;
            ShowPage(fit);
        }
        finally { _updating = wasUpdating; }
    }

    private Sprite? DisplayedSprite(Sprite sprite) => PreviewStale ? null : DisplayedPages.SelectMany(page => page.Sprites)
        .FirstOrDefault(item => item.Id == sprite.Id);

    private void ShowDuplicateNotice(int count)
    {
        ImportNoticeText.Text = $"已跳过 {count} 张重复图片。";
        ImportNotice.Visibility = Visibility.Visible;
        UIElementAutomationPeer.CreatePeerForElement(ImportNoticeText)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    private void DismissImportNotice_Click(object sender, RoutedEventArgs e) => ImportNotice.Visibility = Visibility.Collapsed;
}
