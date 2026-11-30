using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shell;
using System.Windows.Threading;

namespace AtlasEditor;

public partial class MainWindow
{
    internal async Task VerifyWorkflowAsync(string directory)
    {
        var workflow = Path.Combine(directory, "workflow");
        Directory.CreateDirectory(workflow);
        var appearance = ((App)Application.Current).Appearance;
        Verify(appearance.Current == Theme.Dark, "first launch defaults to dark");
        VerifyCanvasSampling();
        Verify(FolderList.Items.Count == 0 && !_exportItem.IsEnabled && !PackButton.IsEnabled &&
            NoAtlasProperties.Visibility == Visibility.Visible && SpritePropertiesPane.Visibility == Visibility.Collapsed,
            "startup has no atlas and cannot pack or export");
        await CapturePreviewAsync(this, Path.Combine(workflow, "empty.png"));
        await VerifyBusyListBackgroundAsync(workflow, "dark");
        VerifyCaption();
        var maximize = (RoutedCommand)MaximizeButton.Command;
        Verify(maximize.CanExecute(null, this), "maximize command is available");
        maximize.Execute(null, this);
        await CapturePreviewAsync(this, Path.Combine(workflow, "maximized-dark.png"), 120);
        Verify(WindowState == WindowState.Maximized && MaximizeButton.Command == SystemCommands.RestoreWindowCommand &&
            ((FrameworkElement)Content).Margin.Top > 0, "maximize restores the resize inset and uses the restore button");
        VerifyCaption();
        SystemCommands.RestoreWindowCommand.Execute(null, this);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Verify(WindowState == WindowState.Normal && ((FrameworkElement)Content).Margin == default, "caption restores the window");
        VerifyLibrarySplitter(directory);
        var paths = CreatePreviewImages(workflow);
        await VerifyEmptyLibraryAsync(workflow, paths);
        Verify(_project.Sprites.Length == paths.Length && SpriteList.Items.Count == paths.Length &&
            _project.Sprites.All(sprite => sprite.Trim == TrimMode.None), "first import retains original image dimensions");
        await VerifySpriteCommandsAsync();
        await VerifyHelpAsync(workflow, "dark");
        await PackAsync();
        Verify(_pages.Length == 1 && Packing.Validate(_project).Length == 0 && _exportItem.IsEnabled, "editor packing");
        Verify((long)_pages[0].Width * _pages[0].Height < 1024L * 256, "automatic packing selects a tighter texture");
        SpriteList.SelectedIndex = 0;
        Verify(Selected is not null && OriginalImage.Source is not null && TrimmedImage.Source is not null, "editor selection previews");

        var packed = _project;
        _undoItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Verify(_project.Sprites.All(sprite => sprite.Position is null), "editor undo");
        _redoItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Verify(_project == packed, "editor redo");

        var projectFolder = Path.Combine(workflow, "nested", "projects");
        Directory.CreateDirectory(projectFolder);
        var save = Path.Combine(projectFolder, "editor.atlasproj");
        var output = Path.Combine(workflow, $"export-{Guid.NewGuid():N}");
        SetExportDirectoryForVerification(output);
        Verify(await SaveAsync(false, save) && File.Exists(save) && !Dirty, "editor project save");
        await ExportAsync();
        Verify(CocosAtlas.Read(Path.Combine(output, "atlas_001.plist"), default).Sprites.Length == paths.Length, "editor Cocos export");
        await OpenPathAsync(save);
        SpriteList.SelectedIndex = 0;
        Verify(_project.Sprites.Length == paths.Length && _pages.Length == 1 && _project.Sprites[0].Id == packed.Sprites[0].Id,
            "editor opens its saved project");
        Verify(ProjectTitle.Text == "editor" && Equals(ProjectTitle.ToolTip, "editor") && Title == "editor · 图集编辑器",
            "saved project displays only the short name");
        var reopened = _project;
        await DropFilesAsync([paths[0]], _activeFolderId);
        Verify(_project == reopened && !Dirty && _undo.Count == 0 && ImportNotice.Visibility == Visibility.Visible &&
            ImportNoticeText.Text.Contains("已跳过 1 张重复图片"), "duplicate drop shows a visible notice and preserves the project");
        await VerifyFoldersAsync(workflow, paths[0]);
        await CapturePreviewAsync(this, Path.Combine(workflow, "preview.png"));

        Width = MinWidth;
        Height = MinHeight;
        await CapturePreviewAsync(this, Path.Combine(workflow, "compact-settings.png"));

        var sheet = CocosAtlas.Render(_pages[0], _project.Settings.Extrude, default);
        var slicer = new SliceWindow(sheet, "sample")
        {
            Owner = this, ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual,
            Left = Left, Top = Top
        };
        slicer.Show();
        var sliceSurface = FindVisual<SliceSurface>(slicer)!;
        using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3)))
            while (!sliceSurface.IsEnabled)
                await Task.Delay(15, timeout.Token);
        Verify(slicer.Regions.Count > 0 && slicer.Regions.All(area => area.Fits(sheet.PixelWidth, sheet.PixelHeight)),
            "opening the slicer automatically detects valid regions");
        Verify(slicer.PreviewList.Items.Count == slicer.Regions.Count && slicer.ExportAllButton.IsEnabled &&
            !slicer.ExportSelectedButton.IsEnabled, "slicer shows a preview for each region and requires a selection for selected export");
        var detected = slicer.Regions.ToArray();
        sliceSurface.SetRegions([]);
        Verify(slicer.PreviewEmpty.Visibility == Visibility.Visible && !slicer.ExportAllButton.IsEnabled &&
            !slicer.ExportSelectedButton.IsEnabled, "an empty sheet shows the manual slicing hint and disables both export actions");
        sliceSurface.SetRegions(detected);
        slicer.PreviewList.SelectedIndex = 0;
        Verify(slicer.ExportSelectedButton.IsEnabled && slicer.PreviewList.SelectedItem is SlicePreview { Name: "sample_001" },
            "selecting a preview enables selected export");
        if (slicer.PreviewList.Items.Count > 1)
        {
            slicer.PreviewList.SelectedItems.Add(slicer.PreviewList.Items[1]);
            Verify(slicer.PreviewList.SelectedItems.Count == 2 && slicer.ExportSelectedButton.IsEnabled,
                "slicer keeps multiple selected previews");
            slicer.PreviewList.SelectedItems.Remove(slicer.PreviewList.Items[1]);
        }
        slicer.PrefixBox.Text = "frame";
        Verify(slicer.PreviewList.SelectedItem is SlicePreview { Name: "frame_001" }, "changing the prefix renames selected previews");
        slicer.PrefixBox.Text = "sample";
        await CapturePreviewAsync(slicer, Path.Combine(workflow, "slicer.png"));
        await VerifyAppearanceAsync(slicer, directory, workflow);
        slicer.Close();
        await VerifyDefaultsAsync(directory, workflow);
        await VerifyExportRulesAsync(workflow);
        await VerifyIncrementalViewAsync(workflow);
        File.WriteAllText(Path.Combine(directory, "editor-workflow-passed.txt"),
            "Published editor import defaults, atlas folders, packing, save, export, sprite commands, help and themes passed.");
        _allowClose = true;
    }

    private void VerifyLibrarySplitter(string directory)
    {
        UpdateLayout();
        var initial = FolderPaneRow.ActualHeight;
        LibrarySplitter.RaiseEvent(new DragStartedEventArgs(0, 0) { RoutedEvent = Thumb.DragStartedEvent });
        LibrarySplitter.RaiseEvent(new DragDeltaEventArgs(0, 40) { RoutedEvent = Thumb.DragDeltaEvent });
        LibrarySplitter.RaiseEvent(new DragCompletedEventArgs(0, 40, false) { RoutedEvent = Thumb.DragCompletedEvent });
        UpdateLayout();
        var ratio = FolderPaneRow.ActualHeight / (FolderPaneRow.ActualHeight + SpritePaneRow.ActualHeight);
        var preferences = new AtlasPreferences(Path.Combine(directory, "preferences", "defaults.json"));
        Verify(FolderPaneRow.ActualHeight > initial && Math.Abs(preferences.LibraryFolderRatio - ratio) < 0.01 &&
            FolderPaneRow.ActualHeight >= FolderPaneRow.MinHeight && SpritePaneRow.ActualHeight >= SpritePaneRow.MinHeight,
            "vertical splitter resizes both panes and persists their ratio");
        var reopened = new MainWindow(null);
        try { Verify(Math.Abs(reopened.FolderPaneRow.Height.Value - preferences.LibraryFolderRatio) < 0.001,
            "a new window restores the saved split"); }
        finally { reopened._allowClose = true; reopened.Close(); }
    }

    private async Task VerifyEmptyLibraryAsync(string workflow, string[] images)
    {
        var empty = Directory.CreateDirectory(Path.Combine(workflow, "empty-source"));
        await ImportAsync([empty.FullName]);
        Verify(FolderList.Items.Count == 0 && _undo.Count == 0, "empty import does not create an atlas or history");
        var failure = AnswerNoticeAsync("图集编辑器", "确定");
        await ImportAsync([Path.Combine(workflow, "unsupported.gif")]);
        await failure;
        Verify(FolderList.Items.Count == 0 && _undo.Count == 0, "failed import leaves the empty project alone");
        var canceled = ImportAsync(images);
        Cancel_Click(this, new RoutedEventArgs());
        await canceled;
        Verify(FolderList.Items.Count == 0 && _undo.Count == 0 && StatusLine.Text == "操作已取消",
            "canceling a first import leaves the empty project alone");
        var save = Path.Combine(workflow, "empty.atlasproj");
        Verify(await SaveAsync(false, save), "save an empty project");
        await OpenPathAsync(save);
        Verify(FolderList.Items.Count == 0 && !Dirty, "opening an empty project preserves the empty library");

        await DropFilesAsync(images, null);
        Verify(_library.Folders.Length == 1 && _project.Name == "atlas" && _undo.Count == 1,
            "successful first drop creates and fills one atlas in one history entry");
        Undo_Click(this, new RoutedEventArgs());
        Verify(ActiveFolder is null && !Dirty, "undoing the first drop removes the automatically created folder");
        Redo_Click(this, new RoutedEventArgs());
        var confirmation = AnswerNoticeAsync("删除图集文件夹", "删除");
        Press(FolderList, Key.Delete);
        await confirmation;
        Verify(ActiveFolder is null && !_exportItem.IsEnabled, "the last folder can be deleted with confirmation");
        Undo_Click(this, new RoutedEventArgs());
        Verify(_project.Sprites.Length == images.Length && FolderList.Items.Count == 1, "undo restores the last folder");
    }

    private Task AnswerNoticeAsync(string title, string button) => Dispatcher.InvokeAsync(async () =>
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        NoticeWindow? window;
        while ((window = OwnedWindows.OfType<NoticeWindow>().FirstOrDefault(item => item.Title == title)) is null)
            await Task.Delay(15, timeout.Token);
        var form = (StackPanel)((Border)window.Content).Child;
        var buttons = form.Children.OfType<StackPanel>().Single().Children.OfType<Button>();
        var choice = buttons.Single(item => Equals(item.Content, button));
        if (choice.IsCancel)
            window.Close();
        else
            choice.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }, DispatcherPriority.ApplicationIdle).Task.Unwrap();

    private void Press(UIElement source, Key key) => source.RaiseEvent(
        new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(this)!, 0, key)
        { RoutedEvent = Keyboard.PreviewKeyDownEvent });

    private static void VerifyCanvasSampling()
    {
        const int size = 16;
        var pixels = new byte[size * size * 4];
        for (var y = 0; y < size; y++)
        for (var x = 0; x < size; x++)
        {
            var offset = (y * size + x) * 4;
            var shade = x % 2 == 0 ? (byte)0 : (byte)255;
            pixels[offset] = pixels[offset + 1] = pixels[offset + 2] = shade;
            pixels[offset + 3] = 255;
        }
        var sprite = Pixels.Create("stripes", Pixels.Bitmap(size, size, pixels)) with { Position = new Placement(1, 0, 0) };
        var page = new AtlasPage(1, size, size, [sprite]);
        foreach (var dpi in new[] { 96, 120 })
        {
            var scale = dpi / 96.0;
            var canvas = new AtlasCanvas { ShowBounds = false };
            VisualTreeHelper.SetRootDpi(canvas, new DpiScale(scale, scale));
            var bounds = new Size(240, 180);
            canvas.Measure(bounds);
            canvas.Arrange(new Rect(bounds));
            canvas.SetPage(page, [], [], true);
            canvas.UpdateLayout();
            var fit = RenderPreview(canvas, dpi);
            // The artwork is centered in the viewport below and to the right of the rulers.
            var cx = (int)Math.Round((bounds.Width + 26) / 2 * scale);
            var cy = (int)Math.Round((bounds.Height + 26) / 2 * scale);
            var fittedShades = Enumerable.Range(cx - 20, 40).Select(x => ReadPixel(fit, x, cy).R).ToArray();
            Verify(fittedShades.Min() < 35 && fittedShades.Max() > 220 && fittedShades.Any(shade => shade is > 35 and < 220),
                $"fitted canvas smooths bitmap scaling at {dpi} DPI (samples: {string.Join(",", fittedShades)})");

            canvas.ActualPixels();
            canvas.UpdateLayout();
            var actual = RenderPreview(canvas, dpi);
            var shades = Enumerable.Range(cx - 7, 14).Select(x => ReadPixel(actual, x, cy).R).ToArray();
            Verify(shades.All(shade => shade is 0 or 255) && shades.Zip(shades.Skip(1)).All(pair => pair.First != pair.Second),
                $"actual pixels renders a single display pixel per source pixel at {dpi} DPI (samples: {string.Join(",", shades)})");

            canvas.ZoomBy(0.25);
            canvas.UpdateLayout();
            var reduced = RenderPreview(canvas, dpi);
            Verify(ReadPixel(reduced, cx, cy).R is > 95 and < 160 &&
                RenderOptions.GetBitmapScalingMode(canvas) == BitmapScalingMode.HighQuality,
                $"reduced canvas filters detail at {dpi} DPI");
        }
    }

    private async Task VerifyFoldersAsync(string directory, string image)
    {
        var first = _project;
        var firstId = _activeFolderId;
        var enterFolderName = Dispatcher.InvokeAsync(() =>
        {
            var prompt = OwnedWindows.OfType<Window>().Single(window => window.Title == "新建图集文件夹");
            FindVisual<TextBox>(prompt)!.Text = "icons";
            var form = (StackPanel)((Border)prompt.Content).Child;
            var confirm = form.Children.OfType<StackPanel>().Single().Children.OfType<Button>().Single(button => button.IsDefault);
            confirm.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }, DispatcherPriority.ApplicationIdle);
        NewFolderButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await enterFolderName.Task;
        var secondId = _activeFolderId;
        Verify(secondId != firstId && _project is { Name: "icons", Sprites.Length: 0 } && FolderList.Items.Count == 2 &&
            SpriteList.Items.Count == 0 && DisplayedPages.Length == 0, "new atlas folder is selected and starts empty");
        AtlasNameBox.Select(0, 0);
        Press(FolderList, Key.F2);
        Verify(AtlasNameBox.Text == "icons" && AtlasNameBox.SelectedText == "icons" &&
            OwnedWindows.OfType<PromptWindow>().All(window => !window.IsVisible),
            "folder F2 selects the atlas prefix directly in the properties panel");
        AtlasNameBox.Text = "renamed_icons";
        Press(AtlasNameBox, Key.Enter);
        Verify(_project.Name == "renamed_icons" && ((FolderRow)FolderList.SelectedItem).Name == "renamed_icons",
            "editing the selected prefix renames the folder");
        Undo_Click(this, new RoutedEventArgs());

        FolderList.SelectedValue = firstId;
        Verify(_project == first && DisplayedPages.Length == 1 && ImportNotice.Visibility == Visibility.Collapsed,
            "choosing the first folder switches the list and preview to its saved layout");
        await DropFilesAsync([image], secondId);
        Verify(_activeFolderId == secondId && _project.Sprites.Length == 1 && ImportNotice.Visibility == Visibility.Collapsed,
            "drop goes to the target folder and allows an image used by another atlas");
        await WaitForPreviewAsync();
        Verify(_pages.Length == 0 && _project.Sprites[0].Position is null && DisplayedPages is [{ Sprites.Length: 1 }] && FitButton.IsEnabled,
            "unpacked folder renders an automatic preview without mutating stored placements");
        FolderList.SelectedValue = firstId;
        FolderList.SelectedValue = secondId;
        Verify(DisplayedPages is [{ Sprites.Length: 1 }] && SpriteList.Items.Count == 1,
            "reselecting a folder immediately restores its own preview");
        await DropFilesAsync([image], secondId);
        Verify(_project.Sprites.Length == 1 && ImportNotice.Visibility == Visibility.Visible,
            "a duplicate in the destination is skipped and shown above the preview");
        await CapturePreviewAsync(this, Path.Combine(directory, "folders-and-notice.png"));
        await CapturePreviewAsync(this, Path.Combine(directory, "folders-and-notice-125.png"), 120);

        FolderList.SelectedValue = firstId;
        SpriteList.SelectedIndex = 0;
        var beforeMove = _library;
        var moved = Selected!;
        MoveSelectedToFolder(secondId);
        Verify(_project.Sprites.Length == first.Sprites.Length - 1 &&
            _library.Folders.Single(folder => folder.Id == secondId).Atlas.Sprites.Last() is { Position: null } next && next.Id == moved.Id,
            "moving a sprite transfers it and lets the destination determine its placement");
        Undo_Click(this, new RoutedEventArgs());
        Verify(_library == beforeMove, "undo restores both atlas folders in one step");

        FolderList.SelectedValue = secondId;
        var output = Path.Combine(directory, "second-atlas");
        SetExportDirectoryForVerification(output);
        SelectContextRow(FolderList, FolderList.Items[0]);
        SelectContextRow(FolderList, FolderList.Items[1]);
        MaxWidthBox.Text = "512";
        MaxHeightBox.Text = "512";
        var export = FolderList.ContextMenu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "导出当前图集"));
        export.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        using (var wait = new CancellationTokenSource(TimeSpan.FromSeconds(10)))
            while (_operation is not null)
                await Task.Delay(20, wait.Token);
        Verify(Directory.GetFiles(output).Length == 2 &&
            CocosAtlas.Read(Path.Combine(output, "icons_001.plist"), default).Sprites.Length == 1,
            "exports the selected atlas under its own folder name");
        var save = Path.Combine(directory, "library.atlasproj");
        Verify(await SaveAsync(true, save) && !Dirty, "save a multi-atlas project");
        await OpenPathAsync(save);
        Verify(_activeFolderId == firstId && _project.Name == first.Name && _project.Sprites.Length == first.Sprites.Length &&
            _project.Sprites[0].Position == first.Sprites[0].Position && _project.Settings == first.Settings,
            "opening the saved library restores the original atlas and placement");
        FolderList.SelectedValue = secondId;
        Verify(_project.Name == "icons" && _project.Settings.MaxWidth == 512 && DisplayedPages is [{ Sprites.Length: 1 }] && !Dirty,
            "reopened folders retain separate settings and switching them leaves the project clean");
        FolderList.SelectedValue = firstId;
        SpriteList.SelectedIndex = 0;
    }

    private async Task WaitForPreviewAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (_previewCancellation is not null)
            await Task.Delay(20, timeout.Token);
    }

    private async Task VerifySpriteCommandsAsync()
    {
        SpriteList.SelectedIndex = -1;
        Verify(SpritePropertiesPane.Visibility == Visibility.Collapsed && SpritesToExtract(false).Length == 0 &&
            SpritesToExtract(true).Length == _project.Sprites.Length,
            "extract selected and extract all have different scopes without a selection");
        SpriteList.SelectedIndex = 0;
        var original = Selected!;
        Verify(SpritesToExtract(false).Single().Id == original.Id, "extract selected respects selection");

        SpriteNameBox.Text = "";
        Press(SpriteNameBox, Key.Enter);
        Verify(Selected == original && SpriteEditError.Visibility == Visibility.Visible && SpriteNameBox.Text == "",
            "invalid name preserves the draft and shows its error");
        SpriteNameBox.Text = "verification-draft";
        Press(SpriteNameBox, Key.Enter);
        Verify(Selected is { Name: "verification-draft", Position: null }, "renaming leaves a pending sprite unplaced");
        Undo_Click(this, new RoutedEventArgs());
        Verify(Selected == original, "undo rename");

        var historyCount = _undo.Count;
        SpriteNameBox.Text = "ver";
        SpriteNameBox.Text = "verification-automatic";
        SpriteNameBox.Select(3, 0);
        using (var wait = new CancellationTokenSource(TimeSpan.FromSeconds(3)))
            while (Selected?.Name != "verification-automatic")
                await Task.Delay(20, wait.Token);
        Verify(_undo.Count == historyCount + 1 && SpriteNameBox.SelectionStart == 3,
            "debounced text applies once and preserves the caret");
        TrimBox.SelectedIndex = (int)TrimMode.Auto;
        Verify(Selected is { Name: "verification-automatic", Trim: TrimMode.Auto, Position: null },
            "dropdown edits apply immediately");
        Undo_Click(this, new RoutedEventArgs());
        Undo_Click(this, new RoutedEventArgs());
        Verify(Selected == original, "undo restores the prior sprite fields");

        var laidOut = new Placement(1, 3, 3, Rotated: true, Locked: true);
        UpdateSprite(original with { Position = laidOut }, "验证旧工程坐标");
        SpriteNameBox.Text = "verification-preserves-placement";
        Press(SpriteNameBox, Key.Enter);
        Verify(Selected?.Position == laidOut, "editing properties keeps stored position, rotation and lock flags");
        Undo_Click(this, new RoutedEventArgs());
        Undo_Click(this, new RoutedEventArgs());

        SpriteNameBox.Text = "";
        SpriteList.SelectedIndex = 1;
        SpriteList.SelectedIndex = 0;
        Verify(Selected == original && SpriteNameBox.Text == original.Name && SpriteEditError.Visibility == Visibility.Collapsed,
            "switching selection discards invalid input without retargeting it");
        SpriteList.SelectedItems.Add(SpriteList.Items[1]);
        SelectContextRow(SpriteList, SpriteList.Items[0]);
        Verify(_selected.Count == 2 && NoSelection.Visibility == Visibility.Visible && SpriteInspector.Visibility == Visibility.Collapsed,
            "right-clicking a selected sprite retains multi-selection and shows its count");
        var batchRename = Dispatcher.InvokeAsync(() =>
        {
            var prompt = OwnedWindows.OfType<PromptWindow>().Single();
            try { Verify(prompt.Title == "批量重命名 2 张精灵", "F2 uses the batch rename dialog for multiple sprites"); }
            finally { prompt.Close(); }
        }, DispatcherPriority.ApplicationIdle);
        Press(SpriteList, Key.F2);
        await batchRename.Task;
        SelectContextRow(SpriteList, SpriteList.Items[2]);
        Verify(_selected.Count == 1, "right-clicking a different item selects it alone");

        Press(SpriteList, Key.F2);
        Verify(SpritePropertiesPane.Visibility == Visibility.Visible && SpriteNameBox.SelectionLength == SpriteNameBox.Text.Length,
            "F2 edits one sprite in the inspector");
        var count = _project.Sprites.Length;
        Press(FileMenu, Key.Delete);
        Verify(_project.Sprites.Length == count, "Delete outside the sprite area preserves the selection");
        var cancel = AnswerNoticeAsync("删除精灵", "取消");
        Press(SpriteList, Key.Delete);
        await cancel;
        Verify(_project.Sprites.Length == count, "canceling a sprite deletion preserves the selection and library");
        var delete = AnswerNoticeAsync("删除精灵", "删除");
        Press(SpriteList, Key.Delete);
        await delete;
        Verify(_project.Sprites.Length == count - 1, "Delete acts on the sprite list");
        Undo_Click(this, new RoutedEventArgs());
    }

    private async Task VerifyHelpAsync(string workflow, string theme)
    {
        Verify(MenuBar.Items.OfType<MenuItem>().Select(item => item.Header).SequenceEqual(new[] { "文件", "编辑", "导出", "设置", "帮助" }),
            "title bar menu order");
        Verify(ExportMenu.Items.Count == 1 && ExportMenu.Items[0] == _exportItem && _exportItem.IsEnabled &&
            _exportItem.InputGestureText == EditorChrome.Export.Keys, "the export menu has one Cocos command with its existing shortcut");
        Verify(FileMenu.Items.Count == 4 && ((MenuItem)FileMenu.Items[2]).InputGestureText == EditorChrome.Save.Keys,
            "file menu and shortcuts");
        await VerifyFileMenuRenderingAsync(workflow, theme);
        RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(this)!, 0, Key.F1)
            { RoutedEvent = Keyboard.PreviewKeyDownEvent });
        var help = OwnedWindows.OfType<Window>().Single(window => window.Title == "帮助");
        try
        {
            ((MenuItem)HelpMenu.Items[0]).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Verify(OwnedWindows.OfType<Window>().Count(window => window.Title == "帮助") == 1, "F1 and Help reuse one window");
            var sections = FindVisual<ListBox>(help)!;
            Verify(sections.SelectedIndex == 0 && help.Icon == Icon, "help opens on shortcuts with an app icon");
            await CapturePreviewAsync(help, Path.Combine(workflow, $"help-{theme}.png"), theme == "light" ? 120 : 96);
            ((MenuItem)HelpMenu.Items[1]).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Verify(sections.SelectedIndex == 1, "help menu opens quick start in the same window");
            ((MenuItem)HelpMenu.Items[2]).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Verify(sections.SelectedIndex == 2, "help menu opens About");
            help.UpdateLayout();
            var panel = (StackPanel)FindVisual<ScrollViewer>(((Grid)((Border)help.Content).Child).Children[1])!.Content;
            Verify(panel.Children.OfType<TextBlock>().Any(text => text.Text == $"版本 {EditorChrome.Version}"), "About shows build version");
        }
        finally { help.Close(); }
    }

    private async Task VerifyAppearanceAsync(SliceWindow slicer, string directory, string workflow)
    {
        var settingsPath = Path.Combine(directory, "appearance", "theme.txt");
        var slicerSurface = FindVisual<SliceSurface>(slicer)!;
        var darkCanvas = SamplePixel(this, Canvas);
        var darkSlicer = SamplePixel(slicer, slicerSurface);
        var changeTheme = Dispatcher.InvokeAsync(async () =>
        {
            var settings = Application.Current.Windows.OfType<SettingsWindow>().Single();
            try
            {
                var selector = FindVisual<ComboBox>(settings)!;
                Verify(selector.SelectedIndex == 0, "settings reflects the initial dark theme");
                selector.SelectedIndex = 1;
                await CapturePreviewAsync(this, Path.Combine(workflow, "light-compact.png"));
                await CapturePreviewAsync(this, Path.Combine(workflow, "light-compact-125.png"), 120);
                await CapturePreviewAsync(slicer, Path.Combine(workflow, "light-slicer.png"));
                await CapturePreviewAsync(slicer, Path.Combine(workflow, "light-slicer-125.png"), 120);
                await CapturePreviewAsync(settings, Path.Combine(workflow, "light-appearance-125.png"), 120);
                await VerifyBusyListBackgroundAsync(workflow, "light");
                VerifyCaption();
                Verify(((SolidColorBrush)Background).Color == Color.FromRgb(241, 242, 248) &&
                    ((SolidColorBrush)settings.Background).Color == Color.FromRgb(241, 242, 248), "open windows use the new theme");
                var lightCanvas = SamplePixel(this, Canvas);
                var lightSlicer = SamplePixel(slicer, slicerSurface);
                Verify(darkCanvas == Color.FromRgb(26, 28, 41) && lightCanvas == Color.FromRgb(249, 250, 253) &&
                    darkSlicer == Color.FromRgb(16, 18, 28) && lightSlicer == Color.FromRgb(233, 236, 245),
                    $"both custom canvases redraw without reopening (atlas {darkCanvas} → {lightCanvas}, slicer {darkSlicer} → {lightSlicer})");
                Verify(new Appearance(new ResourceDictionary(), settingsPath).Current == Theme.Light,
                    "new application settings read the saved light theme");
                await VerifyFileMenuRenderingAsync(workflow, "light");
                ((MenuItem)HelpMenu.Items[0]).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                var help = OwnedWindows.OfType<Window>().Single(window => window.Title == "帮助");
                await CapturePreviewAsync(help, Path.Combine(workflow, "help-light.png"), 120);
                Verify(((SolidColorBrush)help.Background).Color == Color.FromRgb(241, 242, 248), "help follows light theme");
                help.Close();

                selector.SelectedIndex = 0;
                await CapturePreviewAsync(this, Path.Combine(workflow, "dark-compact-125.png"), 120);
                await CapturePreviewAsync(slicer, Path.Combine(workflow, "dark-slicer-125.png"), 120);
                await CapturePreviewAsync(settings, Path.Combine(workflow, "dark-appearance.png"));
                Verify(SamplePixel(this, Canvas) == darkCanvas && SamplePixel(slicer, slicerSurface) == darkSlicer &&
                    File.ReadAllText(settingsPath) == "dark", "switching back restores and saves the dark theme");

                var invalidSettings = Path.Combine(directory, "appearance", "invalid.txt");
                File.WriteAllText(invalidSettings, "invalid");
                Verify(new Appearance(new ResourceDictionary(), invalidSettings).Current == Theme.Dark,
                    "invalid preferences fall back to dark");
            }
            finally { settings.Close(); }
        }, DispatcherPriority.ApplicationIdle);
        ((MenuItem)SettingsMenu.Items[0]).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        await changeTheme.Task.Unwrap();
    }

    private static T? FindVisual<T>(DependencyObject parent) where T : DependencyObject
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            var child = VisualTreeHelper.GetChild(parent, index);
            if (child is T match)
                return match;
            if (FindVisual<T>(child) is { } nested)
                return nested;
        }
        return null;
    }

    private void VerifyCaption()
    {
        var frame = WindowChrome.GetWindowChrome(this);
        Verify(frame.CaptionHeight + frame.ResizeBorderThickness.Top == TitleBar.ActualHeight + ((FrameworkElement)Content).Margin.Top &&
            WindowChrome.GetIsHitTestVisibleInChrome(MenuBar) &&
            !WindowChrome.GetIsHitTestVisibleInChrome(TitleBar), "the menu and drag surface share a single title row");
        foreach (var button in new[] { MinimizeButton, MaximizeButton, CloseButton })
        {
            Verify(button.IsEnabled && WindowChrome.GetIsHitTestVisibleInChrome(button), $"{button.Name} is interactive");
            var brushKey = !button.IsMouseOver ? "MutedTextBrush" : button == CloseButton ? "ErrorBrush" : "TextBrush";
            Verify(FindVisual<System.Windows.Shapes.Path>(button) is { Data: not null } glyph &&
                ReferenceEquals(glyph.Stroke, FindResource(brushKey)), $"{button.Name} glyph uses the current theme");
        }
    }

    private static Color SamplePixel(Window window, FrameworkElement visual)
    {
        var content = (FrameworkElement)window.Content;
        var point = visual.TransformToAncestor(content).Transform(new Point(4, 4));
        var x = (int)point.X;
        var y = (int)point.Y;
        var bitmap = new RenderTargetBitmap(x + 1, y + 1, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(content);
        return ReadPixel(bitmap, x, y);
    }

    private async Task VerifyBusyListBackgroundAsync(string workflow, string theme)
    {
        var folderBackground = SamplePixel(this, FolderList);
        var spriteBackground = SamplePixel(this, SpriteList);
        SetBusy(true);
        try
        {
            await CapturePreviewAsync(this, Path.Combine(workflow, $"busy-{theme}.png"));
            await CapturePreviewAsync(this, Path.Combine(workflow, $"busy-{theme}-125.png"), 120);
            var busyFolder = SamplePixel(this, FolderList);
            var busySprite = SamplePixel(this, SpriteList);
            Verify(!Workspace.IsHitTestVisible && FolderList.IsEnabled && SpriteList.IsEnabled &&
                busyFolder == folderBackground && busySprite == spriteBackground,
                $"{theme} lists keep their backgrounds while busy (folders {folderBackground} to {busyFolder}, sprites {spriteBackground} to {busySprite})");
        }
        finally { SetBusy(false); }
    }

    private async Task VerifyFileMenuRenderingAsync(string workflow, string theme)
    {
        FileMenu.ApplyTemplate();
        var popup = (Popup)FileMenu.Template.FindName("PART_Popup", FileMenu);
        // The offscreen window cannot enter WPF menu mode and acquire mouse capture.
        popup.SetCurrentValue(Popup.IsOpenProperty, true);
        try
        {
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Verify(popup.IsOpen, "file submenu opens its themed popup");
            var content = (FrameworkElement)popup.Child;
            content.UpdateLayout();
            var item = (MenuItem)FileMenu.Items[1];
            var point = item.TransformToAncestor(content).Transform(new Point(3, item.ActualHeight / 2));
            var brush = (SolidColorBrush)item.FindResource(item.IsHighlighted ? "SelectedBrush" : "PanelBrush");
            foreach (var dpi in new[] { 96, 120 })
            {
                var bitmap = RenderPreview(content, dpi);
                using var file = File.Create(Path.Combine(workflow, $"file-menu-{theme}-{dpi}.png"));
                Pixels.WritePng(bitmap, file);
                var color = ReadPixel(bitmap, (int)(point.X * dpi / 96), (int)(point.Y * dpi / 96));
                Verify(color == brush.Color, $"file menu at {dpi} DPI uses the row background ({color}, expected {brush.Color})");
            }
        }
        finally { popup.SetCurrentValue(Popup.IsOpenProperty, false); }
    }

    private static Color ReadPixel(BitmapSource bitmap, int x, int y)
    {
        var bytes = new byte[4];
        bitmap.CopyPixels(new Int32Rect(x, y, 1, 1), bytes, bytes.Length, 0);
        return Color.FromArgb(bytes[3], bytes[2], bytes[1], bytes[0]);
    }

    private static async Task CapturePreviewAsync(Window window, string filename, double dpi = 96)
    {
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        window.UpdateLayout();
        using var file = File.Create(filename);
        Pixels.WritePng(RenderPreview((FrameworkElement)window.Content, dpi), file);
    }

    private static RenderTargetBitmap RenderPreview(FrameworkElement visual, double dpi)
    {
        var preview = new RenderTargetBitmap((int)Math.Ceiling(visual.ActualWidth * dpi / 96),
            (int)Math.Ceiling(visual.ActualHeight * dpi / 96), dpi, dpi, PixelFormats.Pbgra32);
        preview.Render(visual);
        return preview;
    }

    private static string[] CreatePreviewImages(string directory)
    {
        var items = new (string Name, int Width, int Height, string Color)[]
        {
            ("ui_button_primary", 202, 62, "#59D8AC"), ("ui_button_secondary", 162, 54, "#567DC9"),
            ("icon_home", 47, 47, "#E77A62"), ("icon_map", 55, 66, "#DDAD50"),
            ("icon_inventory", 55, 47, "#A482E1"), ("icon_settings", 43, 43, "#67B0EA"),
            ("quest_panel", 147, 101, "#7C74CD"), ("badge_new", 75, 29, "#EB6D80"),
            ("progress_fill", 147, 17, "#79D889"), ("dialog_close", 37, 37, "#667D9A"),
            ("item_star", 53, 53, "#EBC57D"), ("item_health", 49, 49, "#D96583")
        };
        return items.Select((item, index) =>
        {
            var (name, width, height, hex) = item;
            var color = (Color)ColorConverter.ConvertFromString(hex);
            var visual = new DrawingVisual();
            using (var drawing = visual.RenderOpen())
            {
                var body = new Rect(3, 3, width - 6, height - 6);
                var fill = new LinearGradientBrush(color, Color.FromRgb((byte)(color.R * 0.59), (byte)(color.G * 0.68),
                    (byte)(color.B * 0.75)), 75);
                var line = new Pen(new SolidColorBrush(Color.FromArgb(170, 225, 244, 255)), 1);
                drawing.DrawRoundedRectangle(fill, line, body, Math.Min(12, height / 5), Math.Min(12, height / 5));
                if (height >= 29)
                {
                    var center = new Point(width / 2.0, height / 2.0);
                    var glyph = index switch { 2 => "⌂", 3 => "◇", 4 => "▦", 5 => "⚙", 7 => "NEW", 9 => "×", 10 => "★", 11 => "♥", _ => "━" };
                    var text = new FormattedText(glyph, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                        new Typeface("Segoe UI Symbol"), Math.Min(30, height / 2), Brushes.WhiteSmoke, 1);
                    drawing.DrawText(text, new Point(center.X - text.Width / 2, center.Y - text.Height / 2));
                }
            }
            var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(visual);
            var file = Path.Combine(directory, name + ".png");
            using var stream = File.Create(file);
            Pixels.WritePng(bitmap, stream);
            return file;
        }).ToArray();
    }

    private static void Verify(bool accepted, string stage)
    {
        if (!accepted)
            throw new InvalidOperationException($"Editor verification failed: {stage}.");
    }
}
