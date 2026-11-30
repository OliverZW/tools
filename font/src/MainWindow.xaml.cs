using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;

namespace ArtFont;

public partial class MainWindow : Window
{
    private void AppearanceSettings_Click(object sender, RoutedEventArgs e) =>
        new SettingsWindow(this, ((App)Application.Current).Appearance).ShowDialog();

    private FontProject _project = new();
    private string? _projectPath;
    private Guid? _fontId;
    private Guid? _imageId;
    private Guid? _glyphId;
    private bool Dirty => !ReferenceEquals(_revision.Stamp, _saved);
    private bool _ready;
    private bool _updating;
    private bool _exporting;
    private readonly EditorChrome _chrome;
    private readonly MenuItem _exportItem;
    private static readonly Shortcut ExportShortcut = EditorChrome.Export with { Label = "导出全部 Cocos 字体" };
    private Guid? _shownGlyphId;
    private SourceImage? _inspectedSource;
    private (object Revision, FontState Content, FontLayout Layout)? _layoutCache;
    private (FontLayout Layout, string Text, Glyph? Sample)? _previewState;
    private FontFace? ActiveFont => _project.Fonts.Find(font => font.Id == _fontId) ?? _project.Fonts.FirstOrDefault();
    private IReadOnlyList<Glyph> ActiveGlyphs => ActiveFont is { } font ? font.Glyphs : [];
    private SourceImage? CurrentImage => _project.Images.FirstOrDefault(image => image.Entry.Id == _imageId);
    private Glyph? CurrentGlyph => _glyphId is Guid id ? ActiveGlyphs.FirstOrDefault(glyph => glyph.Id == id) : null;
    private SourceImage? SelectedSource => _glyphId is null ? CurrentImage : null;

    public MainWindow()
    {
        InitializeComponent();
        EditorChrome.AttachTitleBar(this);
        _chrome = new EditorChrome(this, "美术字体编辑器",
            ["导入 PNG、JPG 或素材目录。把 .artfont 工程拖到窗口也可打开。", "选择原图后，可使用整张图、智能切分或网格切分，调整预览后点生成字形。", "绑定字符并在文字预览查看排版。原图和字形的其他操作可从右键菜单打开。", "保存工程后，可导出 Cocos 使用的 FNT 和 PNG。"],
            [ImportShortcut, ExportShortcut],
            [EditorChrome.Undo, RedoShortcut, RenameShortcut, DeleteShortcut, new("提交字段", "Enter", "字体参数或字形属性")],
            [new("缩放", "滚轮"), new("平移", "中键拖动 / 空格+左键"), new("移动选框", "拖动框内"),
             new("调整选框", "拖动边角", "先选中一个框"), new("补画选框", "Shift+拖动")]);
        EditorChrome.AttachFileMenu(FileMenu, New_Click, Open_Click, Save_Click, SaveAs_Click);
        AttachInteractions();
        AttachFontControls();
        _exportItem = EditorChrome.Item(ExportShortcut, Export_Click);
        ExportMenu.Items.Add(_exportItem);
        SettingsMenu.Items.Add(EditorChrome.Item("外观", AppearanceSettings_Click));
        SettingsMenu.Items.Add(EditorChrome.Item("导出设置…", ProjectOutput_Click));
        _chrome.AttachHelpMenu(HelpMenu);
        HelpMenu.Items.Add(EditorChrome.Item("内置字体许可", BuiltinFontLicenses_Click));
        FitButton.ToolTip = EditorChrome.Fit.Keys;
        Surface.RegionSelected += SelectCanvasRegion;
        Surface.RegionRemoved += RemoveCanvasRegion;
        Surface.CropCommitted += CommitCanvasRegion;
        Surface.ZoomChanged += zoom => ZoomLabel.Text = zoom.ToString("P0", CultureInfo.InvariantCulture).Replace(" ", "");
        Surface.LoadFailed += message => SetStatus($"无法显示原图。{message}");
        Closed += (_, _) => SourceImage.ClearBitmapCache();
        WireSlicing();
        _ready = true;
        RefreshDocument();
        SetStatus("导入图片后，可拖动框选，或在原图属性里切分。");
    }

    private void RefreshDocument()
    {
        _updating = true;
        try
        {
            RefreshRows();
        }
        finally
        {
            _updating = false;
        }
        UpdateSelection();
    }

