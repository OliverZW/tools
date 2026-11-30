using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;

namespace AtlasEditor;

public partial class MainWindow
{
    private readonly ObservableCollection<FolderRow> _folderRows = [];
    private readonly ObservableCollection<SpriteRow> _spriteRows = [];
    private readonly ObservableCollection<PageRow> _pageRows = [];
    private readonly Dictionary<Guid, SpriteRow> _spriteRowsById = [];

    private abstract class LibraryRow(Guid id) : INotifyPropertyChanged
    {
        public Guid Id { get; } = id;
        public event PropertyChangedEventHandler? PropertyChanged;

        protected void Raise(string property) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
    }

    private sealed class FolderRow(AtlasFolder folder) : LibraryRow(folder.Id)
    {
        public string Name { get; private set; } = folder.Atlas.Name;
        public int Count { get; private set; } = folder.Atlas.Sprites.Length;

        public void Update(AtlasFolder folder)
        {
            if (Name != folder.Atlas.Name)
            {
                Name = folder.Atlas.Name;
                Raise(nameof(Name));
            }
            if (Count != folder.Atlas.Sprites.Length)
            {
                Count = folder.Atlas.Sprites.Length;
                Raise(nameof(Count));
            }
        }
    }

    private sealed class SpriteRow(Sprite sprite, bool invalid) : LibraryRow(sprite.Id)
    {
        private bool _invalid = invalid;
        public Sprite Sprite { get; private set; } = sprite;
        public string Name => _invalid ? "⚠ " + Sprite.Name : Sprite.Name;
        public BitmapSource Image => Sprite.Asset.Thumbnail;
        public string Detail => Sprite.Position is { } position
            ? $"{Sprite.Width}×{Sprite.Height}  ·  第 {position.Page} 页"
            : $"{Sprite.Width}×{Sprite.Height}  ·  未排版";

        public void Update(Sprite sprite, bool invalid)
        {
            var old = Sprite;
            var wasInvalid = _invalid;
            Sprite = sprite;
            _invalid = invalid;
            if (old.Name != sprite.Name || wasInvalid != invalid)
                Raise(nameof(Name));
            if (old.Asset != sprite.Asset)
                Raise(nameof(Image));
            if (old.Position?.Page != sprite.Position?.Page || old.Width != sprite.Width || old.Height != sprite.Height)
                Raise(nameof(Detail));
        }
    }

    private static void UpdateRows<T>(ObservableCollection<T> rows, IList<T> desired, ListBox? list = null, bool resetScroll = false)
        where T : class
    {
        if (!resetScroll && rows.SequenceEqual(desired))
            return;
        var scroll = list?.Template?.FindName("PART_ScrollViewer", list) as ScrollViewer;
        var oldOffset = scroll?.VerticalOffset ?? 0;
        var oldIndex = (int)oldOffset;
        var anchor = !resetScroll && oldIndex < rows.Count ? rows[oldIndex] : null;

        var keep = desired.ToHashSet();
        for (var index = rows.Count - 1; index >= 0; index--)
            if (!keep.Contains(rows[index]))
                rows.RemoveAt(index);
        for (var index = 0; index < desired.Count; index++)
        {
            if (index < rows.Count && rows[index] == desired[index])
                continue;
            var old = rows.IndexOf(desired[index]);
            if (old < 0)
                rows.Insert(index, desired[index]);
            else
                rows.Move(old, index);
        }

        if (scroll is not null)
        {
            var anchorIndex = anchor is null ? -1 : rows.IndexOf(anchor);
            if (resetScroll)
                scroll.ScrollToTop();
            else if (anchorIndex >= 0 && anchorIndex != oldIndex)
                scroll.ScrollToVerticalOffset(anchorIndex + (oldOffset - oldIndex));
        }
    }

    private void RefreshFolders(bool focus)
    {
        var current = _folderRows.ToDictionary(row => row.Id);
        var rows = _library.Folders.Select(folder =>
        {
            if (!current.TryGetValue(folder.Id, out var row))
                return new FolderRow(folder);
            row.Update(folder);
            return row;
        }).ToArray();
        UpdateRows(_folderRows, rows, FolderList);
        if (FolderList.SelectedItem is not FolderRow selected || selected.Id != _activeFolderId)
            FolderList.SelectedValue = _activeFolderId;
        NoFolders.Visibility = rows.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (focus && FolderList.SelectedItem is { } active)
            FolderList.ScrollIntoView(active);
    }

    private void RefreshList(bool reset = false)
    {
        var query = SearchBox.Text.Trim();
        var invalid = _issues.Select(issue => issue.SpriteId).ToHashSet();
        if (reset)
            _spriteRowsById.Clear();
        foreach (var id in _spriteRowsById.Keys.Except(_project.Sprites.Select(sprite => sprite.Id)).ToArray())
            _spriteRowsById.Remove(id);
        var rows = new List<SpriteRow>();
        foreach (var sprite in _project.Sprites)
        {
            if (_spriteRowsById.TryGetValue(sprite.Id, out var row))
                row.Update(sprite, invalid.Contains(sprite.Id));
            else
                _spriteRowsById.Add(sprite.Id, row = new SpriteRow(sprite, invalid.Contains(sprite.Id)));
            if (sprite.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase))
                rows.Add(row);
        }
        _selected.IntersectWith(rows.Select(row => row.Id));
        UpdateRows(_spriteRows, rows, SpriteList, reset);
        SyncSpriteSelection();
        SpriteCount.Text = rows.Count == _project.Sprites.Length ? $"{rows.Count} 张" : $"{rows.Count} / {_project.Sprites.Length} 张";
        NoSprites.Text = _project.Sprites.Length == 0 ? "暂无精灵" : "没有匹配的精灵";
        NoSprites.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SyncSpriteSelection()
    {
        var shown = SpriteList.SelectedItems.Cast<SpriteRow>().ToHashSet();
        foreach (var row in shown)
            if (!_selected.Contains(row.Id))
                SpriteList.SelectedItems.Remove(row);
        if (shown.Count == _selected.Count && shown.All(row => _selected.Contains(row.Id)))
            return;
        foreach (var row in _spriteRows)
            if (_selected.Contains(row.Id) && !shown.Contains(row))
                SpriteList.SelectedItems.Add(row);
    }
}
