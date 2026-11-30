using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace AtlasEditor;

public partial class MainWindow
{
    private async Task VerifyIncrementalViewAsync(string workflow)
    {
        var image = Pixels.Bitmap(24, 24, Enumerable.Repeat((byte)255, 24 * 24 * 4).ToArray());
        var sample = Pixels.Create("sample", image);
        var atlas = new AtlasProject("stable-view", new PackSettings(64, 64, Rotate: false),
            Enumerable.Range(0, 37).Select(index => sample with { Id = Guid.NewGuid(), Name = $"sprite-{index:00}" }).ToArray());
        var current = new AtlasFolder(Guid.NewGuid(), atlas);
        var other = new AtlasFolder(Guid.NewGuid(), atlas with
        {
            Name = "offscreen", Sprites = [sample with { Id = Guid.NewGuid() }]
        });
        var output = Path.Combine(workflow, "incremental-export");
        ReplaceProject(new AtlasLibrary([current, other], output), null);
        await WaitForPreviewAsync();
        Verify(DisplayedPages.Length > 2, "test fixture has multiple atlas pages");

        var scroll = (ScrollViewer)SpriteList.Template.FindName("PART_ScrollViewer", SpriteList);
        SpriteList.SelectedIndex = 27;
        scroll.ScrollToVerticalOffset(24);
        PageBox.SelectedValue = 3;
        Canvas.ZoomBy(1.5);
        Canvas.Locate(DisplayedPages.Single(page => page.Number == 3).Sprites[0]);
        SpriteNameBox.Focus();
        SpriteNameBox.Select(4, 0);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        var rows = _spriteRows.ToArray();
        var folders = _folderRows.ToArray();
        var pages = _pageRows.ToArray();
        var scrollOffset = scroll.VerticalOffset;
        var selected = Selected!.Id;
        var zoom = ZoomLabel.Content;
        var previewBeforeExport = DisplayedPages;
        var pixels = Pixels.Read(RenderPreview(Canvas, 96));
        Verify(scrollOffset > 0 && _pageNumber == 3, "verification starts scrolled on a non-first page");

        void VerifyView(string message)
        {
            Verify(rows.SequenceEqual(_spriteRows) && folders.SequenceEqual(_folderRows) && pages.SequenceEqual(_pageRows) &&
                scroll.VerticalOffset == scrollOffset && Selected?.Id == selected && _pageNumber == 3 &&
                Equals(ZoomLabel.Content, zoom) && SpriteNameBox.SelectionStart == 4 &&
                pixels.AsSpan().SequenceEqual(Pixels.Read(RenderPreview(Canvas, 96))), message);
        }

        var folderExport = FolderList.ContextMenu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "导出当前图集"));
        folderExport.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        using (var wait = new CancellationTokenSource(TimeSpan.FromSeconds(10)))
            while (_operation is not null)
                await Task.Delay(20, wait.Token);
        Verify(_project.Sprites.All(sprite => sprite.Position is not null) && ReferenceEquals(DisplayedPages, previewBeforeExport) &&
            File.Exists(Path.Combine(output, "stable-view_003.plist")), "right-click export commits the first automatic layout");
        VerifyView("first export keeps scroll, selection, input caret, page, zoom and pan");
        var layout = DisplayedPages;

        var hitTesting = DependencyPropertyDescriptor.FromProperty(IsHitTestVisibleProperty, typeof(Grid));
        var busyTransitions = new List<bool>();
        EventHandler busyChanged = (_, _) => busyTransitions.Add(Workspace.IsHitTestVisible);
        hitTesting.AddValueChanged(Workspace, busyChanged);
        try
        {
            var cancel = AnswerNoticeAsync("覆盖导出文件", "取消");
            await ExportAsync(current.Id);
            await cancel;
            Verify(busyTransitions.SequenceEqual(new[] { false, true }) && ReferenceEquals(DisplayedPages, layout),
                "canceling an overwrite leaves one busy interval and reuses the loaded layout");
            VerifyView("canceling export preserves the view");

            busyTransitions.Clear();
            var accept = AnswerNoticeAsync("覆盖导出文件", "替换并导出");
            _exportItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            await accept;
            using (var wait = new CancellationTokenSource(TimeSpan.FromSeconds(10)))
                while (_operation is not null)
                    await Task.Delay(20, wait.Token);
            Verify(busyTransitions.SequenceEqual(new[] { false, true }) && ReferenceEquals(DisplayedPages, layout) &&
                File.Exists(Path.Combine(output, "offscreen_001.plist")), "batch export shares one busy state and commits an inactive atlas");
            VerifyView("batch export keeps the current view when another atlas is packed");

            using var lockedFile = File.Open(Path.Combine(output, "stable-view_001.png"), FileMode.Open, FileAccess.Read, FileShare.None);
            accept = AnswerNoticeAsync("覆盖导出文件", "替换并导出");
            var acknowledge = AnswerNoticeAsync("图集导出结果", "确定");
            await ExportAsync(current.Id);
            await Task.WhenAll(accept, acknowledge);
            Verify(StatusLine.Text.Contains("失败 1") && ReferenceEquals(DisplayedPages, layout), "a blocked output reports the write failure");
            VerifyView("failed export preserves the view");
        }
        finally { hitTesting.RemoveValueChanged(Workspace, busyChanged); }

        var focus = Keyboard.FocusedElement;
        Verify(await SaveAsync(false, Path.Combine(workflow, "incremental.atlasproj")) &&
            ReferenceEquals(Keyboard.FocusedElement, focus), "saving preserves keyboard focus");
        VerifyView("saving preserves the view");
        SetExportDirectoryForVerification(output + "-changed");
        Verify(ReferenceEquals(DisplayedPages, layout), "project export settings do not update the preview");
        AtlasExportModeBox.SelectedIndex = 1;
        AtlasExportPrefixBox.Text = "override";
        Press(AtlasExportPrefixBox, Key.Enter);
        Verify(_project.Export?.Prefix == "override" && ReferenceEquals(DisplayedPages, layout), "atlas export rules do not update the preview");
        VerifyView("editing export settings preserves the view");

        var addition = Path.Combine(workflow, "incremental-import.png");
        WritePaddedSprite(addition, 27, 30, new Area(6, 7, 10, 11), 139);
        var viewport = Canvas.RenderSize;
        await DropFilesAsync([addition], current.Id);
        Verify(rows.SequenceEqual(_spriteRows.Take(37)) && _spriteRows.Count == 38 &&
            scroll.VerticalOffset == scrollOffset && Selected?.Id == selected, "import adds one row and retains existing row identities and scroll");
        await DropFilesAsync([addition], current.Id);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Verify(ImportNotice.Visibility == Visibility.Visible && Canvas.RenderSize == viewport &&
            ImportNotice.TranslatePoint(new Point(), Canvas).Y >= 26 &&
            rows.SequenceEqual(_spriteRows.Take(37)), "duplicate import overlays the view without resizing or replacing rows");
        DismissImportNotice_Click(this, new RoutedEventArgs());
        UpdateLayout();
        Verify(Canvas.RenderSize == viewport, "closing the import notice leaves the canvas geometry alone");

        SearchBox.Text = "sprite-2";
        Verify(_spriteRows.Count == 10 && ReferenceEquals(_spriteRows[7], rows[27]) && Selected?.Id == selected,
            "filtering keeps the same row and selected sprite when it remains visible");
        SearchBox.Clear();
        Verify(rows.SequenceEqual(_spriteRows.Take(37)), "clearing search reuses previously hidden rows");
        SpriteNameBox.Text = "renamed";
        Press(SpriteNameBox, Key.Enter);
        TrimBox.SelectedIndex = (int)TrimMode.Manual;
        CropW.Text = "23";
        Press(CropW, Key.Enter);
        Verify(ReferenceEquals(_spriteRows[27], rows[27]) && rows[27].Name == "renamed" &&
            Selected?.Bounds.W == 23 && Equals(ZoomLabel.Content, zoom), "name and crop update the existing row without reframing");
        Undo_Click(this, new RoutedEventArgs());
        Verify(Selected?.Bounds.W == 24 && ReferenceEquals(_spriteRows[27], rows[27]), "undo updates the existing selected row");
        Redo_Click(this, new RoutedEventArgs());
        Verify(Selected?.Bounds.W == 23 && ReferenceEquals(_spriteRows[27], rows[27]), "redo updates the existing selected row");

        ReplaceProject(new AtlasLibrary([current, other], output), null);
        await WaitForPreviewAsync();
        var oldPreview = DisplayedPages;
        PotBox.IsChecked = true;
        Verify(PreviewStale && ReferenceEquals(DisplayedPages, oldPreview) && CanvasHint.Text.Contains("更新"),
            "a pending replacement leaves the previous page displayed");
        AtlasExportModeBox.SelectedIndex = 1;
        var pending = _previewCancellation;
        AtlasNameBox.Text = "preview-renamed";
        Press(AtlasNameBox, Key.Enter);
        Verify(ReferenceEquals(_previewCancellation, pending), "metadata edits do not restart pending preview generation");
        FolderList.SelectedValue = other.Id;
        await WaitForPreviewAsync();
        Verify(DisplayedPages.SelectMany(page => page.Sprites).Single().Id == other.Atlas.Sprites[0].Id,
            "rapid folder switching never applies a pending preview from a different atlas");
        FolderList.SelectedValue = current.Id;
        await WaitForPreviewAsync();
        Verify(DisplayedPages.SelectMany(page => page.Sprites).Count() == 37 && DisplayedPages.All(page =>
            PackSettings.IsPowerOfTwo(page.Width) && PackSettings.IsPowerOfTwo(page.Height)), "reselecting resolves the current layout revision");
    }
}
