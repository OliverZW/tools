using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ArtFont;

internal static partial class Program
{
    private static void CheckSliceModes(MainWindow owner, string directory)
    {
        var cells = new[] { new Crop(2, 1, 4, 4), new Crop(10, 1, 4, 4), new Crop(18, 1, 4, 4),
            new Crop(2, 7, 4, 4), new Crop(10, 7, 4, 4), new Crop(18, 7, 4, 4) };
        var regular = Sheet(22, 11, cells);
        var regularGuess = GlyphGrid.Estimate(regular, default);
        Check(regularGuess == new GlyphGrid.Suggestion(2, 1, 3, 2, 4, 4, 4, 2, false) &&
              GlyphGrid.ByCount(regular, 2, 1, 3, 2, 4, 2).SequenceEqual(cells), "A regular sheet infers the count, origin and gutters");
        var extraEdge = Sheet(25, 12, cells);
        Check(GlyphGrid.Estimate(extraEdge, default) == regularGuess with { Fixed = true } &&
              GlyphGrid.BySize(extraEdge, 2, 1, 4, 4, 4, 2).SequenceEqual(cells),
            "Fixed dimensions preserve the inferred cells when count mode cannot accommodate trailing padding");
        var horizontal = Sheet(22, 11, cells[..3]);
        var vertical = Sheet(22, 11, [cells[0], cells[3]]);
        Check(GlyphGrid.Estimate(horizontal, default) is { Rows: 1, Columns: 3, Height: 11 } &&
              GlyphGrid.Estimate(vertical, default) is { Rows: 2, Columns: 1, Width: 22 }, "A grid can repeat on a single axis");
        foreach (var fallback in new[] { Sheet(28, 11, [new(1, 1, 2, 4), new(8, 1, 2, 4), new(24, 1, 2, 4)]),
                     Sheet(22, 11, [new(0, 0, 22, 11)]), Sheet(22, 11, []) })
            Check(GlyphGrid.Estimate(fallback, default) == GlyphGrid.FullImage(fallback),
                "Irregular, opaque or empty images fall back to one cell");

        var project = CreateProjectWithFont();
        project.Images.AddRange([regular, extraEdge]);
        owner.SwitchDocument(project, null);
        var images = Ui<ListBox>("ImagesList");
        var generated = Ui<Button>("GenerateGlyphs");
        Check(IsMode("SingleButton") && generated.IsEnabled && Ui<TextBlock>("SingleFeedback").Text.Contains("22 × 11"),
            "A newly selected image defaults to a full-image single crop");
        Ui<TextBox>("SingleX").Text = "2";
        Ui<TextBox>("SingleY").Text = "1";
        Ui<TextBox>("SingleGapX").Text = "3";
        Ui<TextBox>("SingleGapY").Text = "2";
        Check(generated.IsEnabled && Ui<TextBlock>("SingleFeedback").Text.Contains("17 × 8"), "The four margins update the single crop");
        Ui<TextBox>("SingleX").Text = "-1";
        Check(!generated.IsEnabled && Ui<TextBlock>("SingleFeedback").Text.Contains("负数"), "Negative margins disable generation");
        Ui<TextBox>("SingleX").Text = "a";
        Check(!generated.IsEnabled && Ui<TextBlock>("SingleFeedback").Text.Contains("整数"), "A non-integer margin is rejected");
        Ui<TextBox>("SingleX").Text = "19";
        Check(!generated.IsEnabled && Ui<TextBlock>("SingleFeedback").Text.Contains("宽度"), "A crop must have positive width");
        Ui<TextBox>("SingleX").Text = "2";
        Ui<TextBox>("SingleY").Text = "9";
        Check(!generated.IsEnabled && Ui<TextBlock>("SingleFeedback").Text.Contains("高度"), "A crop must have positive height");
        Ui<TextBox>("SingleY").Text = "1";

        WaitForUi(owner, async () =>
        {
            var pending = owner.EnterGridAsync();
            Check(IsMode("GridButton") && !generated.IsEnabled, "Estimation disables the shared action");
            Ui<TextBox>("GridCols").Text = "2";
            await pending;
        });
        Check(IsMode("GridButton") && generated.IsEnabled && Ui<TextBox>("GridCols").Text == "2", "Manual grid input wins over estimation");
        Click("SingleButton");
        Check(IsMode("SingleButton") && Ui<TextBox>("SingleGapY").Text == "2", "Returning to single mode preserves its margins");
        CheckInspectorThemes(owner, directory, "single", "SingleButton", "SmartButton", "GridButton",
            "SingleX", "SingleY", "SingleGapX", "SingleGapY", "GenerateGlyphs");
        Click("GenerateGlyphs");
        Check(project.Fonts[0].Glyphs.Count == 1 && project.Fonts[0].Glyphs[0].Bounds == new Crop(2, 1, 17, 8) &&
              Ui<ListBox>("GlyphsList").SelectedIndex == 0, "The shared action creates and selects the single cropped glyph");
        images.SelectedIndex = 0;
        WaitForUi(owner, owner.EnterGridAsync);
        Check(Ui<TextBox>("GridCols").Text == "2", "Revisiting an original retains manual grid parameters");

        images.SelectedIndex = 1;
        WaitForUi(owner, async () =>
        {
            var pending = owner.EnterGridAsync();
            images.SelectedIndex = 0;
            await pending;
        });
        Check(IsMode("SingleButton") && Ui<TextBlock>("SingleFeedback").Text.Contains("22 × 11") && generated.IsEnabled,
            "Switching images cancels the old estimate and defaults to the new source in single mode");
        images.SelectedIndex = 1;
        WaitForUi(owner, owner.EnterGridAsync);
        Check(IsMode("GridButton") && Ui<ComboBox>("GridMode").SelectedIndex == 1 &&
              Ui<TextBlock>("GridFeedback").Text.Contains("2 行 3 列") && generated.IsEnabled,
            "Reopening a canceled grid estimates again and fills the fixed parameters");

        T Ui<T>(string name) where T : FrameworkElement => (T)owner.FindName(name);
        void Click(string name) => Ui<ButtonBase>(name).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        bool IsMode(string name) => new[] { "SingleButton", "SmartButton", "GridButton" }
            .All(candidate => Ui<RadioButton>(candidate).IsChecked == (candidate == name));

        static SourceImage Sheet(int width, int height, Crop[] marks)
        {
            var pixels = new byte[width * height * 4];
            foreach (var mark in marks)
                for (var y = mark.Y; y < mark.Y + mark.Height; y++)
                    for (var x = mark.X; x < mark.X + mark.Width; x++)
                        pixels[(y * width + x) * 4 + 3] = 255;
            return SourceImage.Read(new ImageEntry(Guid.NewGuid(), "grid.png"), Encode(width, height, pixels, new PngBitmapEncoder()));
        }
    }

