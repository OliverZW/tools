using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shell;
using System.Windows.Threading;
using ArtFont;

internal static partial class Program
{
    private sealed class TestApplication : App
    {
        protected override void OnStartup(StartupEventArgs e)
        {
            // Individual tests show their windows with an isolated preference file.
        }
    }

    [STAThread]
    private static int Main(string[] args)
    {
        var directory = args.Length == 0
            ? Path.Combine(Path.GetTempPath(), $"ArtFont.Tests-{Guid.NewGuid():N}")
            : Path.GetFullPath(args[0]);
        Directory.CreateDirectory(directory);
        try
        {
            var app = new TestApplication { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            app.InitializeAppearance(Path.Combine(directory, "appearance", "theme.txt"));
            Run(directory);
            Console.WriteLine("PASS: image slicing and PNG export, grid, mapping, preview, portable project, BMFont/PNG pixels, export rollback and live themes.");
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error);
            return 1;
        }
        finally
        {
            if (args.Length == 0)
                Directory.Delete(directory, recursive: true);
        }
    }

    private static void Run(string directory)
    {
        var sheetPath = Path.Combine(directory, "sheet.png");
        var sheet = BuildSheet();
        File.WriteAllBytes(sheetPath, sheet);
        var source = SourceImage.Read(new ImageEntry(Guid.NewGuid(), "sheet.png"), File.ReadAllBytes(sheetPath));
        var cuts = GlyphGrid.BySize(source, 1, 1, 5, 4, 1, 1);
        Check(cuts.SequenceEqual([new(1, 1, 5, 4), new(7, 1, 5, 4), new(1, 6, 5, 4), new(7, 6, 5, 4)]), "Grid order or spacing");
        var even = GlyphGrid.ByCount(source, 1, 0, 3, 2, 1, 1);
        Check(even.SequenceEqual([new(1, 0, 3, 5), new(5, 0, 4, 5), new(10, 0, 4, 5),
            new(1, 6, 3, 6), new(5, 6, 4, 6), new(10, 6, 4, 6)]), "Count mode spreads spare pixels after margins and gaps");
        Throws<InvalidDataException>(() => GlyphGrid.BySize(source, 2, 1, 13, 4, 1, 1), "Fixed grid bounds");
        Throws<InvalidDataException>(() => GlyphGrid.ByCount(source, 0, 0, 15, 2, 0, 0), "Count grid cannot make zero-width cells");
        Throws<InvalidDataException>(() => SourceImage.Read(new ImageEntry(Guid.NewGuid(), "损坏.png"), [1, 2, 3]), "Corrupt image");
        Check(GlyphOperations.SortImagePaths(["10.jpg", "2.jpg", "1.png"]).SequenceEqual(["1.png", "2.jpg", "10.jpg"]), "Natural file order");
        Check(GlyphOperations.SuggestCharacter("中.png") == '中' && GlyphOperations.SuggestCharacter("10.jpg") is null, "File name binding");

        var project = CreateProjectWithFont();
        project.Fonts[0].Settings = new FontSettings("测试 Art", 11, 13, 9);
        project.Images.Add(source);
        var cells = cuts.Select(cut => new Glyph(Guid.NewGuid(), source.Entry.Id, cut, null)).ToArray();
        Throws<InvalidDataException>(() => GlyphOperations.Bind(cells, "中AA9"), "Duplicate batch input");
        Throws<InvalidDataException>(() => GlyphOperations.Bind(cells, "中A9"), "Batch length");
        Throws<InvalidDataException>(() => GlyphOperations.Bind(cells, "中A😀"), "Non-BMP batch input");
        project.Fonts[0].Glyphs.AddRange(GlyphOperations.Bind(cells, "中A9!"));
        project.Fonts[0].Glyphs[0] = project.Fonts[0].Glyphs[0] with { Bounds = new Crop(2, 2, 3, 2), XOffset = -2, YOffset = 1, Advance = 7 };
        var jpegPath = Path.Combine(directory, "z.jpg");
        File.WriteAllBytes(jpegPath, Encode(8, 6, Enumerable.Repeat((byte)255, 8 * 6 * 4).ToArray(), new JpegBitmapEncoder()));
        var jpeg = SourceImage.Read(new ImageEntry(Guid.NewGuid(), "z.jpg"), File.ReadAllBytes(jpegPath));
        project.Images.Add(jpeg);
        project.Fonts[0].Glyphs.Add(new Glyph(Guid.NewGuid(), jpeg.Entry.Id, jpeg.FullBounds, 'z'));
        project.Fonts[0].Glyphs.Add(new Glyph(Guid.NewGuid(), null, default, ' ', Advance: 8));

        var preview = new FontPreview();
        Check(preview.Show(project.Fonts[0], project.Images, new FontLayout(project.Fonts[0]), "中 A9!\nz") == "", "Multi-line preview and blank glyph");
        Check(preview.Height == 13 * 2 + 28, "Preview line height");
        Check(preview.Show(project.Fonts[0], project.Images, new FontLayout(project.Fonts[0]), "未😀").Contains("未"), "Missing glyph");

        CheckWindow(directory, sheetPath, jpegPath, project.Fonts[0].Glyphs.Take(4).ToArray());
        CheckMultiFont(directory);

        var projectPath = Path.Combine(directory, "测试.artfont");
        ProjectStore.Save(project, projectPath);
        ProjectStore.Save(project, projectPath);
        File.Move(sheetPath, sheetPath + ".removed");
        File.Move(jpegPath, jpegPath + ".removed");
        var portableFolder = Path.Combine(directory, "portable");
        Directory.CreateDirectory(portableFolder);
        var portablePath = Path.Combine(portableFolder, Path.GetFileName(projectPath));
        File.Move(projectPath, portablePath);
        var reopened = ProjectStore.Open(portablePath);
        BitmapFontExporter.Prepared PrepareReopened() =>
            BitmapFontExporter.Prepare(reopened.Fonts[0], reopened.Images.ToDictionary(image => image.Entry.Id));
        Check(reopened.Fonts[0].Settings == project.Fonts[0].Settings, "Restore font settings");
        Check(reopened.Fonts[0].Glyphs.SequenceEqual(project.Fonts[0].Glyphs), "Restore glyph mapping and metrics");
        Check(reopened.Images[0].Original.SequenceEqual(sheet), "Restore original PNG bytes");
        Check(reopened.Images[1].Width == 8 && reopened.Images[1].Height == 6, "Restore original JPEG");

        Throws<FontExportException>(() => BitmapFontExporter.Export(PrepareReopened(), Path.Combine(directory, "测试 Art.fnt"),
            overwrite: false), "Cocos page names containing spaces");
        var output = Path.Combine(directory, "测试_Art.fnt");
        BitmapFontExporter.Export(PrepareReopened(), output, overwrite: false);
        var lines = File.ReadAllLines(output);
        Check(lines[1].Contains("lineHeight=13 base=9") && lines[1].Contains("pages=1"), "BMFont header");
        Check(lines[2] == "page id=0 file=\"测试_Art.png\"" && lines[3] == "chars count=6", "BMFont page and count");
        var atlasPath = Path.ChangeExtension(output, ".png");
        var atlas = SourceImage.Read(new ImageEntry(Guid.NewGuid(), "atlas.png"), File.ReadAllBytes(atlasPath));
        Check(Field(lines[1], "scaleW") == atlas.Width && Field(lines[1], "scaleH") == atlas.Height, "Atlas header dimensions");
        var charLine = lines.Single(line => line.StartsWith("char id=20013 ", StringComparison.Ordinal));
        var x = Field(charLine, "x");
        var y = Field(charLine, "y");
        Check(Field(charLine, "width") == 3 && Field(charLine, "height") == 2 &&
            Field(charLine, "xoffset") == -2 && Field(charLine, "yoffset") == 1 && Field(charLine, "xadvance") == 7, "Glyph crop and metrics");
        Check(Pixel(atlas.Bitmap, x, y).SequenceEqual(Pixel(source.Bitmap, 2, 2)), "Original RGBA pixel");
        Check(Pixel(atlas.Bitmap, x, y)[3] == 127 && Pixel(atlas.Bitmap, x - 1, y)[3] == 0, "Alpha and gutter");
        var spaceLine = lines.Single(line => line.StartsWith("char id=32 ", StringComparison.Ordinal));
        Check(Field(spaceLine, "xadvance") == 8 && Pixel(atlas.Bitmap, Field(spaceLine, "x"), Field(spaceLine, "y"))[3] == 0, "Space metrics and transparency");

        var png = File.ReadAllBytes(atlasPath);
        File.WriteAllText(output + ".meta", "keep this");
        BitmapFontExporter.Export(PrepareReopened(), output, overwrite: true);
        Check(png.SequenceEqual(File.ReadAllBytes(atlasPath)) && File.ReadAllText(output + ".meta") == "keep this", "Deterministic overwrite");

        var blockedPath = Path.Combine(directory, "blocked.fnt");
        var previousPng = Path.ChangeExtension(blockedPath, ".png");
        Directory.CreateDirectory(blockedPath);
        File.WriteAllBytes(previousPng, sheet);
        Throws<IOException>(() => BitmapFontExporter.Export(PrepareReopened(), blockedPath, overwrite: true), "Export rollback");
        Check(sheet.SequenceEqual(File.ReadAllBytes(previousPng)), "Previous PNG restored");

        var original = reopened.Fonts[0].Glyphs[0];
        reopened.Fonts[0].Glyphs[0] = original with { Character = null };
        Check(Throws<FontExportException>(() => PrepareReopened(), "Missing binding").GlyphId == original.Id, "Unbound row");
        reopened.Fonts[0].Glyphs[0] = original with { Character = 'A' };
        Check(Throws<FontExportException>(() => PrepareReopened(), "Duplicate binding").GlyphId == reopened.Fonts[0].Glyphs[1].Id, "Duplicate row");
        reopened.Fonts[0].Glyphs[0] = original with { Bounds = new Crop(12, 0, 4, 4) };
        Throws<FontExportException>(() => PrepareReopened(), "Out of bounds crop");

        var large = SourceImage.Read(new ImageEntry(Guid.NewGuid(), "large.png"),
            Encode(4095, 1, new byte[4095 * 4], new PngBitmapEncoder()));
        reopened.Images.Add(large);
        reopened.Fonts[0].Glyphs[0] = original with { ImageId = large.Entry.Id, Bounds = large.FullBounds };
        Throws<FontExportException>(() => PrepareReopened(), "Atlas side limit");
        reopened.Fonts[0].Glyphs[0] = original with { ImageId = large.Entry.Id, Bounds = new Crop(0, 0, 4094, 1),
            Effects = new FontEffects(Bold: new BoldEffect(true, 1)), UseCustomEffects = true };
        Check(Throws<FontExportException>(() => PrepareReopened(), "Styled atlas side limit").GlyphId == original.Id,
            "Preflight catches overflow caused by a glyph effect");
        var wide = SourceImage.Read(new ImageEntry(Guid.NewGuid(), "square.png"),
            Encode(2900, 2900, new byte[2900 * 2900 * 4], new PngBitmapEncoder()));
        reopened.Images.Add(wide);
        reopened.Fonts[0].Glyphs[0] = original with { ImageId = wide.Entry.Id, Bounds = wide.FullBounds };
        reopened.Fonts[0].Glyphs[1] = reopened.Fonts[0].Glyphs[1] with { ImageId = wide.Entry.Id, Bounds = wide.FullBounds };
        Throws<FontExportException>(() => BitmapFontExporter.Export(PrepareReopened(), output, overwrite: false), "Total atlas limit");
    }

