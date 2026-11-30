using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace AtlasEditor;

public partial class MainWindow : Window
{
    private const string ImageFilter = "图片 (*.png;*.jpg;*.jpeg;*.bmp)|*.png;*.jpg;*.jpeg;*.bmp";
    private readonly List<AtlasLibrary> _undo = [];
    private readonly Stack<AtlasLibrary> _redo = [];
    private readonly HashSet<Guid> _selected = [];
    private readonly AtlasPreferences _preferences;
    private AtlasLibrary _library;
    private AtlasLibrary _saved;
    private Guid _activeFolderId;
    private AtlasPage[] _pages = [];
    private LayoutIssue[] _issues = [];
    private AtlasProject _viewAtlas = AtlasProject.Empty;
    private AtlasFolder[]? _viewFolders;
    private string? _path;
    private int _pageNumber = 1;
    private bool _ready;
    private bool _updating;
    private bool _allowClose;
    private CancellationTokenSource? _operation;
    private readonly EditorChrome _chrome;
    private readonly MenuItem _exportItem;
    private readonly MenuItem _undoItem;
    private readonly MenuItem _redoItem;
    private static readonly Shortcut ImportShortcut = new("导入文件", "Ctrl+I");
    private static readonly Shortcut PackShortcut = new("自动打包", "F5");
    private static readonly Shortcut ExportShortcut = EditorChrome.Export with { Label = "导出 Cocos 图集…" };
    private static readonly Shortcut RedoShortcut = EditorChrome.Redo with { Keys = "Ctrl+Y / Ctrl+Shift+Z" };
    private static readonly Shortcut RenameShortcut = new("重命名", "F2", "作用于当前列表或画布中的选中项");
    private static readonly Shortcut DeleteShortcut = new("删除所选项", "Delete", "作用于当前列表或画布中的选中项");
    private bool Dirty => !ReferenceEquals(_library, _saved);
    private AtlasFolder? ActiveFolder => _library.Folders.FirstOrDefault(folder => folder.Id == _activeFolderId);
    private AtlasProject _project => ActiveFolder?.Atlas ?? AtlasProject.Empty;
    private Sprite? Selected => _selected.Count == 1
        ? _project.Sprites.FirstOrDefault(sprite => _selected.Contains(sprite.Id)) : null;

    public MainWindow(string? initialFile)
    {
        _preferences = ((App)Application.Current).Preferences;
        _library = AtlasLibrary.Empty;
        _saved = _library;
        InitializeComponent();
        FolderList.ItemsSource = _folderRows;
        FolderList.SelectedValuePath = nameof(FolderRow.Id);
        SpriteList.ItemsSource = _spriteRows;
        PageBox.ItemsSource = _pageRows;
        PageBox.SelectedValuePath = nameof(PageRow.Number);
        EditorChrome.AttachTitleBar(this);
        _chrome = new EditorChrome(this, "图集编辑器",
            ["新建或选择一个图集文件夹，再导入图片、目录或 PLIST。也可拖到目标文件夹。", "选择文件夹直接查看图集，选中精灵可调整裁剪。", "在设置中填写导出目录。通过导出菜单批量导出，或右键文件夹导出单个图集。"],
            [ImportShortcut, ExportShortcut],
            [EditorChrome.Undo, RedoShortcut, RenameShortcut, DeleteShortcut],
            [PackShortcut, new("缩放", "滚轮"), new("平移", "中键拖动")]);
        EditorChrome.AttachFileMenu(FileMenu, New_Click, Open_Click, Save_Click, SaveAs_Click);
        _undoItem = EditorChrome.Item(EditorChrome.Undo, Undo_Click, (Geometry)FindResource("IconUndo"));
        _redoItem = EditorChrome.Item(RedoShortcut, Redo_Click, (Geometry)FindResource("IconRedo"));
        EditorChrome.AttachEditMenu(EditMenu, _undoItem, _redoItem);
        _exportItem = EditorChrome.Item(ExportShortcut, Export_Click);
        ExportMenu.Items.Add(_exportItem);
        SettingsMenu.Items.Add(EditorChrome.Item("外观", AppearanceSettings_Click));
        SettingsMenu.Items.Add(EditorChrome.Item("默认设置", DefaultsSettings_Click));
        SettingsMenu.Items.Add(EditorChrome.Item("导出设置", ExportSettings_Click));
        _chrome.AttachHelpMenu(HelpMenu);
        AttachFolderMenu();
        EditorChrome.AttachMenu(ImportMenuButton, EditorChrome.Item(ImportShortcut with { Label = "导入文件…" }, Import_Click),
            EditorChrome.Item("导入目录…", ImportFolder_Click), EditorChrome.Item("切分大图…", Slice_Click));
        AttachSpriteMenu();
        WireInspectorEdits();
        RestoreLibrarySplit();
        FitButton.ToolTip = EditorChrome.Fit.Keys;
        PackButton.ToolTip = PackShortcut.Keys;
        Canvas.SelectionRequested += SelectFromCanvas;
        Canvas.ZoomChanged += zoom => ZoomLabel.Content = $"{zoom:P0}";
        Closed += (_, _) =>
        {
            _previewCancellation?.Cancel();
            _inspectorTimer.Stop();
        };
        _ready = true;
        UpdateView(reset: true);
        if (!string.IsNullOrWhiteSpace(initialFile) && File.Exists(initialFile))
            Loaded += async (_, _) => await OpenPathAsync(initialFile);
    }

