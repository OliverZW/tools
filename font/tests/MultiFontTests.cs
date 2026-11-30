using System.IO;
using System.IO.Compression;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ArtFont;

internal static partial class Program
{
    private static SourceImage EffectSource()
    {
        byte[] pixel = [30, 80, 120, 200];
        return SourceImage.Read(new ImageEntry(Guid.NewGuid(), "common.png"),
            Encode(3, 3, Enumerable.Range(0, 9).SelectMany(_ => pixel).ToArray(), new PngBitmapEncoder()));
    }

    private static void CheckMultiFont(string directory)
    {
        var project = CreateProjectWithFont("fonts/" + FontExports.FileNameVariable);
        var image = EffectSource();
        project.Images.Add(image);
        var first = project.Fonts[0];
        var second = new FontFace(Guid.NewGuid()) { Settings = new FontSettings("Alternate", Output: new FontOutput(true, "other", "alt")) };
        project.Fonts.Add(second);
        var glyph = new Glyph(Guid.NewGuid(), image.Entry.Id, image.FullBounds, 'A');
        var gradient = new GradientEffect(true, 0xffff0000, 0xff0000ff, 0);
        var bold = new BoldEffect(true, 1);
        var italic = new ItalicEffect(true, 45);
        var outline = new OutlineEffect(true, 0xff00ff00, 1);
        var shadow = new ShadowEffect(true, 0xff000000, -2, 3, 1);
        var effects = new FontEffects(gradient, bold, italic, outline, shadow);
        first.Settings = first.Settings with { Effects = effects, Output = new FontOutput(false, "unused", "unused") };
        first.Glyphs.Add(glyph);
        second.Glyphs.Add(glyph with { Id = Guid.NewGuid(), UseCustomEffects = true,
            Effects = FontEffects.Defaults with { Bold = new BoldEffect(true, 2) } });
        var images = project.Images.ToDictionary(source => source.Entry.Id);

        BitmapSource Render(FontEffects style)
        {
            var bounds = GlyphRenderer.Measure(glyph.Bounds, style);
            return GlyphRenderer.Render(image, glyph, new StyledGlyph(style, bounds, 0, 0, bounds.Width));
        }

        var replaced = Render(new FontEffects(Gradient: gradient));
        Check(Pixel(replaced, 0, 1).SequenceEqual(new byte[] { 0, 0, 255, 200 }) &&
              Pixel(replaced, 2, 1).SequenceEqual(new byte[] { 255, 0, 0, 200 }), "Gradient replacement retains alpha and follows its direction");
        var blended = Render(new FontEffects(Gradient: gradient with { Mode = GradientMode.Blend, Strength = 50 }));
        Check(Pixel(blended, 0, 1).SequenceEqual(new byte[] { 15, 40, 188, 200 }), "Gradient blending uses the source color and the selected strength");
        var weighted = Render(new FontEffects(Bold: bold));
        Check(weighted.PixelWidth == 5 && weighted.PixelHeight == 5 &&
              Pixel(weighted, 0, 2)[3] == 200 && Pixel(weighted, 4, 2)[3] == 200 &&
              Pixel(weighted, 2, 0)[3] == 200 && Pixel(weighted, 2, 4)[3] == 200,
            "Bold extends all four edges of a crop without clipping");
        CheckCenteredBold();
        var slanted = Render(new FontEffects(Italic: italic));
        Check(slanted.PixelWidth == 5 && Pixel(slanted, 0, 0)[3] == 0 && Pixel(slanted, 0, 2)[3] == 200 &&
              Pixel(slanted, 4, 0)[3] == 200, "Italic shears the rows without clipping");
        var stroked = Render(new FontEffects(Outline: outline));
        Check(stroked.PixelWidth == 5 && Pixel(stroked, 0, 2).SequenceEqual(new byte[] { 0, 255, 0, 200 }), "Outline colors the area outside the original");
        var dropped = Render(new FontEffects(Shadow: shadow));
        Check(dropped.PixelHeight == 7 && Pixel(dropped, 0, 6)[3] > 0 && Pixel(dropped, 0, 6)[3] < 200,
            "Blurred shadow extends past the source in both directions");

        var fullLayout = new FontLayout(first);
        var effective = fullLayout.Glyphs[glyph.Id];
        Check(effective.Effects == effects && effective.Bounds.X < 0 && effective.Bounds.Y < 0 && effective.XOffset == 0 &&
              effective.YOffset == 0 && effective.Advance == effective.Bounds.Width && fullLayout.Metrics.LineHeight == effective.Bounds.Height,
            "Inherited effects add the measured margins to automatic metrics");
        var custom = glyph with { Effects = effects with { Gradient = new GradientEffect(false), Bold = new BoldEffect(true, 3) },
            UseCustomEffects = true,
            XOffset = -2, YOffset = 4, Advance = 7 };
        var manual = new FontFace(Guid.NewGuid()) { Settings = first.Settings with { Size = 8, LineHeight = 14, Baseline = 7 } };
        manual.Glyphs.Add(custom);
        var manualLayout = new FontLayout(manual);
        var placement = manualLayout.Glyphs[custom.Id];
        Check(placement.Effects.Gradient?.Enabled == false && placement.Effects.Bold?.Width == 3 && placement.Effects.Outline == outline &&
              manualLayout.Metrics == new FontMetrics(8, 14, 7) && placement.Advance == 7 &&
              placement.XOffset == -2 + placement.Bounds.X && placement.YOffset == 4 + placement.Bounds.Y,
            "The entire saved glyph style and manual layout determine the exported pixels and offsets");

        var saved = Path.Combine(directory, "multiple.artfont");
        ProjectStore.Save(project, saved);
        using (var zip = ZipFile.OpenRead(saved))
            Check(zip.Entries.Count(entry => entry.FullName.StartsWith("images/", StringComparison.Ordinal)) == 1,
                "The shared source is stored only once");
        var opened = ProjectStore.Open(saved);
        Check(opened.ExportDirectory == project.ExportDirectory && opened.Fonts.Select(font => font.Id).SequenceEqual(project.Fonts.Select(font => font.Id)) &&
              opened.Fonts.Zip(project.Fonts).All(pair => pair.First.Settings == pair.Second.Settings && pair.First.Glyphs.SequenceEqual(pair.Second.Glyphs)),
            "Multi-font order, styles, offsets, and output settings survive saving");
        var old = Path.Combine(directory, "single-version-1.artfont");
        using (var zip = ZipFile.Open(old, ZipArchiveMode.Create))
        using (var manifest = new StreamWriter(zip.CreateEntry("project.json").Open()))
            manifest.Write("{\"version\":1}");
        Check(Throws<InvalidDataException>(() => ProjectStore.Open(old), "Old project is rejected").Message.Contains("版本 1"),
            "Old projects get an explicit version error");
        CheckGlyphStyleMigration(directory, image);

        var snapshots = opened.Fonts.Select(font => font.Snapshot()).ToArray();
        var all = FontExports.Prepare(snapshots, images, opened.ExportDirectory, saved);
        Check(all.Jobs.Length == 2 && all.Skipped.Length == 0 &&
              all.Jobs[0].FontPath == Path.Combine(directory, "fonts", "ArtFont", "ArtFont.fnt") &&
              all.Jobs[1].FontPath == Path.Combine(directory, "other", "alt.fnt"), "Batch paths honor project defaults, placeholders and overrides");
        var exported = FontExports.Write(all.Jobs);
        Check(exported.Completed.Length == 2 && exported.Failed.Length == 0, "Both fonts can export the same character independently");
        var fnt = File.ReadAllLines(all.Jobs[0].FontPath);
        var entry = fnt.Single(line => line.StartsWith("char id=65 ", StringComparison.Ordinal));
        var bmp = SourceImage.ReadFile(Path.ChangeExtension(all.Jobs[0].FontPath, ".png")).Bitmap;
        var rendered = GlyphRenderer.Render(image, glyph, effective);
        var written = new CroppedBitmap(bmp, new Int32Rect(Field(entry, "x"), Field(entry, "y"), Field(entry, "width"), Field(entry, "height")));
        Check(ReadPixels(rendered).SequenceEqual(ReadPixels(written)) && Field(entry, "xoffset") == effective.XOffset &&
              Field(entry, "yoffset") == effective.YOffset && Field(entry, "xadvance") == effective.Advance &&
              Field(fnt[1], "lineHeight") == fullLayout.Metrics.LineHeight && Field(fnt[1], "base") == fullLayout.Metrics.Baseline,
            "Cocos atlas pixels and FNT metrics use the shared styled glyph layout");
        var preview = new FontPreview();
        preview.Show(first, project.Images, fullLayout, "A");
        preview.Measure(new Size(preview.Width, preview.Height));
        preview.Arrange(new Rect(0, 0, preview.Width, preview.Height));
        var previewGlyph = VisualTreeHelper.GetDrawing(preview).Children.OfType<ImageDrawing>().Single();
        Check(ReadPixels((BitmapSource)previewGlyph.ImageSource).SequenceEqual(ReadPixels(written)) &&
              previewGlyph.Rect.Width == effective.Bounds.Width && previewGlyph.Rect.Height == effective.Bounds.Height,
            "The preview draws the same styled pixels and size as the exported glyph");

        var single = FontExports.Prepare(snapshots, images, opened.ExportDirectory, saved, second.Id);
        Check(single.Jobs is [var only] && only.Font.Font.Id == second.Id && only.Existing.Count == 2,
            "Single-font export plans one pair and includes existing file conflicts");
        Check(FontExports.Prepare(snapshots, images, opened.ExportDirectory, null).Skipped.Length == 2,
            "Relative output paths require a saved project");
        var conflict = snapshots[1] with
        {
            Settings = snapshots[1].Settings with { Output = new FontOutput(true, "fonts/ArtFont", "artfont") }
        };
        var colliding = FontExports.Prepare([snapshots[0], conflict], images, opened.ExportDirectory, saved);
        Check(colliding.Jobs.Length == 0 && colliding.Skipped.Length == 2, "Case-insensitive output collisions skip both fonts");
        var invalid = snapshots[0] with { Glyphs = [glyph with { Character = null }] };
        var partial = FontExports.Prepare([invalid, snapshots[1]], images, opened.ExportDirectory, saved);
        Check(partial.Jobs.Length == 1 && partial.Skipped is [{ GlyphId: not null }], "An invalid font does not block an independent job");

        byte[] originalPng = [1, 2, 3, 4];
        File.WriteAllBytes(all.Jobs[0].Targets[1], originalPng);
        var retry = FontExports.Prepare(snapshots, images, opened.ExportDirectory, saved);
        File.Delete(all.Jobs[0].FontPath);
        Directory.CreateDirectory(all.Jobs[0].FontPath);
        var retryWithFailure = FontExports.Write(retry.Jobs);
        Check(retryWithFailure.Completed.Length == 1 && retryWithFailure.Failed.Length == 1 &&
              originalPng.SequenceEqual(File.ReadAllBytes(all.Jobs[0].Targets[1])), "A failed pair rolls back its PNG while the other job completes");

        static byte[] ReadPixels(BitmapSource bitmap)
        {
            var stride = bitmap.PixelWidth * 4;
            var buffer = new byte[stride * bitmap.PixelHeight];
            bitmap.CopyPixels(buffer, stride, 0);
            return buffer;
        }
    }