    private static void CheckImageSlices(MainWindow owner, string directory)
    {
        var path = Path.Combine(directory, "三行字形.png");
        var (sheet, expected) = BuildDigitSheet();
        File.WriteAllBytes(path, sheet);
        var source = SourceImage.ReadFile(path);
        var detection = ImageSliceOperations.Detect(source);
        Check(detection.HasTransparency && detection.Bounds.SequenceEqual(expected), "Slicing detects and orders all ten digit outlines");

        var testPixels = new byte[6 * 6 * 4];
        Check(ImageSliceOperations.Detect(ReadTestImage()).Bounds.Length == 0, "Transparent image has no automatic crops");
        // The two upper tips, a diagonal bridge and the lower run make one component.
        foreach (var (x, y) in new[] { (1, 0), (3, 0), (2, 1), (1, 2), (2, 2), (3, 2), (5, 5) })
            testPixels[(y * 6 + x) * 4 + 3] = 80;
        Check(ImageSliceOperations.Detect(ReadTestImage()).Bounds.SequenceEqual([new(1, 0, 3, 3), new(5, 5, 1, 1)]),
            "Diagonally touching strokes merge while a separate pixel stays separate");
        Array.Fill(testPixels, (byte)255);
        Check(!ImageSliceOperations.Detect(ReadTestImage()).HasTransparency, "Opaque PNG uses manual slicing");
        Check(!ImageSliceOperations.Detect(ReadTestImage(new JpegBitmapEncoder())).HasTransparency, "JPEG uses manual slicing");

        var folder = Path.Combine(directory, "slices");
        Directory.CreateDirectory(folder);
        var existing = Path.Combine(folder, "三行字形_001.png");
        File.WriteAllText(existing, "original");
        Check(Task.Run(() => ImageSliceOperations.Export(source, detection.Bounds, folder)).GetAwaiter().GetResult() == 10,
            "All detected crops export from a background thread");
        Check(File.ReadAllText(existing) == "original" && Directory.GetFiles(folder).Length == 11,
            "PNG export skips existing names and leaves no temporary files");
        for (var index = 0; index < expected.Length; index++)
        {
            var slice = SourceImage.ReadFile(Path.Combine(folder, $"三行字形_{index + 2:D3}.png"));
            var original = expected[index];
            Check(slice.Width == original.Width && slice.Height == original.Height, "Sliced PNG dimensions");
            var stride = slice.Width * 4;
            var pixels = new byte[stride * slice.Height];
            var croppedPixels = new byte[pixels.Length];
            source.Bitmap.CopyPixels(original.ToPixels(), pixels, stride, 0);
            slice.Bitmap.CopyPixels(croppedPixels, stride, 0);
            Check(croppedPixels.SequenceEqual(pixels) && croppedPixels.Where((_, i) => i % 4 == 3).Contains((byte)85),
                "Sliced PNG preserves original color and semi-transparent outline pixels");
        }
        var exportError = Throws<SliceExportException>(() => ImageSliceOperations.Export(source, [expected[0]], Path.Combine(folder, "missing")),
            "PNG export reports a missing destination");
        Check(exportError.WrittenCount == 0, "Failed PNG export reports no written images");

        var projectPath = Path.Combine(directory, "inspect.artfont");
        var project = CreateProjectWithFont();
        project.Images.AddRange([source, ReadTestImage(new JpegBitmapEncoder())]);
        project.Fonts[0].Glyphs.Add(new Glyph(Guid.NewGuid(), source.Entry.Id, expected[0], '0'));
        ProjectStore.Save(project, projectPath);
        owner.SwitchDocument(ProjectStore.Open(projectPath), projectPath);
        var images = OwnerControl<ListBox>("ImagesList");
        var glyphs = OwnerControl<ListBox>("GlyphsList");
        var heading = OwnerControl<TextBlock>("PropertiesHeading");
        var projectTitle = owner.Title;
        Check(images.SelectedIndex == 0 && glyphs.SelectedIndex == -1 && heading.Text == "原图属性" &&
              OwnerControl<TextBlock>("SourceName").Text == "三行字形.png" && OwnerControl<TextBlock>("SourceSize").Text == "340 × 300 px",
              "Opening a saved project inspects its first original");
        glyphs.SelectedIndex = 0;
        Check(images.SelectedIndex == -1 && heading.Text == "字形属性" && OwnerControl<TextBox>("GlyphCharacter").Text == "0",
              "The glyph selection shows character and crop properties");
        images.SelectedIndex = 0;
        Check(glyphs.SelectedIndex == -1 && heading.Text == "原图属性", "Clicking the same source returns to its properties");

        var slices = OwnerControl<ListBox>("SmartSlices");
        var feedback = OwnerControl<TextBlock>("SmartFeedback");
        var panel = OwnerControl<StackPanel>("SmartPanel");
        var surface = OwnerControl<CropSurface>("Surface");
        var sourceDetails = OwnerControl<DockPanel>("SourceDetails");
        WaitForUi(owner, owner.EnterGridAsync);
        CheckInspectorThemes(owner, directory, "grid", "SourceName", "GridMode", "GridFeedback", "GenerateGlyphs");

        WaitForEditor(() => slices.Items.Count == expected.Length && OwnerControl<Button>("GenerateGlyphs").IsEnabled,
            () => ClickOwner("SmartButton"));
        owner.UpdateLayout();
        Check(sourceDetails.IsAncestorOf(slices) && owner.OwnedWindows.Count == 0 && panel.IsVisible && glyphs.Items.Count == 1 &&
              owner.Title == projectTitle, "Smart slicing prepares the draft in the main window");
        ClickOwner("SingleButton");
        Check(panel.Visibility == Visibility.Collapsed && owner.FindName("CancelSmart") is null &&
              glyphs.Items.Count == 1 && owner.Title == projectTitle, "Switching modes hides the preview and leaves the project clean");
        ClickOwner("SmartButton");
        Check(panel.IsVisible && ReadSmartBounds() == expected[0], "Returning to smart mode restores the existing draft");

        WaitForUi(owner, async () =>
        {
            var pending = owner.DetectSmartAsync();
            images.SelectedIndex = 1;
            await pending;
        });
        Check(images.SelectedIndex == 1 && panel.Visibility == Visibility.Collapsed &&
              slices.Items.Count == 0, "Switching originals discards pending smart results");
        WaitForUi(owner, () => owner.DetectSmartAsync());
        Check(feedback.Text.Contains("没有透明区域") && !OwnerControl<Button>("GenerateGlyphs").IsEnabled,
            "Opaque sources still offer manual and grid slicing");
        images.SelectedIndex = 0;

        var exportEntry = images.ContextMenu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "导出分片…"));
        WaitForEditor(() => slices.Items.Count == expected.Length && OwnerControl<Button>("ExportSmartAll").IsEnabled,
            () => exportEntry.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)));
        Check(owner.OwnedWindows.Count == 0 && ReadSmartBounds() == expected[0],
            "The original-image export entry opens inline slicing and selects the first result");

        slices.SelectedIndex = 1;
        Check(surface.SelectedRegionId == ((MainWindow.SliceRow)slices.Items[1]).Slice.Id && ReadSmartBounds() == expected[1],
            "Selecting a row highlights that crop on the canvas");
        owner.SelectCanvasRegion(((MainWindow.SliceRow)slices.Items[0]).Slice.Id);
        Check(slices.SelectedIndex == 0 && ReadSmartBounds() == expected[0], "Canvas selection updates the list and fields");
        var beforeZoom = surface.Zoom;
        ClickOwner("ZoomInButton");
        Check(surface.Zoom > beforeZoom, "Inline slicing uses the main canvas zoom");
        Field("SmartX").Text = (expected[0].X - 2).ToString();
        Field("SmartWidth").Text = (expected[0].Width + 2).ToString();
        var adjusted = expected[0] with { X = expected[0].X - 2, Width = expected[0].Width + 2 };
        WaitForEditor(() => ((MainWindow.SliceRow)slices.SelectedItem).Slice.Bounds == adjusted);
        Check(ReadSmartBounds() == adjusted, "Valid dimension edits apply automatically at the original pixel scale");

        slices.SelectedIndex = 1;
        ClickOwner("RemoveSmart");
        Check(slices.Items.Count == 9, "A detected crop can be removed from the draft");
        var manual = new Crop(expected[0].X + 1, expected[0].Y + 1, expected[0].Width - 2, expected[0].Height - 2);
        var start = surface.ToImage(surface.ToViewport(new Point(manual.X + 0.25, manual.Y + 0.25)));
        var end = surface.ToImage(surface.ToViewport(new Point(manual.X + manual.Width - 0.25, manual.Y + manual.Height - 0.25)));
        Check(surface.DragBounds(end, start) == manual, "Manual drags resolve to original-image pixels");
        owner.CommitCanvasRegion(manual, null);
        owner.CommitCanvasRegion(manual, null);
        Check(slices.Items.Count == 10 && ReadSmartBounds() == manual && glyphs.Items.Count == 1,
            "Manual nested crops are added once and remain in the draft");
        Check(CropSurface.AdjustBounds(new Crop(10, 12, 30, 25), CropSurface.Edges.Left | CropSurface.Edges.Top, -5, 8, 340, 300)
                == new Crop(5, 20, 35, 17) &&
            CropSurface.AdjustBounds(new Crop(10, 12, 30, 25), CropSurface.Edges.None, -50, 400, 340, 300)
                == new Crop(0, 275, 30, 25), "Shared canvas clamps resizing and moving");

        Field("SmartHeight").Text = "0";
        var boundsError = OwnerControl<TextBlock>("SmartBoundsError");
        WaitForEditor(() => boundsError.Visibility == Visibility.Visible);
        Check(!OwnerControl<Button>("GenerateGlyphs").IsEnabled, "Invalid smart bounds disable generation");
        var selectedFolder = Directory.CreateDirectory(Path.Combine(folder, "selected")).FullName;
        WaitForUi(owner, () => owner.ExportSmartSlicesAsync(selectedOnly: true, selectedFolder));
        Check(Directory.GetFiles(selectedFolder).Length == 0 && ((MainWindow.SliceRow)slices.SelectedItem).Slice.Bounds == manual,
            "Invalid edits leave the last crop intact and block export");
        Field("SmartHeight").Text = (manual.Height + 1).ToString();
        WaitForEditor(() => boundsError.Visibility == Visibility.Collapsed &&
            ((MainWindow.SliceRow)slices.SelectedItem).Slice.Bounds.Height == manual.Height + 1);
        ClickOwner("SingleButton");
        ClickOwner("SmartButton");
        Check(slices.Items.Count == 10 && ReadSmartBounds() == manual with { Height = manual.Height + 1 },
            "Mode changes preserve moved, deleted and manually added draft regions");
        WaitForUi(owner, () => owner.ExportSmartSlicesAsync(selectedOnly: true, selectedFolder));
        var selectedPng = SourceImage.ReadFile(Path.Combine(selectedFolder, "三行字形_001.png"));
        Check(Directory.GetFiles(selectedFolder).Length == 1 && selectedPng.Width == manual.Width && selectedPng.Height == manual.Height + 1,
            "Inline export writes the selected edited PNG");
        using (var canceled = new CancellationTokenSource())
        {
            canceled.Cancel();
            WaitForUi(owner, () => owner.DetectSmartAsync(canceled.Token));
            Check(slices.Items.Count == 10 && ReadSmartBounds().Height == manual.Height + 1 &&
                  feedback.Text.Contains("已取消识别"), "Canceling recognition preserves the existing draft");
        }

        Field("SmartHeight").Text = "0";
        WaitForEditor(() => Equals(OwnerControl<Button>("SmartScan").Content, "智能切图") && ReadSmartBounds() == expected[0],
            () => ClickOwner("SmartScan"));
        Check(boundsError.Visibility == Visibility.Collapsed &&
              slices.Items.Cast<MainWindow.SliceRow>().Select(row => row.Slice.Bounds).SequenceEqual(expected),
            "Recognition resets moved, resized, added, deleted and invalid pending crops");
        var allFolder = Directory.CreateDirectory(Path.Combine(folder, "inline-all")).FullName;
        WaitForUi(owner, () => owner.ExportSmartSlicesAsync(selectedOnly: false, allFolder));
        Check(Directory.GetFiles(allFolder, "*.png").Length == expected.Length && owner.Title == projectTitle,
            "Inline export writes all ten PNGs without editing the font document");

        ClickOwner("FitButton");
        var minimumListHeight = slices.ActualHeight;
        var minDpiControls = new[] { "SingleButton", "SmartButton", "GridButton", "SmartSlices", "GenerateGlyphs" };
        CheckInspectorThemes(owner, directory, "source-minimum", minDpiControls, minimumSize: true);
        var scroll = OwnerControl<ScrollViewer>("SourceScroll");
        scroll.ScrollToBottom();
        owner.UpdateLayout();
        var exportAll = OwnerControl<Button>("ExportSmartAll");
        var bottom = exportAll.TranslatePoint(new Point(0, exportAll.ActualHeight), scroll).Y;
        Check(bottom <= scroll.ActualHeight + 1, "Scrolling the minimum-height inspector reveals the smart actions");
        CheckInspectorThemes(owner, directory, "source", "SourceName", "SourceSize", "SingleButton", "SmartButton",
            "GridButton", "SmartSlices", "SmartWidth", "SmartScan", "RemoveSmart", "ExportSmartSelected", "ExportSmartAll", "GenerateGlyphs");
        var minimumHeight = owner.Height;
        owner.Height = 860;
        owner.UpdateLayout();
        Check(minimumListHeight > 122 && slices.ActualHeight > minimumListHeight, "The taller smart list grows with the window");
        owner.Height = minimumHeight;
        ClickOwner("GenerateGlyphs");
        Check(glyphs.Items.Count == 10 && glyphs.SelectedIndex == 1 && heading.Text == "字形属性" &&
              panel.Visibility == Visibility.Collapsed, "Generating selects the first new glyph and skips the existing crop");
        for (var index = 0; index < expected.Length; index++)
        {
            glyphs.SelectedIndex = index;
            Check(new Crop(Number("CropX"), Number("CropY"), Number("CropW"), Number("CropH")) == expected[index],
                "Smart-generated glyphs follow reading order");
        }
        glyphs.SelectedIndex = 0;
        Check(Field("GlyphCharacter").Text == "0", "The original glyph's character binding is preserved");
        CheckInspectorThemes(owner, directory, "glyph", "GlyphCharacter", "CropW", "CropH", "OffsetX", "Advance");
        images.SelectedIndex = 0;
        WaitForUi(owner, () => owner.DetectSmartAsync());
        ClickOwner("GenerateGlyphs");
        Check(glyphs.Items.Count == 10 && OwnerControl<TextBlock>("ProjectTitle").Text.EndsWith('*') &&
              heading.Text == "原图属性", "Reapplying the preview adds no duplicate glyphs");
        ClickOwner("SingleButton");
        owner.CommitCanvasRegion(new Crop(1, 2, 5, 6), null);
        Check(glyphs.Items.Count == 11 && heading.Text == "字形属性" && Number("CropW") == 5 && Number("CropH") == 6 &&
              panel.Visibility == Visibility.Collapsed, "Manual cropping still creates a glyph with no preview open");

        const int denseSide = 514;
        var densePixels = new byte[denseSide * denseSide * 4];
        for (var y = 0; y < denseSide; y += 2)
        for (var x = 0; x < denseSide; x += 2)
            densePixels[(y * denseSide + x) * 4 + 3] = 255;
        var denseProject = CreateProjectWithFont();
        denseProject.Images.Add(SourceImage.Read(new ImageEntry(Guid.NewGuid(), "dense.png"),
            Encode(denseSide, denseSide, densePixels, new PngBitmapEncoder())));
        owner.SwitchDocument(denseProject, null);
        WaitForUi(owner, () => owner.DetectSmartAsync());
        owner.CommitCanvasRegion(manual, null);
        WaitForUi(owner, () => owner.DetectSmartAsync());
        Check(slices.Items.Count == 1 && ReadSmartBounds() == manual && feedback.Text.Contains("智能切分失败"),
            "Failed recognition keeps established manual crops");
        Console.WriteLine("PASS: inline slice selection, auto-applied dimensions, reset, PNG export, and theme renders.");

        SourceImage ReadTestImage(BitmapEncoder? encoder = null) => SourceImage.Read(new ImageEntry(Guid.NewGuid(), "small.png"),
            Encode(6, 6, testPixels, encoder ?? new PngBitmapEncoder()));

        T OwnerControl<T>(string name) where T : FrameworkElement => (T)owner.FindName(name);
        TextBox Field(string name) => OwnerControl<TextBox>(name);
        int Number(string name) => int.Parse(Field(name).Text);
        Crop ReadSmartBounds() => new(Number("SmartX"), Number("SmartY"), Number("SmartWidth"), Number("SmartHeight"));
        void ClickOwner(string name)
        {
            var button = OwnerControl<ButtonBase>(name);
            Check(button.IsEnabled, $"{name} is enabled");
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }

        void WaitForEditor(Func<bool> ready, Action? start = null) => WaitForUi(owner, async () =>
        {
            start?.Invoke();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(4));
            while (!ready())
                await Task.Delay(15, timeout.Token);
        });
    }

    private static void WaitForUi(Window window, Func<Task> operation)
    {
        var task = window.Dispatcher.InvokeAsync(operation).Task.Unwrap();
        var frame = new DispatcherFrame();
        _ = task.ContinueWith(_ => window.Dispatcher.BeginInvoke(() => frame.Continue = false), TaskScheduler.Default);
        Dispatcher.PushFrame(frame);
        task.GetAwaiter().GetResult();
    }

    private static void CheckInspectorThemes(MainWindow window, string directory, string inspector, params string[] names) =>
        CheckInspectorThemes(window, directory, inspector, names, minimumSize: false);

    private static void CheckInspectorThemes(MainWindow window, string directory, string inspector, string[] names, bool minimumSize)
    {
        var app = (App)Application.Current;
        var previousHeight = window.Height;
        try
        {
            window.Height = minimumSize ? window.MinHeight : Math.Max(previousHeight, 820);
            if (window.FindName("SourceScroll") is ScrollViewer details)
                details.ScrollToTop();
            window.UpdateLayout();
            foreach (var theme in new[] { Theme.Dark, Theme.Light })
            {
                Check(app.Appearance.Select(theme), "Inspector theme changes");
                window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                var name = $"inspector-{inspector}-{theme.ToString().ToLowerInvariant()}";
                CaptureAtDpi(window, directory, name, 96, names);
                CaptureAtDpi(window, directory, name, 120, names);
            }
        }
        finally
        {
            app.Appearance.Select(Theme.Dark);
            window.Height = previousHeight;
            window.UpdateLayout();
        }
    }

    private static void CaptureAtDpi(Window window, string directory, string filename, int dpi, IReadOnlyList<string> controlNames)
    {
        var root = (FrameworkElement)window.Content;
        var sourceScroll = (ScrollViewer)window.FindName("SourceScroll");
        var size = new Size(root.ActualWidth, root.ActualHeight);
        var nativeDpi = VisualTreeHelper.GetDpi(root);
        var font = root.GetValue(TextElement.FontFamilyProperty);
        var fontSize = root.GetValue(TextElement.FontSizeProperty);
        var foreground = root.GetValue(TextElement.ForegroundProperty);
        foreach (var name in controlNames)
            Check(((FrameworkElement)window.FindName(name)).IsVisible, $"{name} is visible before DPI rendering");
        window.Content = null;
        window.UpdateLayout();
        try
        {
            var scale = dpi / 96.0;
            VisualTreeHelper.SetRootDpi(root, new DpiScale(scale, scale));
            root.SetValue(TextElement.FontFamilyProperty, font);
            root.SetValue(TextElement.FontSizeProperty, fontSize);
            root.SetValue(TextElement.ForegroundProperty, foreground);
            root.Measure(size);
            root.Arrange(new Rect(size));
            root.UpdateLayout();
            Check(VisualTreeHelper.GetDpi(root).PixelsPerInchX == dpi, "Layout uses requested DPI");
            foreach (var name in controlNames)
            {
                var item = (FrameworkElement)window.FindName(name);
                var bounds = item.TransformToAncestor(root).TransformBounds(new Rect(item.RenderSize));
                Check(bounds.Width > 0 && bounds.Height > 0 && new Rect(root.RenderSize).Contains(bounds), $"{name} fits at {dpi} DPI");
                if (filename.StartsWith("inspector-source-", StringComparison.Ordinal) &&
                    !filename.StartsWith("inspector-source-minimum-", StringComparison.Ordinal) && sourceScroll.IsAncestorOf(item))
                {
                    var inScroll = item.TranslatePoint(new Point(), sourceScroll).Y;
                    Check(inScroll >= -1 && inScroll + item.ActualHeight <= sourceScroll.ViewportHeight + 1,
                        $"{name} is fully visible in the smart inspector at {dpi} DPI");
                }
            }
            Capture(root, Path.Combine(directory, $"{filename}-{scale * 100:0}.png"), dpi);
        }
        finally
        {
            VisualTreeHelper.SetRootDpi(root, nativeDpi);
            root.ClearValue(TextElement.FontFamilyProperty);
            root.ClearValue(TextElement.FontSizeProperty);
            root.ClearValue(TextElement.ForegroundProperty);
            window.Content = root;
            window.UpdateLayout();
        }
    }

    private static (byte[] Image, Crop[] Bounds) BuildDigitSheet()
    {
        var digits = new[]
        {
            "01110 11011 11011 11011 11011 11011 01110", // 0
            "11110 00011 00011 01110 00011 00011 11110", // 3
            "01110 11000 11000 11110 11011 11011 01110", // 6
            "01110 11011 11011 01110 11011 11011 01110", // 8
            "01110 11011 11011 01111 00011 00011 01110", // 9
            "01110 11011 00011 00110 01100 11000 11111", // 2
            "00110 01110 00110 00110 00110 00110 11111", // 1
            "11111 11000 11000 11110 00011 11011 01110", // 5
            "00011 00111 01111 11011 11111 00011 00011", // 4
            "11111 00011 00110 00110 01100 01100 01100", // 7
        };
        int[] left = [20, 105, 190, 20, 105, 190, 275, 20, 105, 190];
        int[] top = [22, 18, 24, 118, 113, 121, 116, 215, 219, 211];
        const int width = 340;
        const int height = 300;
        const int unit = 8;
        var pixels = new byte[width * height * 4];
        var bounds = new Crop[digits.Length];
        for (var digit = 0; digit < digits.Length; digit++)
        {
            var rows = digits[digit].Split(' ');
            for (var row = 0; row < 7; row++)
            for (var column = 0; column < 5; column++)
            {
                if (rows[row][column] == '0')
                    continue;
                for (var y = -1; y <= unit; y++)
                for (var x = -1; x <= unit; x++)
                {
                    var offset = ((top[digit] + row * unit + y) * width + left[digit] + column * unit + x) * 4;
                    var outline = x < 0 || x == unit || y < 0 || y == unit;
                    if (outline && pixels[offset + 3] == 255)
                        continue;
                    pixels[offset] = outline ? (byte)140 : (byte)250;
                    pixels[offset + 1] = outline ? (byte)100 : (byte)245;
                    pixels[offset + 2] = outline ? (byte)80 : (byte)237;
                    pixels[offset + 3] = outline ? (byte)85 : (byte)255;
                }
            }
            bounds[digit] = new Crop(left[digit] - 1, top[digit] - 1, 5 * unit + 2, 7 * unit + 2);
        }
        return (Encode(width, height, pixels, new PngBitmapEncoder()), bounds);
    }
}
