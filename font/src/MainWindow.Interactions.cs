using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace ArtFont;

public partial class MainWindow
{
    private sealed class Row(Guid id) : INotifyPropertyChanged
    {
        private SourceImage? _source;
        private Crop? _crop;
        public Guid Id { get; } = id;
        public string Name { get; private set; } = "";
        public string Detail { get; private set; } = "";
        public BitmapSource? Image => _source?.Thumbnail(_crop);
        public event PropertyChangedEventHandler? PropertyChanged;

        public void Update(string name, string detail, SourceImage? source, Crop? bounds = null)
        {
            if (Name != name)
            {
                Name = name;
                PropertyChanged?.Invoke(this, new(nameof(Name)));
            }
            if (Detail != detail)
            {
                Detail = detail;
                PropertyChanged?.Invoke(this, new(nameof(Detail)));
            }
            if (!ReferenceEquals(source?.Identity, _source?.Identity) || _crop != bounds)
            {
                _crop = bounds;
                _source = source;
                PropertyChanged?.Invoke(this, new(nameof(Image)));
            }
            _source = source;
        }
    }

    private sealed record Revision(FontState[] Fonts, SourceImage[] Images, string? ExportDirectory,
        Guid? FontId, Guid? ImageId, Guid? GlyphId)
    {
        public object Stamp { get; } = new();
    }

    private const int HistoryLimit = 40;
    private readonly ObservableCollection<Row> _imageRows = [];
    private readonly ObservableCollection<Row> _glyphRows = [];
    private readonly Dictionary<Guid, Row> _imagesById = [];
    private readonly Dictionary<Guid, Row> _glyphsById = [];
    private readonly List<Revision> _undo = [];
    private readonly Stack<Revision> _redo = [];
    private Revision _revision = null!;
    private object _saved = null!;
    private MenuItem _undoItem = null!;
    private MenuItem _redoItem = null!;
    private readonly DispatcherTimer _inspectorTimer = new() { Interval = TimeSpan.FromMilliseconds(350) };
    private TextBox? _pendingField;
    private static readonly Shortcut ImportShortcut = new("导入图片", "Ctrl+I");
    private static readonly Shortcut RenameShortcut = new("重命名或绑定字符", "F2", "原图、字体、字形列表或画布");
    private static readonly Shortcut DeleteShortcut = new("删除所选项", "Delete", "原图、字体、字形列表或画布");
    private static readonly Shortcut RedoShortcut = EditorChrome.Redo with { Keys = "Ctrl+Y / Ctrl+Shift+Z" };

    private void AttachInteractions()
    {
        ImagesList.ItemsSource = _imageRows;
        GlyphsList.ItemsSource = _glyphRows;
        _revision = Snapshot();
        _saved = _revision.Stamp;
        _undoItem = EditorChrome.Item(EditorChrome.Undo, (_, _) => Undo());
        _redoItem = EditorChrome.Item(RedoShortcut, (_, _) => Redo());
        EditorChrome.AttachEditMenu(EditMenu, _undoItem, _redoItem);
        EditorChrome.AttachMenu(ImageImportButton, EditorChrome.Item(ImportShortcut with { Label = "导入图片…" }, Import_Click),
            EditorChrome.Item("导入目录…", ImportFolder_Click));
        AttachListMenu(ImagesList, openOnEmpty: false,
            EditorChrome.Item("重命名原图…", (_, _) => RenameSource(), "F2"),
            EditorChrome.Item("智能切分", Smart_Click),
            EditorChrome.Item("导出分片…", ImageSlice_Click),
            EditorChrome.Item("移除原图…", RemoveImage_Click, "Delete"));
        var bind = EditorChrome.Item("绑定字符", (_, _) => FocusCharacter(), "F2");
        var locate = EditorChrome.Item("定位到画布", (_, _) => LocateGlyph());
        var space = EditorChrome.Item("添加空格", Space_Click);
        var delete = EditorChrome.Item("删除字形…", RemoveGlyph_Click, "Delete");
        AttachListMenu(GlyphsList, openOnEmpty: true, bind, locate, space, delete);
        GlyphsList.ContextMenu.Opened += (_, _) =>
        {
            var glyph = GlyphsList.SelectedItem is Row ? CurrentGlyph : null;
            bind.IsEnabled = locate.IsEnabled = glyph is { IsSpace: false };
            delete.IsEnabled = glyph is not null;
            space.IsEnabled = ActiveFont is not null && !ActiveGlyphs.Any(item => item.IsSpace);
        };
        _inspectorTimer.Tick += (_, _) => CommitPendingField();
        Closed += (_, _) => _inspectorTimer.Stop();
        RestoreLibrarySplit();
    }