    private void AppearanceSettings_Click(object sender, RoutedEventArgs e) =>
        new SettingsWindow(this, ((App)Application.Current).Appearance).ShowDialog();

    private void DefaultsSettings_Click(object sender, RoutedEventArgs e)
    {
        if (new DefaultsWindow(this, _preferences).ShowDialog() == true)
            StatusLine.Text = "已保存导入与图集默认值";
    }

    private sealed record PageRow(int Number)
    {
        public string Label => $"第 {Number} 页";
    }

    private void UpdateView(bool reset = false, bool reloadInspectors = false)
    {
        var wasUpdating = _updating;
        _updating = true;
        try
        {
            if (ActiveFolder is null && (_activeFolderId != Guid.Empty || _library.Folders.Length > 0))
            {
                FocusFolder(_library.Folders.FirstOrDefault()?.Id ?? Guid.Empty);
                reset = true;
            }
            var atlas = _project;
            var previous = _viewAtlas;
            var spritesChanged = !ReferenceEquals(previous.Sprites, atlas.Sprites);
            var layoutChanged = reset || !SameLayout(previous, atlas);
            if (reset || !ReferenceEquals(_viewFolders, _library.Folders))
                RefreshFolders(reset);
            _viewAtlas = atlas;
            _viewFolders = _library.Folders;

            if (layoutChanged)
            {
                var oldPages = DisplayedPages;
                _pages = ReusePages(oldPages, Packing.GetPages(atlas));
                var issues = Packing.Validate(atlas, false).Concat(SizeIssues()).Distinct().ToArray();
                if (!_issues.SequenceEqual(issues))
                {
                    _issues = issues;
                    IssueList.ItemsSource = issues;
                }
                var invalidCount = _issues.Select(issue => issue.SpriteId).Distinct().Count();
                IssuesButton.Content = $"{invalidCount} 项布局问题";
                IssuesButton.Visibility = invalidCount == 0 ? Visibility.Collapsed : Visibility.Visible;
                if (invalidCount == 0)
                    IssuePanel.Visibility = Visibility.Collapsed;
                PreparePreview(oldPages, reset);
            }
            if (spritesChanged || layoutChanged)
                RefreshList(reset);
            if (layoutChanged)
                RefreshPages(reset);
            if (reset || reloadInspectors || previous.Name != atlas.Name || previous.Settings != atlas.Settings || previous.Export != atlas.Export)
                ReadSettings();
            if (spritesChanged || reset || reloadInspectors)
                ShowSelection();
            ShowProject();
        }
        finally { _updating = wasUpdating; }
    }

    private static bool SameLayout(AtlasProject previous, AtlasProject next)
    {
        if (previous.Settings != next.Settings || previous.Sprites.Length != next.Sprites.Length)
            return false;
        if (ReferenceEquals(previous.Sprites, next.Sprites))
            return true;
        return previous.Sprites.Zip(next.Sprites).All(pair => pair.First.Id == pair.Second.Id &&
            pair.First.Name == pair.Second.Name && pair.First.Asset == pair.Second.Asset &&
            pair.First.Position == pair.Second.Position && Packing.TextureBounds(pair.First) == Packing.TextureBounds(pair.Second));
    }