    private static void CheckCenteredBold()
    {
        const int size = 5;
        const int radius = 2;
        var pixels = new byte[size * size * 4];
        byte[] color = [30, 80, 120, 200];
        color.CopyTo(pixels, (2 * size + 2) * 4);
        var source = SourceImage.Read(new ImageEntry(Guid.NewGuid(), "bold-center.png"),
            Encode(size, size, pixels, new PngBitmapEncoder()));
        var glyph = new Glyph(Guid.NewGuid(), source.Entry.Id, source.FullBounds, 'A');
        var font = new FontFace(Guid.NewGuid())
        {
            Settings = new FontSettings(Effects: new FontEffects(Bold: new BoldEffect(true, radius)))
        };
        font.Glyphs.Add(glyph);
        var layout = new FontLayout(font);
        var style = layout.Glyphs[glyph.Id];
        Check(style.Bounds == new Crop(-2, -2, 9, 9) && style.Advance == 9 &&
              style.XOffset == 0 && style.YOffset == 0 && layout.Metrics == new FontMetrics(5, 9, 7),
            "Bold measures equal padding on all sides and updates automatic layout");
        var bitmap = GlyphRenderer.Render(source, glyph, style);
        for (var distance = -radius - 1; distance <= radius + 1; distance++)
        {
            var center = size / 2 + radius;
            byte[] expected = Math.Abs(distance) <= radius ? color : [0, 0, 0, 0];
            Check(Pixel(bitmap, center + distance, center).SequenceEqual(expected) &&
                  Pixel(bitmap, center, center + distance).SequenceEqual(expected),
                "Bold expands an isolated stroke symmetrically and preserves its color and alpha");
        }
    }

