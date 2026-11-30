using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using ArtFont;

internal static partial class Program
{
    private static void CheckLibrarySplitters(MainWindow owner, string directory)
    {
        var project = CreateProjectWithFont();
        var (sheet, cells) = BuildDigitSheet();
        var source = SourceImage.Read(new ImageEntry(Guid.NewGuid(), "splitter.png"), sheet);
        project.Images.Add(source);
        foreach (var bounds in cells)
            project.Fonts[0].Glyphs.Add(new Glyph(Guid.NewGuid(), source.Entry.Id, bounds, null));
        for (var index = 1; index <= 10; index++)
            project.Fonts.Add(new FontFace(Guid.NewGuid()) { Settings = new FontSettings($"字体 {index}") });
        owner.SwitchDocument(project, null);
        owner.Width = owner.MinWidth;
        owner.Height = owner.MinHeight;
        owner.UpdateLayout();

        var libraries = ((App)Application.Current).LibraryLayoutPath;
        var outer = Ui<GridSplitter>("LibrarySplitter");
        var inner = Ui<GridSplitter>("FontGlyphSplitter");
        var images = Ui<RowDefinition>("ImagesRow");
        var fonts = Ui<RowDefinition>("FontsRow");
        var glyphs = Ui<RowDefinition>("GlyphsRow");
        var startImages = images.ActualHeight;
        var startFonts = fonts.ActualHeight;
        Drag(outer, 22);
        Check(images.ActualHeight > startImages, "The original divider resizes the original list");
        var adjustedImages = images.ActualHeight;
        var beforeInner = fonts.ActualHeight;
        Drag(inner, 23);
        Check(fonts.ActualHeight > beforeInner && Math.Abs(images.ActualHeight - adjustedImages) < 1,
            "Dragging the new divider resizes only the font and glyph panels");
        var beforeKey = fonts.ActualHeight;
        var presentation = PresentationSource.FromVisual(inner)!;
        inner.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, presentation, 0, Key.Up) { RoutedEvent = Keyboard.KeyDownEvent });
        inner.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, presentation, 0, Key.Up) { RoutedEvent = Keyboard.KeyUpEvent });
        owner.UpdateLayout();
        Check(fonts.ActualHeight < beforeKey, "The font and glyph divider responds to the Up key");
        Drag(inner, -1000);
        Check(fonts.ActualHeight >= fonts.MinHeight - 1 && Ui<ListBox>("FontsList").ActualHeight >= 30, "The font panel keeps a visible row at minimum height");
        Drag(inner, 1000);
        Check(glyphs.ActualHeight >= glyphs.MinHeight - 1 && Ui<ListBox>("GlyphsList").ActualHeight >= 47,
            "The glyph panel keeps a visible row at minimum height");
        Drag(inner, (startFonts - fonts.ActualHeight) / 2);

        var fontsScroll = FindVisual<ScrollViewer>(Ui<ListBox>("FontsList"))!;
        var glyphsScroll = FindVisual<ScrollViewer>(Ui<ListBox>("GlyphsList"))!;
        fontsScroll.LineDown();
        owner.UpdateLayout();
        Check(fontsScroll.VerticalOffset > 0 && glyphsScroll.VerticalOffset == 0, "Font scrolling leaves the glyph list in place");
        glyphsScroll.LineDown();
        owner.UpdateLayout();
        Check(glyphsScroll.VerticalOffset > 0, "The glyph list scrolls vertically on its own");

        var ratios = File.ReadAllLines(libraries).Select(value => double.Parse(value, CultureInfo.InvariantCulture)).ToArray();
        var restored = new MainWindow();
        try
        {
            var restoredImages = (RowDefinition)restored.FindName("ImagesRow");
            var restoredFonts = (RowDefinition)restored.FindName("FontsRow");
            Check(ratios.Length == 2 && restoredImages.Height.Value == ratios[0] && restoredFonts.Height.Value == ratios[1],
                "A new editor window restores both independent proportions");
        }
        finally { restored.Close(); }

        CheckInspectorThemes(owner, directory, "resized-library",
            ["LibrarySplitter", "FontGlyphSplitter", "FontsList", "AddFontButton", "GlyphsList", "BatchButton"], minimumSize: true);
        Console.WriteLine("PASS: independent library resizing, scrolling, and saved proportions.");

        T Ui<T>(string name) where T : class => (T)owner.FindName(name);
        void Drag(GridSplitter splitter, double distance)
        {
            splitter.RaiseEvent(new DragStartedEventArgs(0, 0) { RoutedEvent = Thumb.DragStartedEvent });
            splitter.RaiseEvent(new DragDeltaEventArgs(0, distance) { RoutedEvent = Thumb.DragDeltaEvent });
            splitter.RaiseEvent(new DragCompletedEventArgs(0, distance, false) { RoutedEvent = Thumb.DragCompletedEvent });
            owner.UpdateLayout();
        }
    }

    private static void CheckPartialBatch(MainWindow owner)
    {
        var project = CreateProjectWithFont();
        var (sheet, cells) = BuildDigitSheet();
        var source = SourceImage.Read(new ImageEntry(Guid.NewGuid(), "batch.png"), sheet);
        project.Images.Add(source);
        var font = project.Fonts[0];
        font.Glyphs.Add(new Glyph(Guid.NewGuid(), source.Entry.Id, cells[0], 'A'));
        font.Glyphs.Add(new Glyph(Guid.NewGuid(), source.Entry.Id, cells[1], null));
        font.Glyphs.Add(new Glyph(Guid.NewGuid(), source.Entry.Id, cells[2], null));
        font.Glyphs.Add(new Glyph(Guid.NewGuid(), source.Entry.Id, cells[3], 'Z'));
        font.Glyphs.Add(new Glyph(Guid.NewGuid(), null, default, ' '));
        owner.SwitchDocument(project, null);
        RunBatch((dialog, input, apply) =>
        {
            Check(FindVisual<CheckBox>(dialog)!.IsChecked == true && !apply.IsEnabled, "Partial binding starts with the unassigned glyphs");
            foreach (var text in new[] { "A", "BB", "B ", "BCD", "😀" })
            {
                input.Text = text;
                Check(!apply.IsEnabled, $"Invalid partial text rejected: {text}");
            }
            input.Text = "B";
            Check(apply.IsEnabled &&
                  FindVisual<TextBlock>(dialog, block => block.Text.Contains("已输入 1 个字符 · 可绑定 2 个字形")) is not null,
                "A single valid character can be applied to a larger batch");
            apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        });
        Check(font.Glyphs.Select(glyph => glyph.Character).SequenceEqual(new char?[] { 'A', 'B', null, 'Z', ' ' }),
            "Partial binding applies to the first eligible glyph only");
        RunBatch((dialog, input, apply) =>
        {
            var unassigned = FindVisual<CheckBox>(dialog)!;
            unassigned.IsChecked = false;
            input.Text = "B";
            Check(!apply.IsEnabled, "A partial overwrite cannot introduce a duplicate with the untouched suffix");
            unassigned.IsChecked = true;
            input.Text = "C";
            Check(apply.IsEnabled, "Reopening the dialog can bind the remaining glyph");
            apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        });
        Check(font.Glyphs.Select(glyph => glyph.Character).SequenceEqual(new char?[] { 'A', 'B', 'C', 'Z', ' ' }),
            "The second pass continues with the next unassigned glyph");
        ChooseMenuItem(owner, "EditMenu", 0);
        var rows = (ListBox)owner.FindName("GlyphsList");
        rows.SelectedIndex = 2;
        Check(((TextBox)owner.FindName("GlyphCharacter")).Text == "", "Undo restores only the latest batch");
        rows.SelectedIndex = 1;
        Check(((TextBox)owner.FindName("GlyphCharacter")).Text == "B", "Undo retains the earlier partial batch");
        Console.WriteLine("PASS: partial batch binding, duplicate checks, and history.");

        void RunBatch(Action<Window, TextBox, Button> test) => RunEditorDialog(owner, "批量绑字",
            () => ((Button)owner.FindName("BatchButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent)), dialog =>
                test(dialog, FindVisual<TextBox>(dialog, control => AutomationProperties.GetName(control) == "批量绑定字符")!,
                    FindVisual<Button>(dialog, button => Equals(button.Content, "应用绑定"))!));
    }
}