    private static void Pick(ListBox list, Guid? id)
    {
        if ((list.SelectedItem as Row)?.Id == id)
            return;
        list.SelectedItem = id is null ? null : list.Items.Cast<Row>().FirstOrDefault(item => item.Id == id);
        if (list.SelectedItem is Row row)
            list.ScrollIntoView(row);
    }

    private void UpdateSelection()
    {
        _updating = true;
        try
        {
            var source = SelectedSource;
            var font = ActiveFont;
            Pick(FontsList, font?.Id);
            Pick(ImagesList, source?.Entry.Id);
            Pick(GlyphsList, _glyphId);
            var image = CurrentImage;
            var glyph = CurrentGlyph;
            if (_shownGlyphId != glyph?.Id)
            {
                _shownGlyphId = glyph?.Id;
                SetFieldError(GlyphError, null);
            }
            if (_inspectedSource?.Entry.Id != source?.Entry.Id)
                ResetSlicing();
            _inspectedSource = source;
            CanvasEmpty.Visibility = image is null ? Visibility.Visible : Visibility.Collapsed;
            CanvasEmptyMessage.Text = _project.Images.Count == 0 ? "将图片、目录或工程拖到这里" : "选择一张原图或一个字形";
            CanvasHelp.Visibility = image is null ? Visibility.Collapsed : Visibility.Visible;
            RemoveImageButton.IsEnabled = source is not null;
            ZoomInButton.IsEnabled = ZoomOutButton.IsEnabled = ActualButton.IsEnabled = FitButton.IsEnabled = image is not null;
            BatchButton.IsEnabled = ActiveGlyphs.Any(item => !item.IsSpace);
            _exportItem.IsEnabled = !_exporting && _project.Fonts.Any(font => font.Glyphs.Any(item => !item.IsSpace));
            PropertiesHeading.Text = source is not null ? "原图属性" : glyph is not null ? "字形属性" : "字体属性";
            FontProperties.Visibility = source is null && glyph is null && font is not null ? Visibility.Visible : Visibility.Collapsed;
            NoFontProperties.Visibility = source is null && font is null ? Visibility.Visible : Visibility.Collapsed;
            SourceDetails.Visibility = source is null ? Visibility.Collapsed : Visibility.Visible;
            GlyphProperties.Visibility = glyph is null ? Visibility.Collapsed : Visibility.Visible;
            SourceName.Text = source?.Entry.Name ?? "";
            SourceSize.Text = source is null ? "" : $"{source.Width} × {source.Height} px";
            GlyphCharacter.IsReadOnly = glyph?.IsSpace == true;
            CropDetails.Visibility = glyph?.IsSpace == true ? Visibility.Collapsed : Visibility.Visible;
            OffsetX.IsEnabled = OffsetY.IsEnabled = glyph?.IsSpace != true;

            var layout = font is not null ? CurrentLayout(font) : null;
            SetFieldText(FontName, font?.Settings.Name ?? "");
            SetFieldText(FontSizeField, layout?.Metrics.Size.ToString(CultureInfo.InvariantCulture) ?? "");
            SetFieldText(LineHeightField, layout?.Metrics.LineHeight.ToString(CultureInfo.InvariantCulture) ?? "");
            SetFieldText(BaselineField, layout?.Metrics.Baseline.ToString(CultureInfo.InvariantCulture) ?? "");
            if (glyph is not null && layout is not null)
            {
                SetFieldText(GlyphCharacter, glyph.Character?.ToString() ?? "");
                GlyphCode.Text = glyph.Character is char character ? $"U+{(int)character:X4}" : "未绑定";
                SetNumber(CropX, glyph.Bounds.X);
                SetNumber(CropY, glyph.Bounds.Y);
                SetNumber(CropW, glyph.Bounds.Width);
                SetNumber(CropH, glyph.Bounds.Height);
                SetNumber(OffsetX, glyph.XOffset);
                SetNumber(OffsetY, layout.Metrics.YOffset(glyph));
                SetNumber(Advance, layout.Glyphs[glyph.Id].Advance);
            }
            UpdateFontControls(glyph);
            UpdateTitle();
            UpdatePreview(layout);
        }
        finally
        {
            _updating = false;
        }
        UpdateSlicePreview();
    }

