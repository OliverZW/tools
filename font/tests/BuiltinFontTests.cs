using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ArtFont;

internal static partial class Program
{
    private static FontProject CreateProjectWithFont(string? exportDirectory = null)
    {
        var project = new FontProject { ExportDirectory = exportDirectory };
        project.Fonts.Add(new FontFace(Guid.NewGuid()));
        return project;
    }

    private static void ChooseFontMenu(MainWindow owner, string label)
    {
        var button = (Button)owner.FindName("AddFontButton");
        var item = button.ContextMenu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, label));
        item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
    }

    private static void CheckEmptyFontProject(MainWindow owner, string directory)
    {
        var project = new FontProject();
        owner.SwitchDocument(project, null);
        var fonts = Ui<ListBox>("FontsList");
        var glyphs = Ui<ListBox>("GlyphsList");
        var images = Ui<ListBox>("ImagesList");
        var generate = Ui<Button>("GenerateGlyphs");
        var fontExport = (MenuItem)Ui<MenuItem>("ExportMenu").Items[0];
        Check(fonts.Items.Count == 0 && Ui<TextBlock>("NoFontProperties").IsVisible &&
              !Ui<Button>("BatchButton").IsEnabled && !fontExport.IsEnabled && !Ui<TextBox>("PreviewText").IsEnabled,
            "A new empty project disables font operations and shows how to add a font");
        CheckInspectorThemes(owner, directory, "empty-font", ["FontsList", "NoFontProperties", "AddFontButton"], minimumSize: true);

        var (sheet, bounds) = BuildDigitSheet();
        var first = Path.Combine(directory, "empty-original-1.png");
        var second = Path.Combine(directory, "empty-original-2.png");
        File.WriteAllBytes(first, sheet);
        File.WriteAllBytes(second, EffectSource().Original);
        owner.Import([first, second]);
        Check(project.Fonts.Count == 0 && glyphs.Items.Count == 0 && images.Items.Count == 2 && !generate.IsEnabled &&
              Ui<TextBlock>("FontNeeded").IsVisible, "Batch import without an active font only adds its source images");
        var emptyFile = Path.Combine(directory, "empty-font.artfont");
        ProjectStore.Save(project, emptyFile);
        var reopened = ProjectStore.Open(emptyFile);
        Check(reopened.Fonts.Count == 0 && reopened.Images.Count == 2, "An empty font list saves and opens with its source images");
        owner.SwitchDocument(reopened, emptyFile);

        WaitForUi(owner, () => owner.DetectSmartAsync());
        owner.CommitCanvasRegion(bounds[0] with { Width = bounds[0].Width - 1 }, null);
        var slices = Ui<ListBox>("SmartSlices");
        var count = bounds.Length + 1;
        Check(slices.Items.Count == count && !generate.IsEnabled, "Smart boxes remain editable without a font");
        var pngDirectory = Directory.CreateDirectory(Path.Combine(directory, "empty-font-slices")).FullName;
        WaitForUi(owner, () => owner.ExportSmartSlicesAsync(selectedOnly: false, pngDirectory));
        Check(Directory.GetFiles(pngDirectory, "*.png").Length == count, "Smart PNG export is available in an empty font project");
        ChooseFontMenu(owner, "空白字体");
        Check(fonts.Items.Count == 1 && images.SelectedIndex == 0 && slices.Items.Count == count && generate.IsEnabled,
            "Adding the first blank font preserves its selected source and draft boxes");
        generate.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(glyphs.Items.Count == count && fontExport.IsEnabled, "The existing boxes generate glyphs into the first font");

        var remove = fonts.ContextMenu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "删除字体…"));
        RunEditorDialog(owner, "删除字体", () => remove.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)), dialog =>
            FindVisual<Button>(dialog, button => Equals(button.Content, "删除"))!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)));
        owner.UpdateLayout();
        Check(fonts.Items.Count == 0 && images.Items.Count == 2 && glyphs.Items.Count == 0 &&
              !fontExport.IsEnabled && Ui<FontPreview>("Preview").ActualWidth == 0 && Ui<TextBox>("FontName").Text == "",
            "Deleting the last font clears its state but retains the project sources");
        ChooseMenuItem(owner, "EditMenu", 0);
        Check(fonts.Items.Count == 1 && glyphs.Items.Count == count, "Undo restores the last font and its glyphs");
        ChooseMenuItem(owner, "EditMenu", 1);
        Check(fonts.Items.Count == 0 && images.Items.Count == 2, "Redo returns to the empty font list");
        Console.WriteLine("PASS: empty font projects, original slicing, first-font creation and last-font history.");

        T Ui<T>(string name) where T : FrameworkElement => (T)owner.FindName(name);
    }

    private static void CheckBuiltinFonts(MainWindow owner, string directory)
    {
        var noto = BuiltinTypeface.All[0];
        var bungee = BuiltinTypeface.All[1];
        Check(BuiltinTypeface.All.Count == 6 && BuiltinTypeface.All.All(font => font.ReadLicense().Contains("Open Font License") &&
            font.Load().Copyrights.Count > 0), "All embedded files include copyright metadata and their supplied OFL text");
        var bungeeSelection = BuiltinFontGenerator.ReadCharacters(bungee.Load(), "9中A😀A");
        Check(bungeeSelection.Characters.SequenceEqual(new[] { '9', 'A' }) &&
              bungeeSelection.Error is { } unsupported && unsupported.Contains("U+4E2D") && unsupported.Contains("U+1F600"),
            "Missing glyphs and unsupported supplementary characters are reported before generation");

        var generated = BuiltinFontGenerator.GenerateAsync(noto, 48, "中Ag \n中\t!").GetAwaiter().GetResult();
        var glyphs = generated.Font.Glyphs;
        Check(glyphs.Select(glyph => glyph.Character).SequenceEqual(new char?[] { '中', 'A', 'g', ' ', '!' }),
            "Input preserves first character order, binds glyphs once, ignores separators and includes a real space");
        var layout = new FontLayout(generated.Font);
        var capital = glyphs[1];
        var descender = glyphs[2];
        var space = glyphs[3];
        var capitalLayout = layout.Glyphs[capital.Id];
        var descenderLayout = layout.Glyphs[descender.Id];
        Check(layout.Metrics.Size == 48 && capitalLayout.YOffset + capital.Bounds.Height == layout.Metrics.Baseline &&
              descenderLayout.YOffset + descender.Bounds.Height > layout.Metrics.Baseline &&
              space.IsSpace && layout.Glyphs[space.Id].Advance == space.SourceMetrics!.Advance,
            "Generated glyphs preserve descenders, the source baseline and the actual advance of a space");
        var pixels = Raster(generated.Image.Bitmap, capital.Bounds);
        Check(pixels.Where((_, index) => index % 4 == 3).Any(alpha => alpha > 0) && pixels.Where((_, index) => index % 4 == 3).Contains((byte)0),
            "The source page stores antialiased glyphs on transparency");

        generated.Font.Settings = generated.Font.Settings with { Effects = new FontEffects(Bold: new BoldEffect(true)) };
        var project = new FontProject();
        project.Fonts.Add(generated.Font);
        project.Images.Add(generated.Image);
        var projectPath = Path.Combine(directory, "generated-font.artfont");
        ProjectStore.Save(project, projectPath);
        var reopened = ProjectStore.Open(projectPath);
        var face = reopened.Fonts.Single();
        var image = reopened.Images.Single();
        Check(face.Settings == generated.Font.Settings && face.Glyphs.SequenceEqual(generated.Font.Glyphs) &&
              image.Original.SequenceEqual(generated.Image.Original), "The generated project reopens from stored pixels and source metrics");
        var prepared = BitmapFontExporter.Prepare(face, reopened.Images.ToDictionary(source => source.Entry.Id));
        var export = Path.Combine(directory, "generated-font.fnt");
        BitmapFontExporter.Export(prepared, export, overwrite: false);
        var styled = prepared.Layout.Glyphs[capital.Id];
        var exported = File.ReadLines(export).Single(line => line.StartsWith("char id=65 ", StringComparison.Ordinal));
        var exportCrop = new Crop(Field(exported, "x"), Field(exported, "y"), Field(exported, "width"), Field(exported, "height"));
        var exportImage = SourceImage.ReadFile(Path.ChangeExtension(export, ".png"));
        var preview = new FontPreview();
        Check(preview.Show(face, reopened.Images, prepared.Layout, "A") == "", "Generated glyphs preview without a missing-character warning");
        preview.Measure(new Size(preview.Width, preview.Height));
        preview.Arrange(new Rect(0, 0, preview.Width, preview.Height));
        var displayed = (BitmapSource)VisualTreeHelper.GetDrawing(preview).Children.OfType<ImageDrawing>().Single().ImageSource;
        Check(Raster(displayed, new Crop(0, 0, displayed.PixelWidth, displayed.PixelHeight)).SequenceEqual(Raster(exportImage.Bitmap, exportCrop)) &&
              styled.Advance == capitalLayout.Advance + 2 && Field(exported, "xadvance") == styled.Advance &&
              Field(exported, "yoffset") == styled.YOffset, "Generated glyphs use the same styled pixels and metrics in preview and export");

        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        Throws<OperationCanceledException>(() => BuiltinFontGenerator.GenerateAsync(noto, 48, "中", canceled.Token).GetAwaiter().GetResult(),
            "A canceled generator returns no project changes");
        CheckFontSourcesAndCharacters(directory);
        owner.SwitchDocument(new FontProject(), null);
        RunGenerator(cancel: true);
        Check(((ListBox)owner.FindName("FontsList")).Items.Count == 0, "Canceling the generator window leaves an empty project");
        RunGenerator(cancel: false);
        var fontList = (ListBox)owner.FindName("FontsList");
        var glyphList = (ListBox)owner.FindName("GlyphsList");
        var imageList = (ListBox)owner.FindName("ImagesList");
        Check(fontList.Items.Count == 1 && glyphList.Items.Count == 10 && imageList.Items.Count == 1, "The number preset creates a complete font and source page");
        ChooseMenuItem(owner, "EditMenu", 0);
        Check(fontList.Items.Count == 0 && imageList.Items.Count == 0, "Undo removes the entire generation transaction");
        ChooseMenuItem(owner, "EditMenu", 1);
        Check(fontList.Items.Count == 1 && imageList.Items.Count == 1, "Redo restores the whole generated font and its source");
        Console.WriteLine("PASS: built-in font generation, cancellation, portable metrics and matching Cocos pixels.");

        void RunGenerator(bool cancel)
        {
            var interaction = owner.Dispatcher.InvokeAsync(async () =>
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                BuiltinFontWindow? dialog;
                while ((dialog = owner.OwnedWindows.OfType<BuiltinFontWindow>().FirstOrDefault(item => item.IsVisible)) is null)
                    await Task.Delay(15, timeout.Token);
                try
                {
                    var fonts = FindVisual<ComboBox>(dialog, box => AutomationProperties.GetName(box) == "内置字库（可免费商用）")!;
                    fonts.SelectedIndex = 1;
                    var size = FindVisual<TextBox>(dialog, box => AutomationProperties.GetName(box) == "字号 (px)")!;
                    var chars = FindVisual<TextBox>(dialog, box => AutomationProperties.GetName(box) == "生成字符")!;
                    var go = FindVisual<Button>(dialog, button => Equals(button.Content, "生成字体"))!;
                    Check(size.Text == "48" && !go.IsEnabled, "The generation dialog starts at 48px and waits for input");
                    if (!cancel)
                    {
                        var source = FindVisual<ComboBox>(dialog, box => AutomationProperties.GetName(box) == "字体来源")!;
                        var family = FindVisual<ComboBox>(dialog, box => AutomationProperties.GetName(box) == "字体族")!;
                        var styles = FindVisual<ComboBox>(dialog, box => AutomationProperties.GetName(box) == "字重与样式")!;
                        chars.Text = "Az";
                        size.Text = "32";
                        source.SelectedIndex = 2;
                        while (!styles.Items.OfType<FontSource>().Any(face => face.Name.Contains("Bold", StringComparison.Ordinal)))
                            await Task.Delay(15, timeout.Token);
                        styles.SelectedItem = styles.Items.OfType<FontSource>().First(face => face.Name.Contains("Bold", StringComparison.Ordinal));
                        while (!go.IsEnabled)
                            await Task.Delay(15, timeout.Token);
                        dialog.UpdateLayout();
                        Check(FindVisual<TextBox>(dialog, box => AutomationProperties.GetName(box) == "搜索系统字体") is null &&
                              family.Items.Count > 1 && Math.Abs(family.ActualWidth - styles.ActualWidth) < 1 &&
                              chars.Text == "Az" && size.Text == "32", "The full-width system font picker preserves characters and size when choosing a style");
                        Capture(dialog, Path.Combine(directory, "system-font-dark-100.png"));
                        var appearance = ((App)Application.Current).Appearance;
                        Check(appearance.Select(Theme.Light), "The system font picker follows the light theme");
                        Capture(dialog, Path.Combine(directory, "system-font-light-125.png"), 120);
                        Check(appearance.Select(Theme.Dark), "The system font picker returns to dark");
                        source.SelectedIndex = 0;
                        size.Text = "48";
                    }
                    chars.Text = "中A";
                    while (FindVisual<TextBlock>(dialog, block => block.Text.Contains("U+4E2D")) is null)
                        await Task.Delay(15, timeout.Token);
                    Check(!go.IsEnabled && FindVisual<TextBlock>(dialog, block => block.Text.Contains("U+4E2D")) is not null,
                        "The dialog displays specific missing characters");
                    FindVisual<Button>(dialog, button => Equals(button.Content, "数字"))!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Check(go.IsEnabled && FindVisual<Image>(dialog)?.Source is DrawingImage, "The numeric preset updates the selected typeface sample");
                    if (!cancel)
                    {
                        var appearance = ((App)Application.Current).Appearance;
                        Check(appearance.Select(Theme.Light), "The generation dialog follows the light theme");
                        chars.Text += "\n";
                        Capture(dialog, Path.Combine(directory, "builtin-dialog-light-125.png"), 120);
                        Check(appearance.Select(Theme.Dark), "The generation dialog follows the dark theme");
                        chars.Text = chars.Text.TrimEnd('\n');
                        Capture(dialog, Path.Combine(directory, "builtin-dialog-dark-100.png"));
                    }
                    go.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    if (cancel)
                        return;
                    while (dialog.IsVisible)
                        await Task.Delay(15, timeout.Token);
                }
                finally
                {
                    if (dialog.IsVisible)
                        dialog.Close();
                }
            }, DispatcherPriority.ApplicationIdle).Task.Unwrap();
            ChooseFontMenu(owner, "从字体生成");
            WaitForUi(owner, () => interaction);
        }

        static byte[] Raster(BitmapSource bitmap, Crop crop)
        {
            var row = crop.Width * 4;
            var output = new byte[row * crop.Height];
            bitmap.CopyPixels(crop.ToPixels(), output, row, 0);
            return output;
        }
    }

    private static void CheckFontSourcesAndCharacters(string directory)
    {
        var textPath = Path.Combine(directory, "文字库.txt");
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        foreach (var (encoding, gb18030) in new (Encoding Encoding, bool Gb18030)[]
                 { (new UTF8Encoding(false), false), (new UTF8Encoding(true), false),
                   (Encoding.Unicode, false), (Encoding.BigEndianUnicode, false), (Encoding.GetEncoding("GB18030"), true) })
        {
            File.WriteAllText(textPath, "中A，\n中\tAg ", encoding);
            if (gb18030)
                Throws<DecoderFallbackException>(() => CharacterFile.Read(textPath, false, default), "Invalid UTF-8 requires explicit GB18030");
            Check(CharacterFile.Read(textPath, gb18030, default) == "中A，g ", "TXT decodes Chinese, preserves spaces and punctuation, and deduplicates in order");
        }
        File.WriteAllText(textPath, "更新");
        Check(CharacterFile.Read(textPath, false, default) == "更新", "Reimport reads the updated text file");

        foreach (var builtin in new[] { BuiltinTypeface.All[0], BuiltinTypeface.All[1] })
        {
            var fontPath = Path.Combine(directory, "字体 # 样式" + Path.GetExtension(builtin.FileName));
            using (var font = Application.GetResourceStream(builtin.Source.Location).Stream)
            using (var copy = File.Create(fontPath))
                font.CopyTo(copy);
            var face = FontSource.FromFile(fontPath, default).Single();
            var characters = builtin.Name.StartsWith("Noto", StringComparison.Ordinal) ? "Ag " : "AZ ";
            var generated = BuiltinFontGenerator.GenerateAsync(face, 32, characters).GetAwaiter().GetResult();
            var project = new FontProject();
            project.Images.Add(generated.Image);
            project.Fonts.Add(generated.Font);
            var projectPath = fontPath + ".artfont";
            ProjectStore.Save(project, projectPath);
            File.Delete(fontPath);
            var reopened = ProjectStore.Open(projectPath);
            Check(reopened.Fonts[0].Glyphs.Select(glyph => glyph.Character).SequenceEqual(characters.Select(character => (char?)character)) &&
                  reopened.Images.Single().Original.SequenceEqual(generated.Image.Original),
                "A font generated from a lone external file saves its independently usable pixels and metrics");
        }
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var collection = Path.Combine(windows, "Fonts", "cambria.ttc");
        if (File.Exists(collection))
        {
            var fileFaces = FontSource.FromFile(collection, default);
            Check(fileFaces.Length >= 2 && fileFaces.Select(face => face.Name).Distinct().Count() >= 2 &&
                  fileFaces.Select(face => face.Load().FontUri.AbsoluteUri).Distinct().Count() == fileFaces.Length, "TTC exposes multiple independently loadable faces");
        }
        var systemFaces = FontSource.FromFamily(new FontFamily("Segoe UI"), default);
        Check(systemFaces.Length >= 2 && systemFaces.Any(face => face.Load().Weight == FontWeights.Bold),
            "System font selection exposes installed weights");
        var invalid = Path.Combine(directory, "broken.ttf");
        File.WriteAllBytes(invalid, [1, 2, 3]);
        Throws<EndOfStreamException>(() => FontSource.FromFile(invalid, default), "Corrupt local fonts are rejected");
    }
}