    private IEnumerable<LayoutIssue> SizeIssues()
    {
        var settings = _project.Settings;
        var padding = 2 * (settings.Margin + settings.Extrude);
        foreach (var sprite in _project.Sprites.Where(sprite => sprite.Position is null))
        {
            var bounds = Packing.TextureBounds(sprite);
            if (bounds.W + padding <= settings.WidthLimit && bounds.H + padding <= settings.HeightLimit ||
                settings.Rotate && bounds.H + padding <= settings.WidthLimit && bounds.W + padding <= settings.HeightLimit)
                continue;
            yield return new LayoutIssue(sprite.Id, $"「{sprite.Name}」裁剪后为 {bounds.W}×{bounds.H}，放不进当前页面。");
        }
    }

    private void ShowPage(bool fit)
    {
        var pages = DisplayedPages;
        var page = pages.FirstOrDefault(item => item.Number == _pageNumber);
        var preview = _pages.Length == 0 && page is not null;
        ZoomOutButton.IsEnabled = ZoomInButton.IsEnabled = ZoomLabel.IsEnabled = FitButton.IsEnabled = page is not null;
        var hint = ActiveFolder is null ? "拖入图片、目录或 PLIST 创建图集" : _previewMessage;
        Canvas.SetPage(page, _selected, _issues.Select(issue => issue.SpriteId), fit, hint, selectable: !PreviewStale);
        CanvasHint.Text = _previewMessage ?? (preview ? "自动预览  ·  滚轮缩放  ·  中键平移" : "滚轮缩放  ·  中键平移");
        var unpacked = _project.Sprites.Count(sprite => sprite.Position is null);
        if (page is null)
            PageStats.Text = unpacked == 0 ? "0 页" : $"{unpacked} 张待排版";
        else
        {
            var pixels = page.Sprites.Sum(sprite => (long)sprite.Bounds.W * sprite.Bounds.H);
            var used = (double)pixels / ((long)page.Width * page.Height);
            PageStats.Text = $"{pages.Length} 页  ·  {page.Width}×{page.Height}  ·  利用率 {used:P0}" +
                (preview || unpacked == 0 ? "" : $"  ·  待排版 {unpacked}");
        }
    }

    private void ShowProject()
    {
        ProjectTitle.Text = (_path is null ? "未保存工程" : Path.GetFileNameWithoutExtension(_path)) + (Dirty ? " *" : "");
        Title = $"{ProjectTitle.Text} · 图集编辑器";
        _undoItem.IsEnabled = _undo.Count > 0;
        _redoItem.IsEnabled = _redo.Count > 0;
        UpdatePackingCommands();
    }

    private void Commit(AtlasProject project, string status)
    {
        if (ActiveFolder is null || _project == project)
            return;
        CommitLibrary(_library with { Folders = _library.Folders.Select(folder => folder.Id == _activeFolderId
            ? folder with { Atlas = project } : folder).ToArray() }, status);
    }

    private void CommitLibrary(AtlasLibrary library, string status, Guid? activeFolderId = null)
    {
        _undo.Add(_library);
        if (_undo.Count > 40)
            _undo.RemoveAt(0);
        _redo.Clear();
        _library = library;
        var switchFolder = false;
        if (activeFolderId is { } id && id != _activeFolderId)
        {
            FocusFolder(id);
            switchFolder = true;
        }
        UpdateView(reset: switchFolder);
        StatusLine.Text = status;
    }

    private void ReplaceProject(AtlasLibrary library, string? path)
    {
        SpriteImage.ClearDecodedCache();
        _library = _saved = library;
        _path = path;
        _undo.Clear();
        _redo.Clear();
        FocusFolder(library.Folders.FirstOrDefault()?.Id ?? Guid.Empty);
        UpdateView(reset: true);
    }

    private async Task<bool> WorkAsync<T>(string caption,
        Func<CancellationToken, IProgress<WorkProgress>, T> work, Action<T> completed) =>
        await WorkAsync(async token => completed(await RunWorkerAsync(caption, work, token)));