    private void SelectGlyph(Guid id)
    {
        CommitFocusedField();
        var glyph = ActiveGlyphs.FirstOrDefault(item => item.Id == id);
        if (glyph is null)
            return;
        _glyphId = id;
        if (glyph.ImageId is not null)
            _imageId = glyph.ImageId;
        if (!_glyphRows.Any(row => row.Id == id))
        {
            _updating = true;
            GlyphSearch.Clear();
            RefreshGlyphRows();
            _updating = false;
        }
        UpdateSelection();
    }

    private void Images_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_updating || ImagesList.SelectedItem is not Row row || (_imageId == row.Id && _glyphId is null))
            return;
        CommitFocusedField();
        _imageId = row.Id;
        _glyphId = null;
        UpdateSelection();
    }

    private void Glyphs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_updating && GlyphsList.SelectedItem is Row row && _glyphId != row.Id)
            SelectGlyph(row.Id);
    }

    private void Import_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "选择字形图片",
            Filter = "图片（PNG、JPG）|*.png;*.jpg;*.jpeg",
            Multiselect = true,
        };
        if (dialog.ShowDialog(this) == true)
            Import(dialog.FileNames);
    }

    private void ImportFolder_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "选择素材目录" };
        if (dialog.ShowDialog(this) == true)
            Import([dialog.FolderName]);
    }

    internal void Import(string[] paths)
    {
        CommitFocusedField();
        var errors = new List<string>();
        var added = new List<SourceImage>();
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in paths)
        {
            try
            {
                if (!Directory.Exists(path))
                    files.Add(Path.GetFullPath(path));
                else
                    foreach (var file in Directory.EnumerateFiles(path, "*", new EnumerationOptions
                    {
                        RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint
                    }).Where(SourceImage.IsImagePath))
                        files.Add(file);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
            {
                errors.Add($"{Path.GetFileName(path)}：{error.Message}");
            }
        }
        var fingerprints = _project.Images.Select(image => image.PixelFingerprint).ToHashSet();
        var batch = files.Count > 1;
        var targetFont = batch ? ActiveFont : null;
        var skipped = 0;
        foreach (var path in GlyphOperations.SortImagePaths(files.ToArray()))
        {
            var name = Path.GetFileName(path);
            try
            {
                var image = SourceImage.ReadFile(path);
                if (!fingerprints.Add(image.PixelFingerprint))
                {
                    skipped++;
                    continue;
                }
                _project.Images.Add(image);
                added.Add(image);
                targetFont?.Glyphs.Add(CreateGlyph(image, image.FullBounds, GlyphOperations.SuggestCharacter(image.Entry.Name)));
            }
            catch (Exception exception)
            {
                errors.Add($"{name}：{exception.Message}");
            }
        }
        if (added.Count > 0)
        {
            _imageId = added[0].Entry.Id;
            _glyphId = null;
            var status = $"已导入 {added.Count} 张图片" + (targetFont is null ? "" : "并创建字形");
            Changed(skipped > 0 ? $"{status} · 已跳过 {skipped} 张重复图片" : status);
        }
        else if (skipped > 0)
            SetStatus($"已跳过 {skipped} 张重复图片");
        else if (errors.Count == 0)
            SetStatus("未找到可导入的 PNG 或 JPG 图片");
        if (errors.Count > 0)
        {
            var detail = string.Join("\n", errors.Take(5));
            if (errors.Count > 5)
                detail += $"\n另有 {errors.Count - 5} 个文件。";
            ShowError(added.Count > 0 ? "部分图片无法导入" : "图片无法导入", detail);
        }
    }

    private void Window_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = !_exporting && e.Data.GetData(DataFormats.FileDrop) is string[] files && CanDrop(files)
            ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void Window_Drop(object sender, DragEventArgs e)
    {
        if (!_exporting && e.Data.GetData(DataFormats.FileDrop) is string[] files && CanDrop(files))
        {
            if (files is [var project] && IsProjectPath(project))
                OpenProjectPath(project);
            else
                Import(files);
        }
        e.Handled = true;
    }

    private static bool CanDrop(string[] files) => files is [var path] && IsProjectPath(path) ||
        files.Any(path => SourceImage.IsImagePath(path) || Directory.Exists(path));

    private static bool IsProjectPath(string path) => Path.GetExtension(path).Equals(".artfont", StringComparison.OrdinalIgnoreCase);

    private void RemoveImage_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedSource is not SourceImage image)
            return;
        var affected = _project.Fonts.Select(font => (font.Settings.Name, Count: font.Glyphs.Count(glyph => glyph.ImageId == image.Entry.Id)))
            .Where(item => item.Count > 0).Select(item => $"「{item.Name}」  {item.Count} 个字形").ToArray();
        var impact = affected.Length == 0 ? "" : "\n\n以下字体中的相关字形也会被移除。\n" + string.Join("\n", affected);
        if (NoticeWindow.Ask(this, "移除原图", $"移除「{image.Entry.Name}」？此操作可撤销。{impact}",
                "移除", confirmByDefault: false) != true)
            return;
        foreach (var font in _project.Fonts)
            font.Glyphs.RemoveAll(glyph => glyph.ImageId == image.Entry.Id);
        _project.Images.Remove(image);
        _imageId = _project.Images.FirstOrDefault()?.Entry.Id;
        _glyphId = _imageId is null ? ActiveGlyphs.FirstOrDefault()?.Id : null;
        Changed("已从工程中移除原图。");
    }

    private void RemoveGlyph_Click(object sender, RoutedEventArgs e)
    {
        if (ActiveFont is not { } font || CurrentGlyph is not Glyph glyph)
            return;
        var index = font.Glyphs.IndexOf(glyph);
        var label = glyph.IsSpace ? "空格" : glyph.Character?.ToString() ?? $"字形 {index + 1}";
        if (NoticeWindow.Ask(this, "删除字形", $"删除「{label}」？此操作可撤销。", "删除", confirmByDefault: false) != true)
            return;
        font.Glyphs.RemoveAt(index);
        _glyphId = font.Glyphs.Count == 0 ? null : font.Glyphs[Math.Min(index, font.Glyphs.Count - 1)].Id;
        if (CurrentGlyph?.ImageId is Guid id && id != _imageId)
            _imageId = id;
        Changed("已删除选中字形。");
    }

    private static Glyph CreateGlyph(SourceImage image, Crop bounds, char? character = null) =>
        new(Guid.NewGuid(), image.Entry.Id, bounds, character);

    private void AddCrop(FontFace font, SourceImage image, Crop bounds)
    {
        var existing = font.Glyphs.FirstOrDefault(glyph => glyph.ImageId == image.Entry.Id && glyph.Bounds == bounds);
        if (existing is not null)
        {
            SelectGlyph(existing.Id);
            SetStatus("已选中这个区域的字形。");
            return;
        }
        var glyph = CreateGlyph(image, bounds);
        font.Glyphs.Add(glyph);
        _glyphId = glyph.Id;
        Changed(glyph.Character is char character ? $"已创建并绑定字符「{character}」。" : "已创建字形。在右侧绑定一个字符。");
    }

    internal void CanvasCropCommitted(Crop bounds, Guid? id)
    {
        CommitFocusedField();
        if (CurrentImage is not SourceImage image || !bounds.Fits(image.Width, image.Height))
            return;
        if (ActiveFont is not { } font)
        {
            SetStatus("新建字体后即可拖框创建字形。");
            return;
        }
        if (id is Guid glyphId)
        {
            var index = font.Glyphs.FindIndex(glyph => glyph.Id == glyphId);
            if (index >= 0)
            {
                font.Glyphs[index] = font.Glyphs[index] with { Bounds = bounds };
                Changed("已更新裁切区域。");
            }
            return;
        }
        AddCrop(font, image, bounds);
    }

    private void Space_Click(object sender, RoutedEventArgs e)
    {
        if (ActiveFont is not { } font || font.Glyphs.Any(glyph => glyph.IsSpace))
            return;
        var glyph = new Glyph(Guid.NewGuid(), null, default, ' ');
        font.Glyphs.Add(glyph);
        _glyphId = glyph.Id;
        Changed("已添加空格，可在右侧调整前进宽度。");
    }

    private void Batch_Click(object sender, RoutedEventArgs e)
    {
        CommitFocusedField();
        if (ActiveFont is not { } font)
            return;
        var targets = font.Glyphs.Where(glyph => !glyph.IsSpace).ToArray();
        if (targets.Length == 0)
            return;
        var dialog = new BatchBindingWindow(this, targets);
        if (dialog.ShowDialog() != true)
            return;
        var updates = dialog.Result.ToDictionary(glyph => glyph.Id);
        for (var index = 0; index < font.Glyphs.Count; index++)
        {
            if (updates.TryGetValue(font.Glyphs[index].Id, out var glyph))
                font.Glyphs[index] = glyph;
        }
        Changed($"已按列表顺序绑定 {updates.Count} 个字符。");
    }

    private static int Number(TextBox field) => int.TryParse(field.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number)
        ? number : throw new InvalidDataException("请输入有效的整数参数。");

    private static void SetNumber(TextBox field, int number) => SetFieldText(field, number.ToString(CultureInfo.InvariantCulture));

    private static void SetFieldText(TextBox field, string text)
    {
        if (field.Text == text)
            return;
        var caret = field.CaretIndex;
        field.Text = text;
        if (field.IsKeyboardFocused)
            field.CaretIndex = Math.Min(caret, text.Length);
    }

    private void AddGlyphs(SourceImage image, Crop[] preview)
    {
        if (ActiveFont is not { } font || preview.Length == 0)
            return;
        var existing = font.Glyphs.Where(glyph => glyph.ImageId == image.Entry.Id).Select(glyph => glyph.Bounds).ToHashSet();
        var added = preview.Where(existing.Add).Select(bounds => CreateGlyph(image, bounds)).ToArray();
        if (added.Length == 0)
        {
            SetStatus("这些区域已存在对应字形。");
            return;
        }
        font.Glyphs.AddRange(added);
        _glyphId = added[0].Id;
        Changed($"已生成 {added.Length} 个字形。可使用「批量绑字」填入字符。");
    }

    private void UpdateCanvas()
    {
        var image = CurrentImage;
        var regions = ActiveGlyphs.Where(glyph => glyph.ImageId == _imageId && !glyph.IsSpace)
            .Select(glyph => new CropRegion(glyph.Id, glyph.Bounds));
        var shown = SmartPreviewOpen ? _smartRegions : regions;
        Surface.Show(image, shown, SmartPreviewOpen ? _smartSelectedId : _glyphId, _slicePreview);
        CanvasEditHint.Text = ActiveFont is not null || SmartPreviewOpen
            ? "拖框移动 · 拖边角调整 · 空白处或 Shift 拖动添框"
            : "可在原图属性中切分，新建字体后可生成字形";
        CanvasInfo.Text = image is null ? "" : $"{image.Width} × {image.Height} px";
        if (image is null)
            ZoomLabel.Text = "—";
    }

    private void ZoomIn_Click(object sender, RoutedEventArgs e) => Surface.ZoomBy(1.25);
    private void ZoomOut_Click(object sender, RoutedEventArgs e) => Surface.ZoomBy(0.8);
    private void Actual_Click(object sender, RoutedEventArgs e) => Surface.ActualPixels();
    private void Fit_Click(object sender, RoutedEventArgs e) => Surface.Fit();

    private void Preview_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_ready && !_updating)
            UpdatePreview();
    }

    private void UpdatePreview(FontLayout? layout = null)
    {
        var font = ActiveFont;
        PreviewText.IsEnabled = font is not null;
        PreviewEmpty.Text = font is null ? "新建字体后可预览文字" : "添加字形后可查看字体效果";
        if (font is null)
        {
            if (_previewState is not null)
            {
                _previewState = null;
                Preview.Clear();
            }
            PreviewEmpty.Visibility = Visibility.Visible;
            PreviewNotice.Text = "";
            PreviewNotice.ToolTip = null;
            return;
        }
        var text = PreviewText.Text;
        Glyph? sample = null;
        if (text.Length == 0 && CurrentGlyph is { IsSpace: false, Character: null } unbound)
            sample = unbound;
        else if (text.Length == 0)
            text = new string(font.Glyphs.Where(glyph => glyph.Character is not null && !glyph.IsSpace)
                .Select(glyph => glyph.Character!.Value).Distinct().Take(24).ToArray());
        if (text.Length == 0)
            sample ??= font.Glyphs.FirstOrDefault(glyph => !glyph.IsSpace);
        layout ??= CurrentLayout(font);
        var next = (layout, text, sample);
        if (_previewState == next)
            return;
        _previewState = next;
        PreviewEmpty.Visibility = text.Length == 0 && sample is null ? Visibility.Visible : Visibility.Collapsed;
        PreviewNotice.Text = Preview.Show(font, _project.Images, layout, text, sample);
        PreviewNotice.ToolTip = PreviewNotice.Text;
    }

    private FontLayout CurrentLayout(FontFace font)
    {
        if (_layoutCache is { } current && current.Content.Id == font.Id && current.Revision == _revision.Stamp)
            return current.Layout;
        var content = _revision.Fonts.FirstOrDefault(state => state.Id == font.Id) ?? font.Snapshot();
        content = content with { Settings = content.Settings with { Name = "", Output = null } };
        var layout = _layoutCache is { } cached && cached.Content.Id == content.Id &&
            cached.Content.Settings == content.Settings && cached.Content.Glyphs.AsSpan().SequenceEqual(content.Glyphs)
                ? cached.Layout : new FontLayout(font);
        _layoutCache = (_revision.Stamp, content, layout);
        return layout;
    }

    private void Field_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
            return;
        if (sender is TextBox field)
            CommitField(field);
        e.Handled = true;
    }

    private void MetricField_Commit(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (sender is TextBox field)
            CommitField(field);
    }

    private void GlyphField_Commit(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (sender is TextBox field)
            CommitField(field);
    }

    private void CommitFocusedField()
    {
        CommitPendingField();
        _fontEffects.CommitPending();
        _glyphEffects.CommitPending();
        if (Keyboard.FocusedElement is TextBox field && IsAncestorOf(field))
            CommitField(field);
    }

    private void CommitField(TextBox field)
    {
        if (ReferenceEquals(_pendingField, field))
        {
            _pendingField = null;
            _inspectorTimer.Stop();
        }
        if (field.Tag is "name" or "size" or "line" or "baseline")
            CommitMetric(field);
        else if (field.Tag is "output-dir" or "output-prefix")
            CommitFontOutput(field);
        else if (field.Tag is "character" or "x" or "y" or "width" or "height" or "offset-x" or "offset-y" or "advance")
            CommitGlyph(field);
    }

    private void CommitMetric(TextBox field)
    {
        if (_updating || !_ready || ActiveFont is not { } font)
            return;
        var settings = font.Settings;
        var actual = new FontLayout(font).Metrics;
        try
        {
            settings = field.Tag switch
            {
                "name" => settings with { Name = field.Text.Trim() },
                "size" when Number(field) != actual.Size => settings with { Size = Number(field) },
                "line" when Number(field) != actual.LineHeight => settings with { LineHeight = Number(field) },
                "baseline" when Number(field) != actual.Baseline => settings with { Baseline = Number(field) },
                _ => settings,
            };
            if (!FontProject.IsValidSettings(settings))
                throw new InvalidDataException("名称不能为空或含引号。字号和行高需为 1–16384，基线需为 0–16384。");
            if (_project.Fonts.Any(other => other != font && FontNameEquals(other.Settings.Name, settings.Name)))
                throw new InvalidDataException("工程中已有同名字体。");
            SetFieldError(MetricError, null);
            if (settings == font.Settings)
                return;
            font.Settings = settings;
            Changed("已更新字体参数。");
        }
        catch (InvalidDataException exception)
        {
            SetFieldError(MetricError, exception.Message);
        }
    }

    private void CommitGlyph(TextBox field)
    {
        if (_updating || !_ready || ActiveFont is not { } font || CurrentGlyph is not Glyph glyph || field.IsReadOnly || !field.IsEnabled)
            return;
        try
        {
            var layout = new FontLayout(font);
            var bounds = glyph.Bounds;
            var updated = field.Tag switch
            {
                "character" => glyph with { Character = ParseCharacter(field.Text) },
                "x" or "y" or "width" or "height" => glyph with { Bounds = new Crop(Number(CropX), Number(CropY), Number(CropW), Number(CropH)) },
                "offset-x" => glyph with { XOffset = BoundedNumber(field, -32768, 32767) },
                "offset-y" when Number(field) != layout.Metrics.YOffset(glyph) => glyph with { YOffset = BoundedNumber(field, -32768, 32767) },
                "advance" when Number(field) != layout.Glyphs[glyph.Id].Advance => glyph with { Advance = BoundedNumber(field, 0, 32767) },
                _ => glyph,
            };
            if (updated.Bounds != bounds && (CurrentImage is not SourceImage image || !updated.Bounds.Fits(image.Width, image.Height)))
                throw new InvalidDataException("裁切区域超出原图边界，宽和高必须大于 0。");
            SetFieldError(GlyphError, null);
            if (updated == glyph)
                return;
            font.Glyphs[font.Glyphs.IndexOf(glyph)] = updated;
            Changed("已更新字形属性。");
        }
        catch (InvalidDataException exception)
        {
            SetFieldError(GlyphError, exception.Message);
        }
    }

    private static char? ParseCharacter(string text) => text.Length switch
    {
        0 => null,
        1 when FontProject.IsVisibleCharacter(text[0]) => text[0],
        _ => throw new InvalidDataException("请绑定一个 BMP 字符。制作空格请在字形列表右键选择「添加空格」。"),
    };

    private static int BoundedNumber(TextBox field, int minimum, int maximum)
    {
        var number = Number(field);
        if (number < minimum || number > maximum)
            throw new InvalidDataException($"请输入 {minimum} 到 {maximum} 之间的整数。");
        return number;
    }

    private void AutoMetrics_Click(object sender, RoutedEventArgs e)
    {
        if (ActiveFont is not { } font)
            return;
        var settings = font.Settings with { Size = null, LineHeight = null, Baseline = null };
        if (settings != font.Settings)
        {
            font.Settings = settings;
            Changed("已恢复自动字体尺寸。");
        }
    }

    private void AutoGlyph_Click(object sender, RoutedEventArgs e)
    {
        if (ActiveFont is not { } font || CurrentGlyph is not Glyph glyph)
            return;
        var updated = glyph with { XOffset = glyph.SourceMetrics?.XOffset ?? 0, YOffset = null, Advance = null };
        if (updated != glyph)
        {
            font.Glyphs[font.Glyphs.IndexOf(glyph)] = updated;
            Changed("已恢复字形的默认排版。");
        }
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (_chrome.HandleGlobalKey(e, FileMenu))
            return;
        if (Keyboard.Modifiers == ModifierKeys.None)
        {
            var onCanvas = EditorChrome.KeyOriginatesIn(e, CanvasScroll);
            var inImages = EditorChrome.KeyOriginatesIn(e, ImagesList);
            var inFonts = EditorChrome.KeyOriginatesIn(e, FontsList);
            var inGlyphs = EditorChrome.KeyOriginatesIn(e, GlyphsList);
            var inSmartList = EditorChrome.KeyOriginatesIn(e, SmartSlices);
            if (e.Key == Key.Escape && SmartPreviewOpen &&
                (onCanvas || EditorChrome.KeyOriginatesIn(e, SourceDetails)))
            {
                if (_smartRequest is { } scan)
                    scan.Cancel();
                else
                    Single_Click(this, e);
            }
            else if (e.Key == Key.F && onCanvas && FitButton.IsEnabled)
                Surface.Fit();
            else if (e.Key == Key.Enter && inFonts)
                ShowFontProperties();
            else if (e.Key == Key.F2 && (inImages || inFonts || inGlyphs || onCanvas))
            {
                if (!e.IsRepeat && inImages)
                    RenameSource();
                else if (!e.IsRepeat && inFonts)
                    RenameFont();
                else if (!e.IsRepeat)
                    FocusCharacter();
            }
            else if (e.Key == Key.Delete && (inImages || inFonts || inGlyphs || onCanvas || inSmartList))
            {
                if (!e.IsRepeat && inImages)
                    RemoveImage_Click(this, e);
                else if (!e.IsRepeat && inFonts)
                    RemoveFont_Click(this, e);
                else if (!e.IsRepeat && (onCanvas || inSmartList) && SmartPreviewOpen)
                    RemoveSmart_Click(this, e);
                else if (!e.IsRepeat)
                    RemoveGlyph_Click(this, e);
            }
            else
                return;
            e.Handled = true;
            return;
        }
        if (Keyboard.Modifiers is not (ModifierKeys.Control or (ModifierKeys.Control | ModifierKeys.Shift)))
            return;
        if (e.OriginalSource is System.Windows.Controls.Primitives.TextBoxBase && e.Key is Key.Z or Key.Y)
            return;
        switch (e.Key)
        {
            case Key.N when Keyboard.Modifiers == ModifierKeys.Control:
                New_Click(this, new RoutedEventArgs());
                break;
            case Key.O when Keyboard.Modifiers == ModifierKeys.Control:
                Open_Click(this, new RoutedEventArgs());
                break;
            case Key.S:
                SaveProject(saveAs: Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));
                break;
            case Key.I when Keyboard.Modifiers == ModifierKeys.Control:
                Import_Click(this, e);
                break;
            case Key.Z when Keyboard.Modifiers.HasFlag(ModifierKeys.Shift):
            case Key.Y when Keyboard.Modifiers == ModifierKeys.Control:
                Redo();
                break;
            case Key.Z when Keyboard.Modifiers == ModifierKeys.Control:
                Undo();
                break;
            case Key.E when Keyboard.Modifiers == ModifierKeys.Control && _exportItem.IsEnabled:
                Export_Click(this, e);
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    private void New_Click(object sender, RoutedEventArgs e)
    {
        if (ConfirmDiscard())
            SwitchDocument(new FontProject(), null);
    }

    private void Open_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Title = "打开工程", Filter = "美术字体工程|*.artfont" };
        if (dialog.ShowDialog(this) == true)
            OpenProjectPath(dialog.FileName);
    }

    internal void OpenProjectPath(string path)
    {
        if (!IsProjectPath(path) || !ConfirmDiscard())
            return;
        try
        {
            SwitchDocument(ProjectStore.Open(path), path);
        }
        catch (Exception exception)
        {
            ShowError("无法打开工程", exception.Message);
        }
    }

    internal void SwitchDocument(FontProject project, string? path)
    {
        Surface.CancelPendingLoad();
        SourceImage.ClearBitmapCache();
        _layoutCache = null;
        _previewState = null;
        Preview.Clear();
        _project = project;
        _projectPath = path;
        _fontId = project.Fonts.FirstOrDefault()?.Id;
        _imageId = project.Images.FirstOrDefault()?.Entry.Id;
        _glyphId = _imageId is null ? ActiveGlyphs.FirstOrDefault()?.Id : null;
        _undo.Clear();
        _redo.Clear();
        _revision = Snapshot();
        _saved = _revision.Stamp;
        ClearFieldErrors();
        _gridInputs.Clear();
        _updating = true;
        ResetSlicing();
        _inspectedSource = SelectedSource;
        GlyphSearch.Clear();
        PreviewText.Clear();
        _updating = false;
        RefreshDocument();
        Surface.Fit();
        SetStatus(path is null ? "新工程已就绪。导入 PNG 或 JPG 开始制作。" : $"已打开工程  {Path.GetFileName(path)}");
    }

    private void Save_Click(object sender, RoutedEventArgs e) => SaveProject(saveAs: false);
    private void SaveAs_Click(object sender, RoutedEventArgs e) => SaveProject(saveAs: true);

    private bool SaveProject(bool saveAs)
    {
        CommitFocusedField();
        var path = _projectPath;
        if (saveAs || path is null)
        {
            var dialog = new SaveFileDialog
            {
                Title = "保存美术字体工程",
                Filter = "美术字体工程|*.artfont",
                DefaultExt = ".artfont",
                FileName = "ArtFont",
            };
            if (dialog.ShowDialog(this) != true)
                return false;
            path = dialog.FileName;
        }
        try
        {
            ProjectStore.Save(_project, path);
            _projectPath = path;
            _saved = _revision.Stamp;
            UpdateTitle();
            SetStatus($"工程已保存  {path}");
            return true;
        }
        catch (Exception exception)
        {
            ShowError("保存工程失败", exception.Message);
            return false;
        }
    }

    private bool ConfirmDiscard()
    {
        CommitFocusedField();
        if (!Dirty)
            return true;
        var choice = NoticeWindow.Ask(this, "保存工程", "当前工程有未保存的改动。是否保存？", "保存", "不保存");
        return choice == false || choice == true && SaveProject(saveAs: false);
    }

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (_exporting || _sliceExporting)
        {
            SetStatus("正在导出，请等导出完成再关闭窗口。");
            e.Cancel = true;
        }
        else
        {
            e.Cancel = !ConfirmDiscard();
        }
    }

    private void Changed(string status)
    {
        var next = Snapshot();
        if (HasChanges(_revision, next))
        {
            _undo.Add(_revision);
            if (_undo.Count > HistoryLimit)
                _undo.RemoveAt(0);
            _redo.Clear();
            _revision = next;
        }
        RefreshDocument();
        SetStatus(status);
    }

    private void UpdateTitle()
    {
        var name = _projectPath is null ? "未保存工程" : Path.GetFileNameWithoutExtension(_projectPath);
        ProjectTitle.Text = Dirty ? name + " *" : name;
        Title = $"{ProjectTitle.Text} · 美术字体编辑器";
        _undoItem.IsEnabled = _undo.Count > 0;
        _redoItem.IsEnabled = _redo.Count > 0;
    }

    private void SetStatus(string message) => Status.Text = message;

    private void ShowError(string title, string message)
    {
        SetStatus(message.ReplaceLineEndings(" "));
        NoticeWindow.Warn(this, title, message);
    }
}
