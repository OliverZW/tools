using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;

namespace ArtFont;

public partial class MainWindow
{
    private readonly ObservableCollection<Row> _fontRows = [];
    private readonly Dictionary<Guid, Row> _fontsById = [];
    private StyleInspector _fontEffects = null!;
    private StyleInspector _glyphEffects = null!;

    private void AttachFontControls()
    {
        FontsList.ItemsSource = _fontRows;
        EditorChrome.AttachMenu(AddFontButton, EditorChrome.Item("空白字体", AddFont_Click),
            EditorChrome.Item("从字体生成", GenerateFromFont_Click));
        FontOutputDirectory.ToolTip = "留空使用工程默认目录。" + FontExports.DirectoryHelp;
        var export = EditorChrome.Item("导出当前字体", async (_, _) =>
        {
            if (ActiveFont is { } font)
                await ExportFontsAsync(font.Id);
        });
        var remove = EditorChrome.Item("删除字体…", RemoveFont_Click, "Delete");
        AttachListMenu(FontsList, openOnEmpty: false,
            EditorChrome.Item("重命名字体", (_, _) => RenameFont(), "F2"), export, remove);
        FontsList.ContextMenu.Opened += (_, _) =>
        {
            export.IsEnabled = !_exporting && ActiveGlyphs.Any(glyph => !glyph.IsSpace);
            remove.IsEnabled = ActiveFont is not null;
        };

        FontEffectsHost.Content = _fontEffects = new StyleInspector(forGlyph: false);
        GlyphEffectsHost.Content = _glyphEffects = new StyleInspector(forGlyph: true);
        _fontEffects.Edited += (effects, _) =>
        {
            if (ActiveFont is not { } font)
                return;
            font.Settings = font.Settings with { Effects = effects };
            Changed("已更新字体样式。");
        };
        _glyphEffects.Edited += (effects, custom) =>
        {
            if (ActiveFont is not { } font || CurrentGlyph is not { IsSpace: false } glyph)
                return;
            font.Glyphs[font.Glyphs.IndexOf(glyph)] = glyph with { Effects = effects, UseCustomEffects = custom };
            Changed("已更新字形样式。");
        };
    }

    private void RefreshFontRows()
    {
        var rows = _project.Fonts.Select(font =>
        {
            var row = FindRow(_fontsById, font.Id);
            row.Update(font.Settings.Name, $"{font.Glyphs.Count} 字形", null);
            return row;
        }).ToArray();
        TrimRows(_fontsById, rows);
        SyncRows(_fontRows, rows);
        FontsHeading.Text = $"字体  {rows.Length}";
    }