    private async Task<bool> WorkAsync(Func<CancellationToken, Task> work)
    {
        if (_operation is not null)
            return false;
        using var cancellation = new CancellationTokenSource();
        _operation = cancellation;
        SetBusy(true);
        try
        {
            await work(cancellation.Token);
            return true;
        }
        catch (OperationCanceledException)
        {
            StatusLine.Text = "操作已取消";
            return false;
        }
        catch (Exception error)
        {
            ShowError(error.Message);
            return false;
        }
        finally
        {
            _operation = null;
            SetBusy(false);
        }
    }

    private async Task<T> RunWorkerAsync<T>(string caption,
        Func<CancellationToken, IProgress<WorkProgress>, T> work, CancellationToken token)
    {
        StatusLine.Text = caption;
        ProgressBox.IsIndeterminate = true;
        var running = true;
        var progress = new Progress<WorkProgress>(value =>
        {
            if (!running || token.IsCancellationRequested)
                return;
            ProgressBox.IsIndeterminate = value.Total == 0;
            ProgressBox.Maximum = Math.Max(1, value.Total);
            ProgressBox.Value = Math.Max(0, value.Done);
            StatusLine.Text = value.Total == 0 ? value.Message : $"{value.Message}   {value.Done + 1} / {value.Total}";
        });
        try { return await Task.Run(() => work(token, progress), token); }
        finally { running = false; }
    }

    private void SetBusy(bool busy)
    {
        if (busy && Workspace.IsMouseCaptureWithin)
            Mouse.Capture(null);
        MenuBar.IsHitTestVisible = Workspace.IsHitTestVisible = !busy;
        ProgressBox.Visibility = CancelButton.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        ProgressBox.IsIndeterminate = busy;
        CancelButton.IsEnabled = busy;
    }

    private void UpdatePackingCommands()
    {
        PackButton.IsEnabled = _project.Sprites.Length > 0;
        _exportItem.IsEnabled = _library.Folders.Any(folder => folder.Atlas.Sprites.Length > 0);
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        _operation?.Cancel();
        CancelButton.IsEnabled = false;
        StatusLine.Text = "正在取消…";
    }

    private void ShowError(string message)
    {
        StatusLine.Text = message.Split('\n')[0];
        NoticeWindow.Warn(this, "图集编辑器", message);
    }

    private void TryUi(Action action)
    {
        try { action(); }
        catch (Exception error) when (error is InvalidDataException or ArgumentException or IOException or System.Xml.XmlException)
        {
            ShowError(error.Message);
        }
    }

    private async Task<bool> ConfirmDiscardAsync()
    {
        ApplyPendingInspectorEdits();
        if (!Dirty)
            return true;
        var response = NoticeWindow.Ask(this, "保存工程", "当前工程有修改。要先保存吗？", "保存", "不保存");
        return response == false || response == true && await SaveAsync(false);
    }