    private static void AttachListMenu(ListBox list, bool openOnEmpty, params MenuItem[] items)
    {
        var menu = new ContextMenu();
        foreach (var item in items)
            menu.Items.Add(item);
        list.ContextMenu = menu;
        list.PreviewMouseRightButtonDown += (_, e) => e.Handled = true;
        list.ContextMenuOpening += (_, e) =>
        {
            if (e.CursorLeft != -1 || e.CursorTop != -1)
            {
                var hit = list.InputHitTest(Mouse.GetPosition(list)) as DependencyObject;
                if (hit is null || ItemsControl.ContainerFromElement(list, hit) is not ListBoxItem row)
                {
                    e.Handled = !openOnEmpty;
                    return;
                }
                list.SelectedItem = row.Content;
                list.Focus();
            }
            e.Handled = list.SelectedItem is null && !openOnEmpty;
        };
    }

    private void RenameSource()
    {
        if (SelectedSource is not { } source)
            return;
        var window = new Window { Owner = this, Title = "重命名原图", Width = 400, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize };
        DialogStyle.Apply(window);
        var input = new TextBox { Text = source.Entry.Name, MaxLength = 250 };
        var error = new TextBlock { TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed, Margin = new Thickness(0, 6, 0, 0) };
        error.SetResourceReference(TextBlock.ForegroundProperty, "ErrorBrush");
        var name = "";
        var confirm = DialogStyle.Button("确定", (_, _) =>
        {
            name = input.Text.Trim();
            if (name.Length == 0 || name is "." or ".." || name.EndsWith('.') || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            {
                SetFieldError(error, "请输入有效的原图名称。");
                return;
            }
            window.DialogResult = true;
        }, true);
        confirm.IsDefault = true;
        var cancel = DialogStyle.Button("取消");
        cancel.IsCancel = true;
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        actions.Children.Add(cancel);
        actions.Children.Add(confirm);
        window.Content = new StackPanel { Margin = new Thickness(16), Children = { input, error, actions } };
        window.Loaded += (_, _) => { input.Focus(); input.Select(0, Path.GetFileNameWithoutExtension(input.Text).Length); };
        if (window.ShowDialog() != true || name == source.Entry.Name)
            return;
        _project.Images[_project.Images.IndexOf(source)] = source with { Entry = source.Entry with { Name = name } };
        Changed($"已重命名「{name}」。");
    }

    private void FocusCharacter()
    {
        if (CurrentGlyph is not { IsSpace: false })
            return;
        GlyphCharacter.BringIntoView();
        GlyphCharacter.Focus();
        GlyphCharacter.SelectAll();
    }

    private void LocateGlyph()
    {
        if (CurrentGlyph is not { IsSpace: false } glyph)
            return;
        Surface.Locate(glyph.Bounds);
        Surface.Focus();
    }

    private void RefreshRows()
    {
        var sources = _project.Images.ToDictionary(image => image.Entry.Id);
        var images = _project.Images.Select(image =>
        {
            var row = FindRow(_imagesById, image.Entry.Id);
            row.Update(image.Entry.Name, $"{image.Width} × {image.Height}", image);
            return row;
        }).ToArray();
        var glyphs = ActiveGlyphs.Select((glyph, index) =>
        {
            var row = FindRow(_glyphsById, glyph.Id);
            row.Update(glyph.IsSpace ? "空格" : glyph.Character?.ToString() ?? $"字形 {index + 1}",
                glyph.IsSpace ? "" : glyph.Character is null ? "未绑定" : $"{glyph.Bounds.Width}×{glyph.Bounds.Height}",
                glyph.ImageId is Guid id ? sources[id] : null, glyph.Bounds);
            return row;
        }).ToArray();
        TrimRows(_imagesById, images);
        TrimRows(_glyphsById, glyphs);
        SyncRows(_imageRows, images);
        RefreshFontRows();
        RefreshGlyphRows();
        ImageHeading.Text = $"原图  {images.Length}";
    }

    private void RefreshGlyphRows()
    {
        var query = GlyphSearch.Text.Trim();
        var glyphs = ActiveGlyphs;
        var rows = glyphs.Where(glyph => query.Length == 0 ||
            _glyphsById[glyph.Id].Name.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
            _glyphsById[glyph.Id].Detail.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
            glyph.Character is char character && $"U+{(int)character:X4}".Contains(query, StringComparison.OrdinalIgnoreCase))
            .Select(glyph => _glyphsById[glyph.Id]).ToArray();
        SyncRows(_glyphRows, rows);
        GlyphHeading.Text = rows.Length == glyphs.Count ? $"字形  {rows.Length}" : $"字形  {rows.Length} / {glyphs.Count}";
    }

    private void GlyphSearch_Changed(object sender, TextChangedEventArgs e)
    {
        if (!_ready || _updating)
            return;
        _updating = true;
        try
        {
            RefreshGlyphRows();
            if (_glyphId is Guid id && !_glyphRows.Any(row => row.Id == id))
                _glyphId = null;
        }
        finally { _updating = false; }
        UpdateSelection();
    }

    private static Row FindRow(Dictionary<Guid, Row> rows, Guid id)
    {
        if (!rows.TryGetValue(id, out var row))
            rows.Add(id, row = new Row(id));
        return row;
    }

    private static void TrimRows(Dictionary<Guid, Row> map, Row[] rows)
    {
        var kept = rows.Select(row => row.Id).ToHashSet();
        foreach (var id in map.Keys.Where(id => !kept.Contains(id)).ToArray())
            map.Remove(id);
    }

    private static void SyncRows(ObservableCollection<Row> rows, Row[] desired)
    {
        if (rows.SequenceEqual(desired))
            return;
        var kept = desired.ToHashSet();
        for (var index = rows.Count - 1; index >= 0; index--)
            if (!kept.Contains(rows[index]))
                rows.RemoveAt(index);
        for (var index = 0; index < desired.Length; index++)
        {
            if (index == rows.Count)
                rows.Add(desired[index]);
            else if (rows[index] != desired[index])
            {
                var previous = rows.IndexOf(desired[index]);
                if (previous < 0)
                    rows.Insert(index, desired[index]);
                else
                    rows.Move(previous, index);
            }
        }
    }

    private Revision Snapshot() => new(_project.Fonts.Select(font => font.Snapshot()).ToArray(),
        _project.Images.ToArray(), _project.ExportDirectory, ActiveFont?.Id, _imageId, _glyphId);

    private static bool HasChanges(Revision before, Revision after) =>
        before.ExportDirectory != after.ExportDirectory || !before.Images.SequenceEqual(after.Images) ||
        before.Fonts.Length != after.Fonts.Length ||
        before.Fonts.Zip(after.Fonts).Any(pair => pair.First.Id != pair.Second.Id || pair.First.Settings != pair.Second.Settings ||
            !pair.First.Glyphs.SequenceEqual(pair.Second.Glyphs));

    private void Undo()
    {
        CommitPendingField();
        _fontEffects.CommitPending();
        _glyphEffects.CommitPending();
        if (_undo.Count == 0)
            return;
        _redo.Push(_revision);
        var revision = _undo[^1];
        _undo.RemoveAt(_undo.Count - 1);
        RestoreRevision(revision, "已撤销");
    }

    private void Redo()
    {
        CommitPendingField();
        _fontEffects.CommitPending();
        _glyphEffects.CommitPending();
        if (!_redo.TryPop(out var revision))
            return;
        _undo.Add(_revision);
        RestoreRevision(revision, "已重做");
    }

    private void RestoreRevision(Revision revision, string status)
    {
        var previousFont = ActiveFont?.Id;
        var fontListChanged = !_revision.Fonts.Select(font => font.Id).SequenceEqual(revision.Fonts.Select(font => font.Id));
        _revision = revision;
        _project = new FontProject { ExportDirectory = revision.ExportDirectory };
        _project.Images.AddRange(revision.Images);
        _project.Fonts.AddRange(revision.Fonts.Select(FontFace.Restore));
        _fontId = !fontListChanged && _project.Fonts.Any(font => font.Id == previousFont) ? previousFont : revision.FontId;
        var font = ActiveFont;
        var sameFont = font?.Id == previousFont;
        var glyph = font?.Glyphs.Find(glyph => glyph.Id == _glyphId);
        if (glyph is null && (_glyphId is not null || !sameFont) && font?.Id == revision.FontId)
            glyph = font?.Glyphs.Find(glyph => glyph.Id == revision.GlyphId);
        _glyphId = glyph?.Id;
        _imageId = glyph?.ImageId ?? (sameFont && revision.Images.Any(image => image.Entry.Id == _imageId) ? _imageId :
            font?.Id == revision.FontId ? revision.ImageId : null);
        if (!sameFont)
        {
            _updating = true;
            ResetSlicing();
            _inspectedSource = SelectedSource;
            GlyphSearch.Clear();
            _updating = false;
        }
        ClearFieldErrors();
        RefreshDocument();
        SetStatus(status);
    }

    private void InspectorField_Changed(object sender, TextChangedEventArgs e)
    {
        if (!_ready || _updating || sender is not TextBox field)
            return;
        _pendingField = field;
        _inspectorTimer.Stop();
        _inspectorTimer.Start();
    }

    private void CommitPendingField()
    {
        _inspectorTimer.Stop();
        if (_pendingField is not { } field)
            return;
        _pendingField = null;
        CommitField(field);
    }

    private void ClearFieldErrors()
    {
        _pendingField = null;
        _inspectorTimer.Stop();
        SetFieldError(MetricError, null);
        SetFieldError(GlyphError, null);
    }

    private static void SetFieldError(TextBlock target, string? message)
    {
        target.Text = message ?? "";
        target.Visibility = message is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void RestoreLibrarySplit()
    {
        try
        {
            var ratios = File.ReadAllLines(((App)Application.Current).LibraryLayoutPath);
            RestoreRatio(ratios.ElementAtOrDefault(0), ImagesRow, FontLibraryRow);
            RestoreRatio(ratios.ElementAtOrDefault(1), FontsRow, GlyphsRow);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }

        static void RestoreRatio(string? value, RowDefinition upper, RowDefinition lower)
        {
            if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var ratio) || !(ratio is > 0 and < 1))
                return;
            upper.Height = new GridLength(ratio, GridUnitType.Star);
            lower.Height = new GridLength(1 - ratio, GridUnitType.Star);
        }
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
        var upperTotal = ImagesRow.ActualHeight + FontLibraryRow.ActualHeight;
        var lowerTotal = FontsRow.ActualHeight + GlyphsRow.ActualHeight;
        if (upperTotal <= 0 || lowerTotal <= 0)
            return;
        var path = ((App)Application.Current).LibraryLayoutPath;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllLines(path,
            [
                (ImagesRow.ActualHeight / upperTotal).ToString("R", CultureInfo.InvariantCulture),
                (FontsRow.ActualHeight / lowerTotal).ToString("R", CultureInfo.InvariantCulture),
            ]);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }
}