    private static void CheckMultiFontEditor(MainWindow owner, string directory)
    {
        var project = CreateProjectWithFont(Path.Combine(directory, "editor-font-exports"));
        var (sheet, cells) = BuildDigitSheet();
        var image = SourceImage.Read(new ImageEntry(Guid.NewGuid(), "font-sheet.png"), sheet);
        project.Images.Add(image);
        var first = project.Fonts[0];
        first.Glyphs.Add(new Glyph(Guid.NewGuid(), image.Entry.Id, cells[0], 'A'));
        owner.SwitchDocument(project, null);

        var fonts = Ui<ListBox>("FontsList");
        var images = Ui<ListBox>("ImagesList");
        var glyphs = Ui<ListBox>("GlyphsList");
        var status = Ui<TextBlock>("Status");
        var heading = Ui<TextBlock>("PropertiesHeading");
        var search = Ui<TextBox>("GlyphSearch");
        ChooseFontMenu(owner, "空白字体");
        Check(fonts.Items.Count == 2 && fonts.SelectedIndex == 1 && glyphs.Items.Count == 0 && images.Items.Count == 1 &&
              heading.Text == "字体属性", "New font retains the source library and opens its own properties");
        var second = project.Fonts[1];
        images.SelectedIndex = 0;
        Click(Ui<Button>("GenerateGlyphs"));
        Check(first.Glyphs.Count == 1 && second.Glyphs is [{ Character: null }] && Ui<TextBlock>("PreviewEmpty").Visibility == Visibility.Collapsed,
            "Generation affects only the current font and previews its unbound glyph");
        RunEditorDialog(owner, "批量绑字", () => Click(Ui<Button>("BatchButton")), dialog =>
        {
            FindVisual<TextBox>(dialog, box => AutomationProperties.GetName(box) == "批量绑定字符")!.Text = "A";
            Click(FindVisual<Button>(dialog, button => Equals(button.Content, "应用绑定"))!);
        });
        Check(first.Glyphs[0].Character == 'A' && second.Glyphs[0].Character == 'A', "Batch binding permits the same character in another font");
        search.Text = "U+0041";
        Check(glyphs.Items.Count == 1, "Character search finds the active font's glyph");
        fonts.SelectedIndex = 0;
        Check(search.Text.Length == 0 && glyphs.Items.Count == 1 && heading.Text == "字体属性",
            "Switching fonts clears local search and opens the corresponding properties");

        var fontEffects = Ui<ContentControl>("FontEffectsHost");
        owner.UpdateLayout();
        Check(fonts.ItemContainerGenerator.ContainerFromIndex(0) is ListBoxItem { IsSelected: true } &&
              fonts.ItemContainerGenerator.ContainerFromIndex(1) is ListBoxItem, "Both font rows are available at minimum height");
        Choice(fontEffects, "加粗模式").SelectedIndex = 1;
        Choice(fontEffects, "渐变模式").SelectedIndex = 1;
        Choice(fontEffects, "着色方式").SelectedIndex = 1;
        Check(first.Settings.Effects is { Bold.Enabled: true, Gradient.Mode: GradientMode.Blend } &&
              second.Settings.Effects is null, "Effects edited in the font inspector update only the current font");
        Ui<CheckBox>("UseCustomOutput").IsChecked = true;
        CheckInspectorThemes(owner, directory, "font-effects", ["FontsList", "GlyphsList", "FontName", "FontProperties"], minimumSize: true);
        var fontScroll = Ui<ScrollViewer>("FontProperties");
        fontScroll.ScrollToBottom();
        owner.UpdateLayout();
        Check(Ui<TextBox>("FontOutputPrefix").TranslatePoint(new Point(), fontScroll).Y < fontScroll.ActualHeight,
            "Font output settings can be reached in a minimum-size window");

        glyphs.SelectedIndex = 0;
        owner.UpdateLayout();
        var glyphEffects = Ui<ContentControl>("GlyphEffectsHost");
        var styleMode = Choice(glyphEffects, "样式模式");
        var boldSwitch = Choice(glyphEffects, "加粗开关");
        var boldWidth = FindVisual<TextBox>(glyphEffects, box => AutomationProperties.GetName(box) == "加粗像素")!;
        var shadowBlur = FindVisual<TextBox>(glyphEffects, box => AutomationProperties.GetName(box) == "模糊半径")!;
        Check(styleMode.SelectedIndex == 0 && boldSwitch is { SelectedIndex: 1, IsEnabled: false } &&
              boldWidth is { Text: "1", IsReadOnly: true, IsVisible: true } &&
              shadowBlur is { Text: "2", IsReadOnly: true, IsVisible: false }, "Inherited glyphs display only the enabled font parameters as read-only");
        styleMode.SelectedIndex = 1;
        Check(first.Glyphs[0].UseCustomEffects &&
              first.Glyphs[0].Effects == FontEffects.Defaults.Resolve(first.Settings.Effects) &&
              boldSwitch.IsEnabled && !boldWidth.IsReadOnly && !shadowBlur.IsReadOnly,
            "The single customization control copies the current font and enables every parameter");
        boldWidth.Text = "3";
        ((StyleInspector)glyphEffects.Content).CommitPending();
        boldSwitch.SelectedIndex = 0;
        shadowBlur.Text = "5";
        ((StyleInspector)glyphEffects.Content).CommitPending();
        Check(first.Glyphs[0].Effects is { Bold: { Enabled: false, Width: 3 }, Shadow: { Enabled: false, Blur: 5 } },
            "Custom parameters are editable and retained while an effect is off");
        styleMode.SelectedIndex = 0;
        Check(!first.Glyphs[0].UseCustomEffects && boldWidth.IsReadOnly && boldWidth.Text == "1" && shadowBlur.Text == "2",
            "Returning to inheritance displays the live font values");
        ChooseMenuItem(owner, "EditMenu", 0);
        Check(styleMode.SelectedIndex == 1 && boldWidth.Text == "3" && shadowBlur.Text == "5", "Undo restores the previous custom style");
        ChooseMenuItem(owner, "EditMenu", 1);
        Check(styleMode.SelectedIndex == 0 && boldWidth.Text == "1", "Redo restores inheritance");
        styleMode.SelectedIndex = 1;
        Check(boldWidth.Text == "3" && boldSwitch.SelectedIndex == 0 && shadowBlur.Text == "5",
            "Re-entering custom mode restores the saved effect parameters and switches");
        CheckInspectorThemes(owner, directory, "glyph-custom-effects", ["FontGlyphSplitter", "GlyphCharacter", "GlyphProperties"], minimumSize: true);
        styleMode.SelectedIndex = 0;
        CheckInspectorThemes(owner, directory, "glyph-effects", ["FontsList", "GlyphCharacter", "GlyphProperties"], minimumSize: true);
        var glyphScroll = Ui<ScrollViewer>("GlyphProperties");
        glyphScroll.ScrollToBottom();
        owner.UpdateLayout();
        var shadowSwitch = Choice(glyphEffects, "阴影开关");
        Check(shadowSwitch.TranslatePoint(new Point(0, shadowSwitch.ActualHeight), glyphScroll).Y <= glyphScroll.ActualHeight + 1,
            "The final inherited effect state is reachable in the glyph inspector");

        WaitForUi(owner, () => owner.ExportFontsAsync(second.Id));
        var output = project.ExportDirectory!;
        Check(Directory.GetFiles(output, "*.fnt").Length == 1 && Directory.GetFiles(output, "*.png").Length == 1,
            "The single-font entry writes exactly one pair");
        var pair = Directory.GetFiles(output);
        var previous = pair.ToDictionary(path => path, File.ReadAllBytes);
        WaitForUi(owner, async () =>
        {
            var pending = owner.ExportFontsAsync();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            Window? prompt;
            while ((prompt = owner.OwnedWindows.OfType<Window>().FirstOrDefault(window => window.Title == "覆盖导出文件")) is null)
                await Task.Delay(15, timeout.Token);
            Check(FindVisual<Button>(prompt, button => button.IsCancel) is { IsDefault: true }, "Overwrite confirmation defaults to cancel");
            prompt.Close();
            await pending;
        });
        Check(status.Text.Contains("已取消导出") && Directory.GetFiles(output).Length == 2 &&
              previous.All(item => item.Value.SequenceEqual(File.ReadAllBytes(item.Key))), "Canceling overwrite leaves every existing pair unchanged");
        WaitForUi(owner, async () =>
        {
            var pending = owner.ExportFontsAsync();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            Window? prompt;
            while ((prompt = owner.OwnedWindows.OfType<Window>().FirstOrDefault(window => window.Title == "覆盖导出文件")) is null)
                await Task.Delay(15, timeout.Token);
            Click(FindVisual<Button>(prompt, button => Equals(button.Content, "替换并导出"))!);
            await pending;
        });
        Check(status.Text.Contains("已导出 2 个字体") && Directory.GetFiles(output, "*.fnt").Length == 2 &&
              Directory.GetFiles(output, "*.png").Length == 2, "Confirming the batch writes one pair for each font");

        images.SelectedIndex = 0;
        RunEditorDialog(owner, "移除原图", () => Click(Ui<Button>("RemoveImageButton")), dialog =>
        {
            Check(FindVisual<TextBlock>(dialog, text => text.Text.Contains("ArtFont") && text.Text.Contains(second.Settings.Name)) is not null,
                "Removing a shared source names both affected fonts");
            Click(FindVisual<Button>(dialog, button => Equals(button.Content, "移除"))!);
        });
        Check(images.Items.Count == 0 && glyphs.Items.Count == 0, "Removing a source clears its glyphs");
        ChooseMenuItem(owner, "EditMenu", 0);
        Check(images.Items.Count == 1 && glyphs.Items.Count == 1, "Undo restores the removed source and its glyphs");
        fonts.SelectedIndex = 1;
        Check(glyphs.Items.Count == 1, "Undo restores glyphs in the second font as well");
        var remove = fonts.ContextMenu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "删除字体…"));
        RunEditorDialog(owner, "删除字体", () => remove.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)), dialog =>
            Click(FindVisual<Button>(dialog, button => Equals(button.Content, "删除"))!));
        Check(fonts.Items.Count == 1 && images.Items.Count == 1, "Deleting a font retains its shared source");
        ChooseMenuItem(owner, "EditMenu", 0);
        Check(fonts.Items.Count == 2 && images.Items.Count == 1, "Font deletion is undoable");
        Console.WriteLine("PASS: multi-font editor, style inheritance, shared-source history, overwrite cancellation, and theme layouts.");

        T Ui<T>(string name) where T : FrameworkElement => (T)owner.FindName(name);
        static ComboBox Choice(FrameworkElement host, string name) =>
            FindVisual<ComboBox>(host, box => AutomationProperties.GetName(box) == name)!;
        static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    }

    private static void RunEditorDialog(MainWindow owner, string title, Action start, Action<Window> act)
    {
        var interaction = owner.Dispatcher.InvokeAsync(() =>
        {
            var dialog = owner.OwnedWindows.OfType<Window>().Single(window => window.Title == title);
            try { act(dialog); }
            finally
            {
                if (dialog.IsVisible)
                    dialog.Close();
            }
        }, DispatcherPriority.ApplicationIdle);
        start();
        interaction.Task.GetAwaiter().GetResult();
    }

    private static void CheckGlyphStyleMigration(string directory, SourceImage image)
    {
        var fontSettings = new FontSettings(Effects: new FontEffects(Bold: new BoldEffect(true, 4), Outline: new OutlineEffect(true, Width: 6)));
        var overrides = new FontEffects(Bold: new BoldEffect(false, 2));
        var glyph = new Glyph(Guid.NewGuid(), image.Entry.Id, image.FullBounds, 'A', Effects: overrides);
        var inherited = glyph with { Id = Guid.NewGuid(), Character = 'B', Effects = null };
        var path = Path.Combine(directory, "version-2-effects.artfont");
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            using (var manifest = zip.CreateEntry("project.json").Open())
                JsonSerializer.Serialize(manifest, new
                {
                    Version = 2,
                    Images = new[] { image.Entry },
                    Fonts = new[] { new FontState(Guid.NewGuid(), fontSettings, [glyph, inherited]) },
                }, new JsonSerializerOptions(JsonSerializerDefaults.Web));
            using var data = zip.CreateEntry($"images/{image.Entry.Id:N}").Open();
            data.Write(image.Original);
        }

        var project = ProjectStore.Open(path);
        var font = project.Fonts[0];
        var restored = font.Glyphs[0];
        var effective = FontEffects.Defaults.Resolve(fontSettings.Effects!.Resolve(overrides));
        Check(restored.UseCustomEffects && restored.Effects == effective &&
              new FontLayout(font).Glyphs[glyph.Id].Effects == effective &&
              !font.Glyphs[1].UseCustomEffects && font.Glyphs[1].Effects is null,
            "Version 2 keeps both the previous effective appearance and untouched inheritance");
        var parent = fontSettings.Effects with { Outline = new OutlineEffect(true, Width: 1) };
        font.Settings = fontSettings with { Effects = parent };
        Check(new FontLayout(font).Glyphs[glyph.Id].Effects == effective &&
              new FontLayout(font).Glyphs[inherited.Id].Effects == parent,
            "A migrated custom style is independent of later font edits");
        font.Glyphs[0] = restored with { UseCustomEffects = false };
        var saved = Path.Combine(directory, "saved-inherited-style.artfont");
        ProjectStore.Save(project, saved);
        var reopened = ProjectStore.Open(saved).Fonts[0];
        Check(reopened.Glyphs[0] is { UseCustomEffects: false } && reopened.Glyphs[0].Effects == effective &&
              new FontLayout(reopened).Glyphs[glyph.Id].Effects == parent, "Saving in inherited mode retains the inactive custom settings");
        reopened.Glyphs[0] = reopened.Glyphs[0] with { UseCustomEffects = true };
        Check(new FontLayout(reopened).Glyphs[glyph.Id].Effects == effective, "The reopened glyph can restore its entire custom style");
    }
}