    private async void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (_allowClose)
            return;
        e.Cancel = true;
        if (_operation is not null)
        {
            StatusLine.Text = "操作正在进行，可点击取消后再关闭。";
            return;
        }
        await System.Windows.Threading.Dispatcher.Yield();
        if (await ConfirmDiscardAsync())
        {
            _allowClose = true;
            Close();
        }
    }

    private async void New_Click(object sender, RoutedEventArgs e)
    {
        if (await ConfirmDiscardAsync())
        {
            ReplaceProject(AtlasLibrary.Empty, null);
            StatusLine.Text = "已新建工程";
        }
    }

    private async void Open_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = "图集工程 (*.atlasproj)|*.atlasproj" };
        if (dialog.ShowDialog(this) == true)
            await OpenPathAsync(dialog.FileName);
    }

    private async Task OpenPathAsync(string path)
    {
        if (!await ConfirmDiscardAsync())
            return;
        var previous = _library;
        await WorkAsync("正在打开工程…", (token, _) => ProjectFiles.OpenLibrary(path, token, previous), result =>
        {
            ReplaceProject(result, path);
            StatusLine.Text = $"已打开 {Path.GetFileName(path)}";
        });
    }

    private async void Save_Click(object sender, RoutedEventArgs e) => await SaveAsync(false);
    private async void SaveAs_Click(object sender, RoutedEventArgs e) => await SaveAsync(true);

    private async Task<bool> SaveAsync(bool saveAs, string? output = null)
    {
        ApplyPendingInspectorEdits();
        var target = output ?? _path;
        if (target is null || saveAs && output is null)
        {
            var dialog = new SaveFileDialog
            {
                Filter = "图集工程 (*.atlasproj)|*.atlasproj", DefaultExt = ".atlasproj",
                FileName = Path.GetFileNameWithoutExtension(_path) ?? _project.Name
            };
            if (dialog.ShowDialog(this) != true)
                return false;
            target = dialog.FileName;
        }
        var snapshot = _library;
        return await WorkAsync("正在保存工程…", (token, _) =>
        {
            ProjectFiles.SaveLibrary(target, snapshot, token);
            return target;
        }, saved =>
        {
            _path = saved;
            _saved = snapshot;
            ShowProject();
            StatusLine.Text = $"已保存 {Path.GetFileName(saved)}";
        });
    }

    private async void Import_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Multiselect = true,
            Filter = "图片和 Cocos 图集|*.png;*.jpg;*.jpeg;*.bmp;*.plist|" + ImageFilter + "|Cocos PLIST (*.plist)|*.plist"
        };
        if (dialog.ShowDialog(this) == true)
            await ImportAsync(dialog.FileNames);
    }

    private async void ImportFolder_Click(object sender, RoutedEventArgs e)
    {
        var folder = ChooseDirectory("选择素材目录");
        if (folder is not null)
            await ImportAsync([folder]);
    }

    private void Window_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = _operation is null && e.Data.GetDataPresent(DataFormats.FileDrop)
            ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private async void Window_Drop(object sender, DragEventArgs e)
    {
        if (_operation is not null || e.Data.GetData(DataFormats.FileDrop) is not string[] paths)
            return;
        e.Handled = true;
        var target = e.OriginalSource is DependencyObject source &&
            ItemsControl.ContainerFromElement(FolderList, source) is ListBoxItem { Content: FolderRow folder }
            ? folder.Id : (Guid?)null;
        await DropFilesAsync(paths, target);
    }

    private async Task DropFilesAsync(string[] paths, Guid? target)
    {
        if (paths.Length == 1 && Path.GetExtension(paths[0]).Equals(".atlasproj", StringComparison.OrdinalIgnoreCase))
        {
            await OpenPathAsync(paths[0]);
            return;
        }
        if (target is { } id)
            SelectFolder(id);
        await ImportAsync(paths);
    }

    private async Task ImportAsync(string[] paths)
    {
        ApplyPendingInspectorEdits();
        var existingSprites = _project.Sprites;
        var trim = _preferences.Current.ImportTrim;
        ImportNotice.Visibility = Visibility.Collapsed;
        await WorkAsync("正在扫描素材…", (token, progress) => SourceFiles.Import(paths, progress, token, existingSprites, trim), result =>
        {
            _operation?.Token.ThrowIfCancellationRequested();
            var imported = $"已导入 {result.Sprites.Length} 张精灵";
            var skipped = result.SkippedDuplicates > 0 ? $" · 已跳过 {result.SkippedDuplicates} 张重复图片" : "";
            if (result.Sprites.Length > 0)
                AddImportedSprites(result.Sprites, imported + skipped);
            else
                StatusLine.Text = result.SkippedDuplicates > 0 ? imported + skipped : "未找到可导入的素材";
            if (result.SkippedDuplicates > 0)
                ShowDuplicateNotice(result.SkippedDuplicates);
            if (result.Failures.Length > 0)
            {
                var suffix = result.Failures.Length > 10 ? $"\n另有 {result.Failures.Length - 10} 项。" : "";
                ShowError($"{imported}{skipped} · {result.Failures.Length} 项读取失败。\n" +
                    string.Join("\n", result.Failures.Take(10)) + suffix);
            }
        });
    }

    private async void Slice_Click(object sender, RoutedEventArgs e)
    {
        ApplyPendingInspectorEdits();
        var path = ChooseImage("选择需要切分的大图");
        if (path is null)
            return;
        BitmapSource? source = null;
        if (!await WorkAsync("正在读取大图…", (_, _) => Pixels.Load(path), image => source = image) || source is null)
            return;
        var dialog = new SliceWindow(source, Path.GetFileNameWithoutExtension(path)) { Owner = this };
        if (dialog.ShowDialog() != true)
        {
            StatusLine.Text = dialog.LastExportStatus ?? "已取消切分";
            return;
        }
        await WorkAsync("正在生成精灵…", (token, progress) =>
            Slices.CreateSprites(source, dialog.Regions, dialog.Prefix, token, progress),
            sprites => AddImportedSprites(sprites, $"已切分 {sprites.Length} 张精灵"));
    }

    private async void Replace_Click(object sender, RoutedEventArgs e)
    {
        ApplyPendingInspectorEdits();
        if (Selected is not { } old)
        {
            StatusLine.Text = "选择一张精灵再替换源图";
            return;
        }
        var path = ChooseImage("选择替换图片");
        if (path is null)
            return;
        await WorkAsync("正在替换源图…", (token, _) => Pixels.Create(old.Name, SpriteImage.FromFile(path, token)), result =>
        {
            var trim = old.Trim == TrimMode.Manual && !old.Manual.Fits(result.Width, result.Height) ? TrimMode.Auto : old.Trim;
            UpdateSprite(result with { Id = old.Id, Trim = trim, Manual = old.Manual, Position = old.Position },
                trim == old.Trim ? $"已替换「{old.Name}」" : $"已替换「{old.Name}」，裁剪模式已改为自动");
        });
    }

    private string? ChooseImage(string title)
    {
        var dialog = new OpenFileDialog { Title = title, Filter = ImageFilter };
        return dialog.ShowDialog(this) == true ? dialog.FileName : null;
    }

    private string? ChooseDirectory(string title)
    {
        var dialog = new OpenFolderDialog { Title = title };
        return dialog.ShowDialog(this) == true ? dialog.FolderName : null;
    }

    private void Undo_Click(object sender, RoutedEventArgs e)
    {
        var reload = _atlasDraft || _spriteDraft;
        ClearInspectorDrafts();
        if (_undo.Count == 0)
        {
            if (reload)
                UpdateView(reloadInspectors: true);
            return;
        }
        _redo.Push(_library);
        _library = _undo[^1];
        _undo.RemoveAt(_undo.Count - 1);
        UpdateView(reloadInspectors: reload);
        StatusLine.Text = "已撤销";
    }

    private void Redo_Click(object sender, RoutedEventArgs e)
    {
        var reload = _atlasDraft || _spriteDraft;
        ClearInspectorDrafts();
        if (!_redo.TryPop(out var project))
        {
            if (reload)
                UpdateView(reloadInspectors: true);
            return;
        }
        _undo.Add(_library);
        _library = project;
        UpdateView(reloadInspectors: reload);
        StatusLine.Text = "已重做";
    }

    private void Rename_Click(object sender, RoutedEventArgs e)
    {
        ApplyPendingInspectorEdits();
        if (_selected.Count == 0)
        {
            StatusLine.Text = "请选择要重命名的精灵";
            return;
        }
        if (Selected is not null)
        {
            SpritePropertiesPane.UpdateLayout();
            SpriteNameBox.BringIntoView();
            SpriteNameBox.Focus();
            SpriteNameBox.SelectAll();
            return;
        }
        var name = PromptWindow.Ask(this, $"批量重命名 {_selected.Count} 张精灵",
            "名称前缀（按列表顺序添加 _001、_002…）", "sprite");
        if (name is null)
            return;
        TryUi(() =>
        {
            ValidateSpriteName(name);
            var index = 0;
            var list = _project.Sprites.Select(sprite => !_selected.Contains(sprite.Id)
                ? sprite : sprite with { Name = $"{name}_{++index:000}" }).ToArray();
            Commit(_project with { Sprites = list }, $"已重命名 {_selected.Count} 张精灵");
        });
    }

    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        ApplyPendingInspectorEdits();
        var ids = _selected.ToHashSet();
        var selected = _project.Sprites.Where(sprite => ids.Contains(sprite.Id)).ToArray();
        if (selected.Length == 0)
            return;
        var target = selected.Length == 1 ? $"精灵「{selected[0].Name}」" : $"选中的 {selected.Length} 张精灵";
        if (NoticeWindow.Ask(this, "删除精灵", $"删除{target}？此操作可撤销。", "删除", cancelIsDefault: true) != true)
            return;
        Commit(_project with { Sprites = _project.Sprites.Where(sprite => !ids.Contains(sprite.Id)).ToArray() },
            $"已删除 {selected.Length} 张精灵，可撤销");
    }

    private Sprite[] SpritesToExtract(bool all) =>
        _project.Sprites.Where(sprite => all || _selected.Contains(sprite.Id)).ToArray();

    private async Task ExtractAsync(bool all)
    {
        var sprites = SpritesToExtract(all);
        if (sprites.Length == 0)
            return;
        var folder = ChooseDirectory(all ? "拆出全部 PNG · 选择输出目录" : "拆出所选 PNG · 选择输出目录");
        if (folder is null)
            return;
        if (Directory.EnumerateFiles(folder, "*.png").Any() &&
            NoticeWindow.Ask(this, "拆出 PNG", "目标目录已有 PNG。确认覆盖同名文件？", "覆盖") != true)
            return;
        await WorkAsync("正在拆出 PNG…", (token, progress) =>
        {
            SourceFiles.Extract(folder, sprites, progress, token);
            return sprites.Length;
        }, count => StatusLine.Text = $"已拆出 {count} 张 PNG · {folder}");
    }

    private async void Pack_Click(object sender, RoutedEventArgs e) => await PackAsync();

    private async Task PackAsync()
    {
        ApplyPendingInspectorEdits();
        if (_project.Sprites.Length == 0)
            return;
        var snapshot = _project;
        var success = await WorkAsync("正在规划图集…", (token, progress) => Packing.Pack(snapshot, progress, token), packed =>
        {
            var count = Packing.GetPages(packed).Length;
            if (snapshot.Sprites.SequenceEqual(packed.Sprites))
                StatusLine.Text = $"已打包 {packed.Sprites.Length} 张精灵，共 {count} 页";
            else
                Commit(packed, $"已打包 {packed.Sprites.Length} 张精灵，共 {count} 页");
        });
        if (!success && _issues.Length > 0)
            IssuePanel.Visibility = Visibility.Visible;
    }

    private static void ValidateSpriteName(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Any(char.IsControl))
            throw new InvalidDataException("精灵名称不能为空或包含控制字符。");
        System.Xml.XmlConvert.VerifyXmlChars(name);
    }

    private static int Int(TextBox input, string label) => int.TryParse(input.Text, out var value)
        ? value : throw new InvalidDataException($"{label}必须是整数。");

    private void UpdateSprite(Sprite sprite, string status)
    {
        var previous = _project.Sprites.First(item => item.Id == sprite.Id);
        if (previous == sprite)
            return;
        Commit(_project with { Sprites = _project.Sprites.Select(item => item.Id == sprite.Id ? sprite : item).ToArray() }, status);
    }

    private void Search_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_ready || _updating)
            return;
        ApplyPendingInspectorEdits();
        _updating = true;
        try
        {
            RefreshList();
            ShowSelection();
        }
        finally { _updating = false; }
    }

    private void SpriteList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready || _updating || _operation is not null)
            return;
        var ids = SpriteList.SelectedItems.Cast<SpriteRow>().Select(row => row.Id).ToHashSet();
        ApplyPendingInspectorEdits();
        _selected.Clear();
        _selected.UnionWith(_spriteRows.Where(row => ids.Contains(row.Id)).Select(row => row.Id));
        _updating = true;
        try { SyncSpriteSelection(); }
        finally { _updating = false; }
        if (Selected is { } sprite && DisplayedSprite(sprite)?.Position is { } position && position.Page != _pageNumber)
        {
            _pageNumber = position.Page;
            PageBox.SelectedValue = position.Page;
        }
        ShowSelection();
    }

    private void SelectFromCanvas(Guid? id, bool toggle)
    {
        ApplyPendingInspectorEdits();
        if (!toggle)
            _selected.Clear();
        if (id is { } selected && !_selected.Add(selected) && toggle)
            _selected.Remove(selected);
        _updating = true;
        try
        {
            if (id is { } target && !SpriteList.Items.Cast<SpriteRow>().Any(row => row.Sprite.Id == target))
            {
                SearchBox.Clear();
                RefreshList();
            }
            SyncSpriteSelection();
            if (SpriteList.SelectedItem is { } item)
                SpriteList.ScrollIntoView(item);
            ShowSelection();
        }
        finally { _updating = false; }
    }

    private void Page_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready || _updating || PageBox.SelectedItem is not PageRow page)
            return;
        _pageNumber = page.Number;
        ShowPage(true);
    }

    private void Trim_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (ManualFields is not null)
            ManualFields.Visibility = TrimBox.SelectedIndex == (int)TrimMode.Manual ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Locate_Click(object sender, RoutedEventArgs e)
    {
        if (Selected is not { } selected || DisplayedSprite(selected) is not { Position: { } position } sprite)
            return;
        if (_pageNumber != position.Page)
        {
            _pageNumber = position.Page;
            PageBox.SelectedValue = position.Page;
            ShowPage(true);
        }
        Canvas.Locate(sprite);
    }

    private void Issues_Click(object sender, RoutedEventArgs e) =>
        IssuePanel.Visibility = IssuePanel.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;

    private void Issue_Activate(object sender, RoutedEventArgs e)
    {
        if (IssueList.SelectedItem is not LayoutIssue issue)
            return;
        SelectFromCanvas(issue.SpriteId, false);
        Locate_Click(sender, e);
    }

    private void Issue_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
            Issue_Activate(sender, e);
    }

    private void ZoomIn_Click(object sender, RoutedEventArgs e) => Canvas.ZoomBy(1.25);
    private void ZoomOut_Click(object sender, RoutedEventArgs e) => Canvas.ZoomBy(0.8);
    private void Fit_Click(object sender, RoutedEventArgs e) => Canvas.Fit();
    private void Actual_Click(object sender, RoutedEventArgs e) => Canvas.ActualPixels();
    private void Bounds_Changed(object sender, RoutedEventArgs e)
    {
        if (Canvas is not null)
            Canvas.ShowBounds = sender is CheckBox { IsChecked: true };
    }

    private void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (_operation is not null)
        {
            if (e.Key == Key.Escape)
                Cancel_Click(sender, e);
            e.Handled = true;
            return;
        }
        if (_chrome.HandleGlobalKey(e, FileMenu))
            return;
        var ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        var shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        if (e.OriginalSource is System.Windows.Controls.Primitives.TextBoxBase && (!ctrl || e.Key is Key.Z or Key.Y))
            return;
        e.Handled = true;
        switch (e.Key)
        {
            case Key.N when ctrl: New_Click(sender, e); break;
            case Key.O when ctrl: Open_Click(sender, e); break;
            case Key.S when ctrl && shift: SaveAs_Click(sender, e); break;
            case Key.S when ctrl: Save_Click(sender, e); break;
            case Key.I when ctrl: Import_Click(sender, e); break;
            case Key.E when Keyboard.Modifiers == ModifierKeys.Control && _exportItem.IsEnabled: Export_Click(sender, e); break;
            case Key.Z when ctrl && shift: Redo_Click(sender, e); break;
            case Key.Z when ctrl: Undo_Click(sender, e); break;
            case Key.Y when ctrl: Redo_Click(sender, e); break;
            case Key.F5: Pack_Click(sender, e); break;
            case Key.F when Keyboard.Modifiers == ModifierKeys.None && EditorChrome.KeyOriginatesIn(e, Canvas) && FitButton.IsEnabled:
                Canvas.Fit(); break;
            case Key.F2 when Keyboard.Modifiers == ModifierKeys.None && EditorChrome.KeyOriginatesIn(e, FolderList):
                if (!e.IsRepeat) RenameFolder_Click(sender, e);
                break;
            case Key.F2 when Keyboard.Modifiers == ModifierKeys.None &&
                (EditorChrome.KeyOriginatesIn(e, SpriteList) || EditorChrome.KeyOriginatesIn(e, Canvas)):
                if (!e.IsRepeat) Rename_Click(sender, e);
                break;
            case Key.Delete when Keyboard.Modifiers == ModifierKeys.None && EditorChrome.KeyOriginatesIn(e, FolderList):
                if (!e.IsRepeat) DeleteFolder_Click(sender, e);
                break;
            case Key.Delete when Keyboard.Modifiers == ModifierKeys.None &&
                (EditorChrome.KeyOriginatesIn(e, SpriteList) || EditorChrome.KeyOriginatesIn(e, Canvas)):
                if (!e.IsRepeat) Delete_Click(sender, e);
                break;
            default: e.Handled = false; break;
        }
    }

    protected override void OnPreviewTextInput(TextCompositionEventArgs e)
    {
        if (_operation is not null)
            e.Handled = true;
        base.OnPreviewTextInput(e);
    }

}
