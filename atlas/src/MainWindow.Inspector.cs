using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using System.Xml;

namespace AtlasEditor;

public partial class MainWindow
{
    private readonly DispatcherTimer _inspectorTimer = new() { Interval = TimeSpan.FromMilliseconds(350) };
    private Guid _atlasFormId;
    private Guid? _spriteFormId;
    private bool _atlasDraft;
    private bool _spriteDraft;
    private bool _committingInspector;
    private bool _applyingSpriteDraft;
    private int _shownSelectionCount;
    private Area _shownTextureBounds;

    private void WireInspectorEdits()
    {
        _inspectorTimer.Tick += (_, _) => ApplyPendingInspectorEdits();
        WireTextEdits(false, AtlasNameBox, MaxWidthBox, MaxHeightBox, GapBox, MarginBox, ExtrudeBox,
            AtlasExportDirectoryBox, AtlasExportPrefixBox);
        WireTextEdits(true, SpriteNameBox, CropX, CropY, CropW, CropH);
        foreach (var box in new[] { PotBox, SquareBox, PagesBox, RotateBox })
            WireToggle(box, false);
        AtlasExportModeBox.SelectionChanged += (_, _) =>
        {
            AtlasExportFields.Visibility = AtlasExportModeBox.SelectedIndex == 1 ? Visibility.Visible : Visibility.Collapsed;
            MarkInspectorEdit(sprite: false, immediately: true);
        };
        TrimBox.SelectionChanged += (_, _) => MarkInspectorEdit(sprite: true, immediately: true);
    }

    private void WireTextEdits(bool sprite, params TextBox[] fields)
    {
        foreach (var field in fields)
        {
            field.TextChanged += (_, _) => MarkInspectorEdit(sprite, immediately: false);
            field.LostKeyboardFocus += (_, _) => ApplyPendingInspectorEdits();
            field.PreviewKeyDown += (_, e) =>
            {
                if (e.Key != Key.Enter)
                    return;
                ApplyPendingInspectorEdits();
                e.Handled = true;
            };
        }
    }

    private void WireToggle(CheckBox box, bool sprite)
    {
        box.Checked += (_, _) => MarkInspectorEdit(sprite, immediately: true);
        box.Unchecked += (_, _) => MarkInspectorEdit(sprite, immediately: true);
    }

    private void MarkInspectorEdit(bool sprite, bool immediately)
    {
        if (!_ready || _updating || _committingInspector || _operation is not null || ActiveFolder is null)
            return;
        if (sprite)
        {
            if (Selected is not { } selected || selected.Id != _spriteFormId)
                return;
            _spriteDraft = true;
        }
        else
            _atlasDraft = _atlasFormId == _activeFolderId;
        _inspectorTimer.Stop();
        if (immediately)
            ApplyPendingInspectorEdits();
        else
            _inspectorTimer.Start();
    }

    private void ClearInspectorDrafts()
    {
        _inspectorTimer.Stop();
        _atlasDraft = _spriteDraft = false;
        AtlasEditError.Visibility = SpriteEditError.Visibility = Visibility.Collapsed;
    }

    private void ApplyPendingInspectorEdits()
    {
        if (_updating || _committingInspector || _operation is not null)
            return;
        _inspectorTimer.Stop();
        _committingInspector = true;
        try
        {
            if (_atlasDraft && _atlasFormId == _activeFolderId && ActiveFolder is not null)
                ApplyAtlasDraft();
            if (_spriteDraft && Selected is { } sprite && sprite.Id == _spriteFormId)
            {
                _applyingSpriteDraft = true;
                ApplySpriteDraft(sprite);
            }
        }
        finally { _committingInspector = _applyingSpriteDraft = false; }
    }

    private void ApplyAtlasDraft()
    {
        try
        {
            var name = AtlasNameBox.Text.Trim();
            ValidateFolderName(name, _activeFolderId);
            var settings = new PackSettings(Int(MaxWidthBox, "最大宽度"), Int(MaxHeightBox, "最大高度"),
                Int(GapBox, "间距"), Int(MarginBox, "页边距"), Int(ExtrudeBox, "外扩"),
                PotBox.IsChecked == true, SquareBox.IsChecked == true, PagesBox.IsChecked == true, RotateBox.IsChecked == true);
            settings.Validate();
            _atlasDraft = false;
            AtlasEditError.Visibility = Visibility.Collapsed;
            var custom = AtlasExportModeBox.SelectedIndex == 1;
            var directory = AtlasExports.OptionalText(AtlasExportDirectoryBox.Text);
            var prefix = AtlasExports.OptionalText(AtlasExportPrefixBox.Text);
            var export = custom || directory is not null || prefix is not null
                ? new AtlasExportOptions(custom, directory, prefix) : null;
            Commit(_project with { Name = name, Settings = settings, Export = export }, "已更新图集属性");
        }
        catch (Exception error) when (error is InvalidDataException or ArgumentException)
        {
            AtlasEditError.Text = error.Message;
            AtlasEditError.Visibility = Visibility.Visible;
        }
    }