    private static void CheckWindow(string directory, string sheetPath, string jpegPath, Glyph[] sampleGlyphs)
    {
        var window = new MainWindow();
        var root = (FrameworkElement)window.Content;
        var images = Control<ListBox>("ImagesList");
        var glyphs = Control<ListBox>("GlyphsList");
        var export = (MenuItem)Control<MenuItem>("ExportMenu").Items[0];
        Arrange();
        Check(Control<Button>("ImageImportButton").Visibility == Visibility.Visible &&
            Control<StackPanel>("CanvasEmpty").Visibility == Visibility.Visible, "The import menu is available before the first source");
        Check(!export.IsEnabled, "Empty projects cannot export");
        Check(window.FindName("SpaceButton") is null && window.FindName("RemoveGlyphButton") is null,
            "The glyph list has no bottom action buttons");
        ChooseFontMenu(window, "空白字体");
        window.Import([sheetPath]);
        Check(images.Items.Count == 1 && glyphs.Items.Count == 0 &&
            Control<Button>("ImageImportButton").Visibility == Visibility.Visible &&
            Control<StackPanel>("CanvasEmpty").Visibility == Visibility.Collapsed, "Image import moves to the source list");

        WaitForUi(window, window.EnterGridAsync);
        var gridMode = Control<ComboBox>("GridMode");
        var gridFeedback = Control<TextBlock>("GridFeedback");
        Check(gridMode.SelectedIndex == 0 && gridFeedback.Text.Contains("1 行 1 列"), "Grid defaults to count mode");
        Control<TextBox>("GridCols").Text = "2";
        Control<TextBox>("GridRows").Text = "2";
        Check(gridFeedback.Text.Contains("4 格") && Control<Button>("GenerateGlyphs").IsEnabled,
            "Increasing rows and columns works without editing cell dimensions");
        Control<TextBox>("GridCols").Text = "999";
        Check(!Control<Button>("GenerateGlyphs").IsEnabled && gridFeedback.Text.Contains("剩余像素"), "Invalid grid disables generation");
        Control<TextBox>("GridCols").Text = "2";
        Control<TextBox>("GridX").Text = "1";
        Control<TextBox>("GridY").Text = "1";
        Control<TextBox>("GridGapX").Text = "1";
        Control<TextBox>("GridGapY").Text = "1";
        gridMode.SelectedIndex = 1;
        Control<TextBox>("GridW").Text = "5";
        Control<TextBox>("GridH").Text = "4";
        gridMode.SelectedIndex = 0;
        Check(Control<TextBox>("GridRows").Text == "2" && gridFeedback.Text.Contains("2 行 2 列"), "Changing modes preserves row and column inputs");
        gridMode.SelectedIndex = 1;
        Click("GridButton");
        Check(Control<RadioButton>("GridButton").IsChecked == true && gridMode.SelectedIndex == 1,
            "Clicking the active mode leaves the grid open");
        Click("SingleButton");
        Click("GridButton");
        Check(gridMode.SelectedIndex == 1 && Control<TextBox>("GridW").Text == "5" && Control<TextBox>("GridGapY").Text == "1" &&
            gridFeedback.Text.Contains("2 行 2 列"), "Reopening grid options preserves fixed sizes and reports the inferred counts");
        Check(Control<Button>("GenerateGlyphs").IsEnabled, "Grid preview action");
        Click("GenerateGlyphs");
        Check(glyphs.Items.Count == 4, "Grid cuts in editor");
        foreach (var (index, bounds) in GlyphGrid.BySize(SourceImage.ReadFile(sheetPath), 1, 1, 5, 4, 1, 1).Index())
        {
            glyphs.SelectedIndex = index;
            Check(Control<TextBox>("CropX").Text == bounds.X.ToString() && Control<TextBox>("CropY").Text == bounds.Y.ToString(),
                "Grid generates glyphs in row-major order");
        }
        images.SelectedIndex = 0;
        Click("GridButton");
        Click("GenerateGlyphs");
        Check(glyphs.Items.Count == 4, "Generating the same grid skips identical existing crops");
        glyphs.SelectedIndex = 0;
        Check(images.SelectedIndex == -1 && Control<TextBlock>("PropertiesHeading").Text == "字形属性", "Grid selects the first new glyph");
        Check(export.IsEnabled, "Glyphs enable the export menu action");
        var projectTitle = Control<TextBlock>("ProjectTitle");
        Check(projectTitle.Text.EndsWith('*') && Equals(projectTitle.ToolTip, projectTitle.Text), "Status bar shows unsaved project state");

        var character = Control<TextBox>("GlyphCharacter");
        character.Text = "中";
        var lostFocus = new KeyboardFocusChangedEventArgs(Keyboard.PrimaryDevice, 0, character, Control<TextBox>("OffsetX"))
        {
            RoutedEvent = Keyboard.LostKeyboardFocusEvent,
        };
        character.RaiseEvent(lostFocus);
        Check(Control<TextBlock>("GlyphCode").Text == "U+4E2D", "Glyph field commit");

        Control<TextBox>("PreviewText").Text = "中X";
        Check(Control<TextBlock>("PreviewNotice").Text.Contains("X"), "Missing glyph in editor preview");
        glyphs.ContextMenu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "添加空格"))
            .RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Check(glyphs.Items.Count == 5 && character.IsReadOnly && Control<StackPanel>("CropDetails").Visibility == Visibility.Collapsed &&
            Control<TextBox>("Advance").IsEnabled && Control<TextBlock>("PropertiesHeading").Text == "字形属性", "Blank glyph in editor");

        var extraFolder = Directory.CreateDirectory(Path.Combine(directory, "extra-images")).FullName;
        var extraPixels = Enumerable.Repeat((byte)180, 8 * 6 * 4).ToArray();
        File.WriteAllBytes(Path.Combine(extraFolder, "zz.png"), Encode(8, 6, extraPixels, new PngBitmapEncoder()));
        window.Import([jpegPath, sheetPath, extraFolder]);
        Check(images.Items.Count == 3 && glyphs.Items.Count == 7 && Control<TextBlock>("Status").Text.Contains("已跳过 1 张重复图片"),
            "File and directory import skips an already loaded image");
        var originalRow = glyphs.Items[0];
        ChooseMenuItem(window, "EditMenu", 0);
        Check(images.Items.Count == 1 && glyphs.Items.Count == 5 && ReferenceEquals(glyphs.Items[0], originalRow), "Undo restores a full import in one step");
        ChooseMenuItem(window, "EditMenu", 1);
        Check(images.Items.Count == 3 && glyphs.Items.Count == 7 && ReferenceEquals(glyphs.Items[0], originalRow), "Redo restores the import without replacing unrelated rows");
        var search = Control<TextBox>("GlyphSearch");
        search.Text = "U+4E2D";
        Check(glyphs.Items.Count == 1 && ReferenceEquals(glyphs.Items[0], originalRow), "Glyph search matches Unicode and keeps reusable rows");
        search.Clear();
        images.SelectedIndex = 2;
        WaitForUi(window, window.EnterGridAsync);
        Check(gridMode.SelectedIndex == 0 && gridFeedback.Text.Contains("单格 8 × 6") && Control<TextBox>("GridCols").Text == "1",
            "Switching images initializes the new grid");
        Click("SingleButton");
        glyphs.SelectedIndex = 0;
        Arrange();
        Capture(window, Path.Combine(directory, "editor.png"));

        window.Width = window.MinWidth;
        window.Height = window.MinHeight;
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Left = -16000;
        window.Top = 0;
        window.ShowActivated = false;
        window.ShowInTaskbar = false;
        window.Show();
        try
        {
            var cancel = window.Dispatcher.InvokeAsync(() =>
            {
                var dialog = window.OwnedWindows.OfType<Window>().Single(candidate => candidate.Title == "删除字形");
                try
                {
                    Check(FindVisual<Button>(dialog, button => Equals(button.Content, "取消")) is { IsDefault: true, IsCancel: true } &&
                        FindVisual<TextBlock>(dialog, text => text.Text.Contains("「中」", StringComparison.Ordinal)) is not null,
                        "Delete names the glyph and defaults to Cancel");
                }
                finally { dialog.Close(); }
            }, DispatcherPriority.ApplicationIdle);
            Press(glyphs, Key.Delete);
            cancel.Task.GetAwaiter().GetResult();
            Check(glyphs.Items.Count == 7, "Cancel preserves the glyph");
            var zoom = Control<TextBlock>("ZoomLabel");
            Click("FitButton");
            window.UpdateLayout();
            var fitted = zoom.Text;
            Click("ZoomOutButton");
            window.UpdateLayout();
            var zoomed = zoom.Text;
            Check(zoomed != fitted, "Zoom changes the visible percentage");
            Press(Control<TextBox>("PreviewText"), Key.F);
            Check(zoom.Text == zoomed, "F in the text preview does not affect zoom");
            Press(Control<ScrollViewer>("CanvasScroll"), Key.F);
            window.UpdateLayout();
            Check(zoom.Text == fitted, "F on the canvas restores the fitted zoom");
            CheckHelp(window, directory);
            var transparentPixels = Encode(32, 32, new byte[32 * 32 * 4], new PngBitmapEncoder());
            var transparent = SourceImage.Read(new ImageEntry(Guid.NewGuid(), "transparent.png"), transparentPixels);
            var surface = Control<CropSurface>("Surface");
            surface.Show(transparent, [], null, []);
            surface.Fit();
            sampleGlyphs[0] = sampleGlyphs[0] with { Character = null };
            CheckAppearance(window, surface, sampleGlyphs, directory);
            CheckSliceModes(window, directory);
            CheckImageSlices(window, directory);
            CheckMultiFontEditor(window, directory);
            CheckPartialBatch(window);
            CheckLibrarySplitters(window, directory);
            CheckEmptyFontProject(window, directory);
            CheckBuiltinFonts(window, directory);
        }
        finally { window.Hide(); }

        T Control<T>(string name) where T : FrameworkElement => (T)window.FindName(name);

        void Press(UIElement source, Key key) =>
            source.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(window)!, 0, key)
                { RoutedEvent = Keyboard.PreviewKeyDownEvent });

        void Click(string name)
        {
            var button = Control<ButtonBase>(name);
            Check(button.IsEnabled, name + " is enabled");
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }

        void Arrange()
        {
            root.Measure(new Size(1314, 790));
            root.Arrange(new Rect(0, 0, 1314, 790));
            root.UpdateLayout();
        }
    }

    private static void CheckHelp(MainWindow window, string directory)
    {
        var bar = (Menu)window.FindName("MenuBar");
        CheckCaption(window);
        Check(bar.Items.OfType<MenuItem>().Select(item => item.Header).SequenceEqual(new[] { "文件", "编辑", "导出", "设置", "帮助" }),
            "Title bar menu order");
        var exportMenu = (MenuItem)window.FindName("ExportMenu");
        Check(exportMenu.Items.Count == 1 && exportMenu.Items[0] is MenuItem
            { Header: "导出全部 Cocos 字体" } item && item.InputGestureText == EditorChrome.Export.Keys, "Export menu label and shortcut");
        var editMenu = (MenuItem)window.FindName("EditMenu");
        var editActions = editMenu.Items.OfType<MenuItem>().ToArray();
        Check(editActions.Take(2).Select(item => item.Header).SequenceEqual(new[] { "撤销", "重做" }) &&
            editActions.Skip(2).Select(item => item.Command).SequenceEqual(new[]
                { ApplicationCommands.Cut, ApplicationCommands.Copy, ApplicationCommands.Paste, ApplicationCommands.SelectAll }),
            "Edit menu exposes project history and text commands");
        CheckFileMenu(window, directory, "dark");
        window.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(window)!, 0, Key.F1)
            { RoutedEvent = Keyboard.PreviewKeyDownEvent });
        var help = window.OwnedWindows.OfType<Window>().Single(candidate => candidate.Title == "帮助");
        try
        {
            ChooseMenuItem(window, "HelpMenu", 0);
            Check(window.OwnedWindows.OfType<Window>().Count(candidate => candidate.Title == "帮助") == 1 &&
                help.Icon == window.Icon, "F1 and the toolbar reuse the help window");
            help.UpdateLayout();
            var sections = FindVisual<ListBox>(help)!;
            Check(sections.SelectedIndex == 0, "Help opens on shortcuts");
            Capture(help, Path.Combine(directory, "help-dark.png"));
            ChooseMenuItem(window, "HelpMenu", 1);
            Check(sections.SelectedIndex == 1, "Quick Start opens in the same help window");
            ChooseMenuItem(window, "HelpMenu", 2);
            Check(sections.SelectedIndex == 2, "About opens in the same help window");
            help.UpdateLayout();
            Check(FindVisual<TextBlock>(help, text => text.Text == $"版本 {EditorChrome.Version}") is not null,
                "About shows the build version");
        }
        finally { help.Close(); }
    }

    private static void CheckFileMenu(MainWindow window, string directory, string theme)
    {
        var menu = (MenuItem)window.FindName("FileMenu");
        menu.ApplyTemplate();
        var popup = (Popup)menu.Template.FindName("PART_Popup", menu);
        // The offscreen window cannot enter WPF menu mode and acquire mouse capture.
        popup.SetCurrentValue(Popup.IsOpenProperty, true);
        try
        {
            Check(menu.Items.Count == 4 &&
                ((MenuItem)menu.Items[2]).InputGestureText == EditorChrome.Save.Keys, "File menu and shortcut labels");
            window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            Check(popup.IsOpen, "File submenu opens its themed popup");
            var content = (FrameworkElement)popup.Child;
            var item = (MenuItem)menu.Items[1];
            var point = item.TransformToAncestor(content).Transform(new Point(3, item.ActualHeight / 2));
            var expected = ColorOf((Brush)item.FindResource(item.IsHighlighted ? "SelectedBrush" : "PanelBrush"));
            foreach (var dpi in new[] { 96, 120 })
            {
                var bitmap = Capture(content, Path.Combine(directory, $"file-menu-{theme}-{dpi}.png"), dpi);
                var pixel = Pixel(bitmap, (int)(point.X * dpi / 96), (int)(point.Y * dpi / 96));
                Check(Color.FromArgb(pixel[3], pixel[2], pixel[1], pixel[0]) == expected, $"File menu at {dpi} DPI uses the row background");
            }
        }
        finally { popup.SetCurrentValue(Popup.IsOpenProperty, false); }
    }

    private static void ChooseMenuItem(MainWindow window, string name, int index) =>
        ((MenuItem)((MenuItem)window.FindName(name)).Items[index]).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

    private static void CheckAppearance(MainWindow window, CropSurface surface, Glyph[] glyphs, string directory)
    {
        var app = (App)Application.Current;
        Check(app.Appearance.Current == Theme.Dark, "Dark theme on first launch");
        var dialog = new BatchBindingWindow(window, glyphs) { ShowActivated = false };
        dialog.Show();
        try
        {
            window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            var darkChecker = SampleChecker();
            Capture(window, Path.Combine(directory, "editor-dark-125.png"), 120);
            Capture(dialog, Path.Combine(directory, "binding-dark.png"));

            var verify = window.Dispatcher.InvokeAsync(() =>
            {
                var settings = app.Windows.OfType<SettingsWindow>().Single();
                try
                {
                    var selector = FindVisual<ComboBox>(settings)!;
                    Check(selector.SelectedIndex == 0, "Appearance selector shows dark");
                    selector.SelectedIndex = 1;
                    window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                    Check(ColorOf(window.Background) == Color.FromRgb(241, 242, 248) &&
                          ColorOf(dialog.Background) == ColorOf(window.Background), "Open windows switch to light");
                    Check(NativeBackground(window) == ColorOf(window.Background) &&
                          NativeBackground(dialog) == ColorOf(dialog.Background), "Native window and dialog backgrounds follow the light theme");
                    CheckCaption(window);
                    var lightChecker = SampleChecker();
                    Check(darkChecker is "#FF262938" or "#FF343849" &&
                          lightChecker is "#FFE4E6EF" or "#FFFAFAFD", $"Crop checker updates ({darkChecker} → {lightChecker})");

                    var settingsPath = Path.Combine(directory, "appearance", "theme.txt");
                    Check(new Appearance(new ResourceDictionary(), settingsPath).Current == Theme.Light, "New session reads the saved theme");
                    CheckFileMenu(window, directory, "light");
                    ChooseMenuItem(window, "HelpMenu", 0);
                    var help = window.OwnedWindows.OfType<Window>().Single(candidate => candidate.Title == "帮助");
                    help.UpdateLayout();
                    Capture(help, Path.Combine(directory, "help-light-125.png"), 120);
                    Check(ColorOf(help.Background) == Color.FromRgb(241, 242, 248), "Help follows light theme");
                    help.Close();
                    Capture(window, Path.Combine(directory, "editor-light.png"));
                    Capture(window, Path.Combine(directory, "editor-light-125.png"), 120);
                    Capture(dialog, Path.Combine(directory, "binding-light-125.png"), 120);
                    Capture(settings, Path.Combine(directory, "appearance-light-125.png"), 120);

                    selector.SelectedIndex = 0;
                    window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                    Check(SampleChecker() == darkChecker && File.ReadAllText(settingsPath) == "dark", "Switches back to dark and saves it");
                    Check(NativeBackground(window) == ColorOf(window.Background) &&
                          NativeBackground(dialog) == ColorOf(dialog.Background), "Native backgrounds return to dark");
                    var invalidSettings = Path.Combine(directory, "appearance", "invalid.txt");
                    File.WriteAllText(invalidSettings, "invalid");
                    Check(new Appearance(new ResourceDictionary(), invalidSettings).Current == Theme.Dark, "Invalid preference defaults to dark");
                }
                finally { settings.Close(); }
            }, DispatcherPriority.ApplicationIdle);
            ChooseMenuItem(window, "SettingsMenu", 0);
            verify.Task.GetAwaiter().GetResult();
        }
        finally { dialog.Close(); }

        static Color NativeBackground(Window target) =>
            ((System.Windows.Interop.HwndSource)PresentationSource.FromVisual(target)!).CompositionTarget.BackgroundColor;

        string SampleChecker()
        {
            var root = (FrameworkElement)window.Content;
            var sample = surface.TransformToAncestor(root).Transform(surface.ToViewport(new Point(4, 4)));
            var pixel = Pixel(Render(root, 96), (int)sample.X, (int)sample.Y);
            return Color.FromArgb(pixel[3], pixel[2], pixel[1], pixel[0]).ToString();
        }
    }

    private static Color ColorOf(Brush brush) => ((SolidColorBrush)brush).Color;

    private static void CheckCaption(MainWindow window)
    {
        var frame = WindowChrome.GetWindowChrome(window);
        var bar = (Border)window.FindName("TitleBar");
        Check(bar.ActualHeight == frame.CaptionHeight + frame.ResizeBorderThickness.Top &&
            WindowChrome.GetIsHitTestVisibleInChrome((Menu)window.FindName("MenuBar")), "Single interactive title row");
        foreach (var name in new[] { "MinimizeButton", "MaximizeButton", "CloseButton" })
        {
            var button = (Button)window.FindName(name);
            Check(button.IsEnabled && WindowChrome.GetIsHitTestVisibleInChrome(button) &&
                FindVisual<System.Windows.Shapes.Path>(button) is { Data: not null } glyph &&
                ReferenceEquals(glyph.Stroke, window.FindResource("MutedTextBrush")), "Caption glyph uses the current theme");
        }
    }

    private static T? FindVisual<T>(DependencyObject parent, Func<T, bool>? predicate = null) where T : DependencyObject
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            var child = VisualTreeHelper.GetChild(parent, index);
            if (child is T match && (predicate is null || predicate(match)))
                return match;
            if (FindVisual(child, predicate) is { } nested)
                return nested;
        }
        return null;
    }

    private static void Capture(Window window, string filename, double dpi = 96) =>
        Capture((FrameworkElement)window.Content, filename, dpi);

    private static RenderTargetBitmap Capture(FrameworkElement root, string filename, double dpi)
    {
        var bitmap = Render(root, dpi);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(filename);
        encoder.Save(stream);
        return bitmap;
    }

    private static RenderTargetBitmap Render(FrameworkElement root, double dpi)
    {
        root.UpdateLayout();
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(root.ActualWidth * dpi / 96),
            (int)Math.Ceiling(root.ActualHeight * dpi / 96), dpi, dpi, PixelFormats.Pbgra32);
        bitmap.Render(root);
        return bitmap;
    }

    private static byte[] BuildSheet()
    {
        var pixels = new byte[14 * 12 * 4];
        for (var y = 1; y < 11; y++)
        {
            for (var x = 1; x < 12; x++)
            {
                var offset = (y * 14 + x) * 4;
                pixels[offset] = (byte)(30 + x);
                pixels[offset + 1] = (byte)(50 + y);
                pixels[offset + 2] = (byte)(80 + x + y);
                pixels[offset + 3] = 127;
            }
        }
        return Encode(14, 12, pixels, new PngBitmapEncoder());
    }

    private static byte[] Encode(int width, int height, byte[] pixels, BitmapEncoder encoder)
    {
        var bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4);
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }

    private static int Field(string line, string key) => int.Parse(
        line.Split(' ').Single(part => part.StartsWith(key + "=", StringComparison.Ordinal))[(key.Length + 1)..],
        CultureInfo.InvariantCulture);

    private static byte[] Pixel(BitmapSource bitmap, int x, int y)
    {
        var bytes = new byte[4];
        bitmap.CopyPixels(new System.Windows.Int32Rect(x, y, 1, 1), bytes, 4, 0);
        return bytes;
    }

    private static void Check(bool condition, string scenario)
    {
        if (!condition)
            throw new Exception($"Failed: {scenario}");
    }

    private static T Throws<T>(Action action, string scenario) where T : Exception
    {
        try
        {
            action();
        }
        catch (T exception)
        {
            return exception;
        }
        throw new Exception($"No {typeof(T).Name} for {scenario}");
    }
}