    private void Fonts_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_updating && FontsList.SelectedItem is Row row && row.Id != ActiveFont?.Id)
        {
            CommitFocusedField();
            SelectFont(row.Id);
            RefreshDocument();
            FontsList.ScrollIntoView(row);
        }
    }

    private void Fonts_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject element &&
            ItemsControl.ContainerFromElement(FontsList, element) is ListBoxItem { IsSelected: true })
            ShowFontProperties();
    }

    private void ShowFontProperties()
    {
        if (ActiveFont is null || (_imageId is null && _glyphId is null))
            return;
        CommitFocusedField();
        _imageId = _glyphId = null;
        UpdateSelection();
    }

    private void SelectFont(Guid? id)
    {
        _fontId = id;
        _imageId = _glyphId = null;
        _updating = true;
        try
        {
            GlyphSearch.Clear();
            ClearFieldErrors();
            ResetSlicing();
            _inspectedSource = null;
            FontProperties.ScrollToTop();
        }
        finally { _updating = false; }
    }

    private void AddFont_Click(object sender, RoutedEventArgs e)
    {
        CommitFocusedField();
        var number = _project.Fonts.Count + 1;
        while (_project.Fonts.Any(font => FontNameEquals(font.Settings.Name, $"字体 {number}")))
            number++;
        var font = new FontFace(Guid.NewGuid()) { Settings = new FontSettings($"字体 {number}") };
        var first = _project.Fonts.Count == 0;
        _project.Fonts.Add(font);
        if (first && SelectedSource is not null)
            _fontId = font.Id;
        else
            SelectFont(font.Id);
        Changed($"已创建「{font.Settings.Name}」。");
    }

    private void GenerateFromFont_Click(object sender, RoutedEventArgs e)
    {
        CommitFocusedField();
        var project = _project;
        var dialog = new BuiltinFontWindow(this);
        if (dialog.ShowDialog() != true || dialog.Result is not { } generated || !ReferenceEquals(_project, project))
            return;

        var font = generated.Font;
        var family = font.Settings.Name;
        var name = family;
        for (var number = 2; _project.Fonts.Any(existing => FontNameEquals(existing.Settings.Name, name)); number++)
            name = $"{family} {number}";
        font.Settings = font.Settings with { Name = name };
        var image = generated.Image with { Entry = generated.Image.Entry with { Name = name + ".png" } };
        _project.Images.Add(image);
        _project.Fonts.Add(font);
        SelectFont(font.Id);
        _imageId = image.Entry.Id;
        _glyphId = font.Glyphs.First(glyph => !glyph.IsSpace).Id;
        Changed($"已生成「{name}」，共 {font.Glyphs.Count} 个字形。");
    }

    private void BuiltinFontLicenses_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var licenses = BuiltinTypeface.All.Select(font =>
            {
                var copyrights = string.Join("\n", font.Load().Copyrights.Values.Distinct());
                return $"{font.Name}\n{copyrights}\n\n{font.ReadLicense()}";
            });
            NoticeWindow.Info(this, "内置字体许可", string.Join("\n\n", licenses));
        }
        catch (Exception error) when (FontExports.IsExportError(error))
        {
            ShowError("读取内置字体许可失败", error.Message);
        }
    }

    private void RenameFont()
    {
        if (ActiveFont is null)
            return;
        ShowFontProperties();
        FontProperties.ScrollToTop();
        FontName.Focus();
        FontName.SelectAll();
    }

    private void RemoveFont_Click(object sender, RoutedEventArgs e)
    {
        if (ActiveFont is not { } font)
            return;
        CommitFocusedField();
        if (NoticeWindow.Ask(this, "删除字体", $"删除「{font.Settings.Name}」及其 {font.Glyphs.Count} 个字形？此操作可撤销。",
                "删除", confirmByDefault: false) != true)
            return;
        var index = _project.Fonts.IndexOf(font);
        var source = SelectedSource?.Entry.Id;
        _project.Fonts.RemoveAt(index);
        if (_project.Fonts.Count == 0)
        {
            SelectFont(null);
            _imageId = source;
        }
        else
            SelectFont(_project.Fonts[Math.Min(index, _project.Fonts.Count - 1)].Id);
        Changed($"已删除「{font.Settings.Name}」。");
    }

    private static bool FontNameEquals(string left, string right) =>
        string.Equals(left.Trim(), right.Trim(), StringComparison.OrdinalIgnoreCase);

    private void UpdateFontControls(Glyph? glyph)
    {
        var font = ActiveFont;
        _fontEffects.Load(font?.Id, font?.Settings.Effects);
        _glyphEffects.Load(glyph?.Id, glyph?.Effects, font?.Settings.Effects, glyph?.UseCustomEffects == true);
        GlyphEffectsHost.Visibility = glyph is { IsSpace: false } ? Visibility.Visible : Visibility.Collapsed;

        var output = font?.Settings.Output;
        UseCustomOutput.IsChecked = output?.Custom == true;
        CustomOutputFields.Visibility = output?.Custom == true ? Visibility.Visible : Visibility.Collapsed;
        SetFieldText(FontOutputDirectory, output?.Directory ?? "");
        SetFieldText(FontOutputPrefix, output?.Prefix ?? "");
    }

    private void FontOutput_Changed(object sender, RoutedEventArgs e)
    {
        if (!_ready || _updating || ActiveFont is not { } font)
            return;
        var output = font.Settings.Output ?? new FontOutput();
        SetFontOutput(font, output with { Custom = UseCustomOutput.IsChecked == true });
    }

    private void CommitFontOutput(TextBox field)
    {
        if (!_ready || _updating || ActiveFont is not { Settings.Output: { Custom: true } output } font)
            return;
        var value = FontExports.OptionalText(field.Text);
        SetFontOutput(font, field.Tag is "output-dir" ? output with { Directory = value } : output with { Prefix = value });
    }

    private void SetFontOutput(FontFace font, FontOutput output)
    {
        if (output == font.Settings.Output)
            return;
        font.Settings = font.Settings with { Output = output };
        Changed("已更新字体导出设置。");
    }

    private void BrowseFontOutput_Click(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFolderDialog { Title = "选择字体导出目录" };
        if (System.IO.Directory.Exists(FontOutputDirectory.Text))
            picker.InitialDirectory = FontOutputDirectory.Text;
        if (picker.ShowDialog(this) == true)
        {
            FontOutputDirectory.Text = picker.FolderName;
            CommitFontOutput(FontOutputDirectory);
        }
    }
}