    private void ApplySpriteDraft(Sprite sprite)
    {
        try
        {
            var name = SpriteNameBox.Text.Trim();
            ValidateSpriteName(name);
            var trim = (TrimMode)Math.Max(0, TrimBox.SelectedIndex);
            var manual = sprite.Manual;
            if (trim == TrimMode.Manual)
            {
                var left = ReadRange(CropX, "裁剪左侧", 0, sprite.Width - 1);
                var top = ReadRange(CropY, "裁剪顶部", 0, sprite.Height - 1);
                manual = new Area(left, top, ReadRange(CropW, "裁剪宽度", 1, sprite.Width - left),
                    ReadRange(CropH, "裁剪高度", 1, sprite.Height - top));
            }
            _spriteDraft = false;
            SpriteEditError.Visibility = Visibility.Collapsed;
            UpdateSprite(sprite with { Name = name, Trim = trim, Manual = manual }, $"已更新「{name}」的属性");
        }
        catch (Exception error) when (error is InvalidDataException or ArgumentException or XmlException)
        {
            SpriteEditError.Text = error.Message;
            SpriteEditError.Visibility = Visibility.Visible;
        }
    }

    private static int ReadRange(TextBox input, string label, int minimum, int maximum)
    {
        var value = Int(input, label);
        if (value < minimum || value > maximum)
            throw new InvalidDataException($"{label}必须在 {minimum} 到 {maximum} 之间。");
        return value;
    }

    private void UpdateInspectorHeight()
    {
        var single = Selected is not null;
        var visible = _selected.Count > 0;
        AtlasInspectorRow.Height = single ? GridLength.Auto : new GridLength(1, GridUnitType.Star);
        SpriteInspectorRow.Height = single ? new GridLength(1, GridUnitType.Star) : visible ? GridLength.Auto : new GridLength(0);
        AtlasPropertiesPane.MaxHeight = single ? InspectorColumn.ActualHeight * 0.45 : double.PositiveInfinity;
        SpritePropertiesPane.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
    }

    private void InspectorColumn_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_ready)
            UpdateInspectorHeight();
    }

    private SpriteImage? _shownAsset;

    private void ShowSelection()
    {
        var wasUpdating = _updating;
        _updating = true;
        try
        {
            var sprite = Selected;
            var selectionChanged = _spriteFormId != sprite?.Id || _shownSelectionCount != _selected.Count;
            var preserveEdit = _spriteFormId == sprite?.Id && (_applyingSpriteDraft || _spriteDraft);
            if (!preserveEdit)
            {
                _spriteDraft = false;
                SpriteEditError.Visibility = Visibility.Collapsed;
            }
            _spriteFormId = sprite?.Id;
            if (selectionChanged)
            {
                _shownSelectionCount = _selected.Count;
                UpdateInspectorHeight();
                NoSelection.Text = $"已选中 {_selected.Count} 张精灵";
                NoSelection.Visibility = _selected.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
                SpriteInspector.Visibility = sprite is null ? Visibility.Collapsed : Visibility.Visible;
            }
            Canvas.SetSelection(_selected);
            if (sprite is null)
            {
                _shownAsset = null;
                OriginalImage.Source = null;
                TrimmedImage.Source = null;
                return;
            }

            var textureBounds = Packing.TextureBounds(sprite);
            if (_shownAsset != sprite.Asset || textureBounds != _shownTextureBounds)
            {
                OriginalImage.Source = sprite.Asset.Preview(new Area(0, 0, sprite.Width, sprite.Height), 384);
                TrimmedImage.Source = sprite.Asset.Preview(textureBounds, 384);
                _shownAsset = sprite.Asset;
                _shownTextureBounds = textureBounds;
                OriginalCaption.Text = $"原图  {sprite.Width}×{sprite.Height}";
                TrimmedCaption.Text = $"裁切  {textureBounds.W}×{textureBounds.H}";
            }
            if (preserveEdit)
                return;

            SetField(SpriteNameBox, sprite.Name);
            TrimBox.SelectedIndex = (int)sprite.Trim;
            var crop = sprite.Bounds;
            SetField(CropX, crop.X.ToString());
            SetField(CropY, crop.Y.ToString());
            SetField(CropW, crop.W.ToString());
            SetField(CropH, crop.H.ToString());
        }
        finally { _updating = wasUpdating; }
    }

    private void ReadSettings()
    {
        var active = ActiveFolder;
        AtlasInspector.Visibility = active is null ? Visibility.Collapsed : Visibility.Visible;
        NoAtlasProperties.Visibility = active is null ? Visibility.Visible : Visibility.Collapsed;
        if (active is null || (_atlasFormId == active.Id && (_committingInspector || _atlasDraft)))
            return;
        _atlasFormId = active.Id;
        _atlasDraft = false;
        AtlasEditError.Visibility = Visibility.Collapsed;
        var settings = active.Atlas.Settings;
        SetField(AtlasNameBox, active.Atlas.Name);
        SetField(MaxWidthBox, settings.MaxWidth.ToString());
        SetField(MaxHeightBox, settings.MaxHeight.ToString());
        SetField(GapBox, settings.Gap.ToString());
        SetField(MarginBox, settings.Margin.ToString());
        SetField(ExtrudeBox, settings.Extrude.ToString());
        (PotBox.IsChecked, SquareBox.IsChecked, PagesBox.IsChecked, RotateBox.IsChecked) =
            (settings.PowerOfTwo, settings.Square, settings.Multiple, settings.Rotate);
        var export = active.Atlas.Export;
        SetField(AtlasExportDirectoryBox, export?.Directory ?? "");
        SetField(AtlasExportPrefixBox, export?.Prefix ?? "");
        AtlasExportModeBox.SelectedIndex = export?.Custom == true ? 1 : 0;
    }

    private static void SetField(TextBox field, string text)
    {
        if (field.Text == text)
            return;
        var start = Math.Min(field.SelectionStart, text.Length);
        var length = Math.Min(field.SelectionLength, text.Length - start);
        field.Text = text;
        if (field.IsKeyboardFocused)
            field.Select(start, length);
    }
}
