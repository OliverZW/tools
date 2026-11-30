using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;

namespace ArtFont;

public partial class MainWindow
{
    private enum SliceMode { Single, Smart, Grid }
    private sealed record GridInputs(int Mode, bool SizeSeeded, string[] Values);

    private SliceMode _sliceMode;
    private readonly Dictionary<Guid, GridInputs> _gridInputs = [];
    private CancellationTokenSource? _gridRequest;
    private bool _gridSizeSeeded;
    private Crop[] _slicePreview = [];
    private ImageSlice[] _smartPreview = [];
    private CropRegion[] _smartRegions = [];
    private ObservableCollection<SliceRow> _smartRows = [];
    private Guid? _smartSelectedId;
    private CancellationTokenSource? _smartRequest;
    private bool _smartPrepared;
    private readonly DispatcherTimer _smartBoundsTimer = new() { Interval = TimeSpan.FromMilliseconds(350) };
    private bool _smartBoundsDirty;
    private bool _sliceExporting;
    private bool SmartPreviewOpen => _sliceMode == SliceMode.Smart && SelectedSource is not null;
    private bool CanEditSmart => SmartPreviewOpen && _smartRequest is null;
    private ImageSlice? SelectedSmartSlice => _smartPreview.FirstOrDefault(slice => slice.Id == _smartSelectedId);

    internal sealed class SliceRow(SourceImage source, ImageSlice slice, int number) : INotifyPropertyChanged
    {
        private int _number = number;
        public ImageSlice Slice { get; private set; } = slice;
        public string Label => $"区域 {_number}";
        public string Size => $"{Slice.Bounds.Width} × {Slice.Bounds.Height} px";
        public BitmapSource Preview => source.Thumbnail(Slice.Bounds);
        public event PropertyChangedEventHandler? PropertyChanged;

        public void Update(ImageSlice updated, int index)
        {
            if (_number != index)
            {
                _number = index;
                PropertyChanged?.Invoke(this, new(nameof(Label)));
            }
            if (Slice != updated)
            {
                Slice = updated;
                PropertyChanged?.Invoke(this, new(nameof(Size)));
                PropertyChanged?.Invoke(this, new(nameof(Preview)));
            }
        }
    }

    private void WireSlicing()
    {
        _smartBoundsTimer.Tick += (_, _) => ApplySmartBounds();
        SourceScroll.SizeChanged += ResizeSmartSlices;
        SmartFeedback.SizeChanged += ResizeSmartSlices;
        SmartControls.SizeChanged += ResizeSmartSlices;
        Closed += (_, _) =>
        {
            _smartBoundsTimer.Stop();
            CancelSmartDetection();
            CancelGridEstimate();
        };
    }

    private void ResizeSmartSlices(object sender, SizeChangedEventArgs e) => SmartSlices.Height =
        Math.Max(156, SourceScroll.ActualHeight - SmartFeedback.ActualHeight - SmartControls.ActualHeight - SmartSlices.Margin.Top - 1);

    private void ResetSlicing()
    {
        CancelGridEstimate();
        CancelSmartDetection();
        _smartPrepared = false;
        _smartPreview = [];
        _smartSelectedId = null;
        ShowSliceMode(SliceMode.Single);
        SetNumber(SingleX, 0);
        SetNumber(SingleY, 0);
        SetNumber(SingleGapX, 0);
        SetNumber(SingleGapY, 0);
        RefreshSmartRows();
    }

    private void ShowSliceMode(SliceMode mode)
    {
        _sliceMode = mode;
        SingleButton.IsChecked = mode == SliceMode.Single;
        SmartButton.IsChecked = mode == SliceMode.Smart;
        GridButton.IsChecked = mode == SliceMode.Grid;
        SinglePanel.Visibility = mode == SliceMode.Single ? Visibility.Visible : Visibility.Collapsed;
        SmartPanel.Visibility = mode == SliceMode.Smart ? Visibility.Visible : Visibility.Collapsed;
        GridPanel.Visibility = mode == SliceMode.Grid ? Visibility.Visible : Visibility.Collapsed;
        SourceScroll.ScrollToTop();
    }

    private void ChangeSliceMode(SliceMode mode)
    {
        if (CanEditSmart && !ApplySmartBounds())
            RefreshSmartSelection();
        _smartBoundsTimer.Stop();
        if (_smartRequest is not null)
            SmartFeedback.Text = "已取消识别。";
        CancelSmartDetection();
        CancelGridEstimate();
        ShowSliceMode(mode);
    }

    private void Single_Click(object sender, RoutedEventArgs e)
    {
        if (_sliceMode == SliceMode.Single)
            return;
        ChangeSliceMode(SliceMode.Single);
        UpdateSlicePreview();
    }

    private void SingleField_Changed(object sender, TextChangedEventArgs e)
    {
        if (_ready && !_updating && _sliceMode == SliceMode.Single)
            UpdateSlicePreview();
    }

    private async void Grid_Click(object sender, RoutedEventArgs e) => await EnterGridAsync();

    internal async Task EnterGridAsync()
    {
        if (SelectedSource is not SourceImage image || _sliceMode == SliceMode.Grid)
            return;
        ChangeSliceMode(SliceMode.Grid);
        if (_gridInputs.TryGetValue(image.Entry.Id, out var saved))
        {
            LoadGridInputs(saved);
            UpdateSlicePreview();
            return;
        }

        var fallback = GlyphGrid.FullImage(image);
        LoadGridInputs(FromSuggestion(fallback));
        using var request = new CancellationTokenSource();
        _gridRequest = request;
        UpdateSlicePreview();
        var suggestion = fallback;
        try
        {
            suggestion = await Task.Run(() => GlyphGrid.Estimate(image, request.Token), request.Token);
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
            return;
        }
        catch (Exception error) when (error is InvalidDataException or NotSupportedException)
        {
            // Leave the full-image defaults available for manual editing.
        }
        if (_gridRequest != request)
            return;

        _gridRequest = null;
        var inputs = FromSuggestion(suggestion);
        _gridInputs[image.Entry.Id] = inputs;
        LoadGridInputs(inputs);
        UpdateSlicePreview();
    }

    private TextBox[] GridFields => [GridX, GridY, GridCols, GridRows, GridW, GridH, GridGapX, GridGapY];

    private static GridInputs FromSuggestion(GlyphGrid.Suggestion suggestion)
    {
        int[] values = [suggestion.X, suggestion.Y, suggestion.Columns, suggestion.Rows, suggestion.Width, suggestion.Height,
            suggestion.GapX, suggestion.GapY];
        return new GridInputs(suggestion.Fixed ? 1 : 0, suggestion.Fixed,
            values.Select(value => value.ToString(CultureInfo.InvariantCulture)).ToArray());
    }

    private void LoadGridInputs(GridInputs inputs)
    {
        _updating = true;
        try
        {
            GridMode.SelectedIndex = inputs.Mode;
            _gridSizeSeeded = inputs.SizeSeeded;
            foreach (var (field, value) in GridFields.Zip(inputs.Values))
                SetFieldText(field, value);
        }
        finally { _updating = false; }
    }

    private void CancelGridEstimate()
    {
        var request = _gridRequest;
        _gridRequest = null;
        request?.Cancel();
    }

    private void GridMode_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready || _updating || _sliceMode != SliceMode.Grid)
            return;
        if (GridMode.SelectedIndex == 1 && !_gridSizeSeeded)
        {
            _gridSizeSeeded = true;
            if (_slicePreview.Length > 0)
            {
                _updating = true;
                try
                {
                    SetNumber(GridW, _slicePreview[0].Width);
                    SetNumber(GridH, _slicePreview[0].Height);
                }
                finally { _updating = false; }
            }
        }
        SaveGridInputs();
    }

    private void GridField_Changed(object sender, TextChangedEventArgs e)
    {
        if (_ready && !_updating && _sliceMode == SliceMode.Grid)
            SaveGridInputs();
    }

    private void SaveGridInputs()
    {
        CancelGridEstimate();
        if (SelectedSource is { } image)
            _gridInputs[image.Entry.Id] = new GridInputs(GridMode.SelectedIndex, _gridSizeSeeded, GridFields.Select(field => field.Text).ToArray());
        UpdateSlicePreview();
    }

    private void UpdateSlicePreview()
    {
        _slicePreview = [];
        if (SelectedSource is { } image)
        {
            if (_sliceMode == SliceMode.Single)
                UpdateSinglePreview(image);
            else if (_sliceMode == SliceMode.Grid)
                UpdateGridPreview(image);
        }
        UpdateSmartActions();
        UpdateCanvas();
    }

    private void UpdateSinglePreview(SourceImage image)
    {
        try
        {
            var x = ReadPixelField(SingleX);
            var y = ReadPixelField(SingleY);
            var right = ReadPixelField(SingleGapX);
            var bottom = ReadPixelField(SingleGapY);
            if ((long)x + right >= image.Width)
                throw new InvalidDataException("起点 X 和横间距必须为字形留出至少 1 像素宽度。");
            if ((long)y + bottom >= image.Height)
                throw new InvalidDataException("起点 Y 和纵间距必须为字形留出至少 1 像素高度。");
            var bounds = new Crop(x, y, image.Width - x - right, image.Height - y - bottom);
            _slicePreview = [bounds];
            SetSliceFeedback(SingleFeedback, $"字形区域 {bounds.Width} × {bounds.Height} px");
        }
        catch (InvalidDataException error)
        {
            SetSliceFeedback(SingleFeedback, error.Message, isError: true);
        }
    }

    private void UpdateGridPreview(SourceImage image)
    {
        var fixedSize = GridMode.SelectedIndex == 1;
        GridCounts.Visibility = fixedSize ? Visibility.Collapsed : Visibility.Visible;
        GridSizes.Visibility = fixedSize ? Visibility.Visible : Visibility.Collapsed;
        if (_gridRequest is not null)
        {
            SetSliceFeedback(GridFeedback, "正在估算网格参数…");
            return;
        }
        try
        {
            var x = ReadPixelField(GridX);
            var y = ReadPixelField(GridY);
            var gapX = ReadPixelField(GridGapX);
            var gapY = ReadPixelField(GridGapY);
            _slicePreview = fixedSize
                ? GlyphGrid.BySize(image, x, y, ReadPixelField(GridW), ReadPixelField(GridH), gapX, gapY)
                : GlyphGrid.ByCount(image, x, y, ReadPixelField(GridCols), ReadPixelField(GridRows), gapX, gapY);
            var columns = Array.FindLastIndex(_slicePreview, crop => crop.Y == y) + 1;
            var widths = Range(_slicePreview.Min(crop => crop.Width), _slicePreview.Max(crop => crop.Width));
            var heights = Range(_slicePreview.Min(crop => crop.Height), _slicePreview.Max(crop => crop.Height));
            SetSliceFeedback(GridFeedback, $"{_slicePreview.Length} 格 · {_slicePreview.Length / columns} 行 {columns} 列\n单格 {widths} × {heights} px");
        }
        catch (InvalidDataException error)
        {
            SetSliceFeedback(GridFeedback, error.Message, isError: true);
        }

        static string Range(int min, int max) => min == max ? min.ToString(CultureInfo.InvariantCulture) : $"{min}–{max}";
    }

    private static void SetSliceFeedback(TextBlock target, string message, bool isError = false)
    {
        target.Text = message;
        target.ToolTip = message;
        target.SetResourceReference(TextBlock.ForegroundProperty, isError ? "ErrorBrush" : "MutedTextBrush");
    }

    private static int ReadPixelField(TextBox field)
    {
        var name = AutomationProperties.GetName(field);
        if (!int.TryParse(field.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value))
            throw new InvalidDataException($"「{name}」请输入整数。");
        if (value < 0)
            throw new InvalidDataException($"「{name}」不能为负数。");
        return value;
    }

    private void GenerateGlyphs_Click(object sender, RoutedEventArgs e)
    {
        if (!GenerateGlyphs.IsEnabled || SelectedSource is not { } image)
            return;
        if (SmartPreviewOpen)
        {
            if (ApplySmartBounds())
                AddGlyphs(image, _smartPreview.Select(slice => slice.Bounds).ToArray());
        }
        else
            AddGlyphs(image, _slicePreview);
    }

    private async void Smart_Click(object sender, RoutedEventArgs e) => await EnterSmartAsync();

    private async Task EnterSmartAsync()
    {
        if (SelectedSource is null || SmartPreviewOpen)
            return;
        ChangeSliceMode(SliceMode.Smart);
        if (!_smartPrepared)
            await DetectSmartAsync();
        else
            UpdateSlicePreview();
    }

    private async void ImageSlice_Click(object sender, RoutedEventArgs e)
    {
        var source = SelectedSource;
        if (source is null)
            return;
        await EnterSmartAsync();
        if (ReferenceEquals(SelectedSource, source) && SmartPreviewOpen)
            SmartExportActions.BringIntoView();
    }

    private async void SmartScan_Click(object sender, RoutedEventArgs e)
    {
        if (_smartRequest is { } running)
            running.Cancel();
        else
            await DetectSmartAsync();
    }

    internal async Task DetectSmartAsync(CancellationToken token = default)
    {
        if (SelectedSource is not SourceImage image || _smartRequest is not null)
            return;
        if (!SmartPreviewOpen)
            ChangeSliceMode(SliceMode.Smart);
        _smartBoundsTimer.Stop();
        using var request = CancellationTokenSource.CreateLinkedTokenSource(token);
        _smartRequest = request;
        SmartFeedback.Text = "正在检测字形…";
        UpdateSlicePreview();
        try
        {
            var detection = await Task.Run(() => ImageSliceOperations.Detect(image, request.Token), request.Token);
            if (_smartRequest != request)
                return;
            request.Token.ThrowIfCancellationRequested();
            _smartPrepared = true;
            _smartPreview = detection.Bounds.Select(bounds => new ImageSlice(Guid.NewGuid(), bounds)).ToArray();
            _smartSelectedId = _smartPreview.FirstOrDefault()?.Id;
            RefreshSmartRows(reset: true);
            if (!detection.HasTransparency)
                SmartFeedback.Text = "原图没有透明区域，可拖动框选或使用网格切分。";
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
            if (_smartRequest == request)
                SmartFeedback.Text = "已取消识别。";
        }
        catch (Exception error) when (error is InvalidDataException or NotSupportedException)
        {
            if (_smartRequest == request)
                SmartFeedback.Text = $"智能切分失败。{error.Message}";
        }
        finally
        {
            if (_smartRequest == request)
            {
                _smartRequest = null;
                UpdateSmartActions();
                if (_smartBoundsDirty)
                    _smartBoundsTimer.Start();
            }
        }
    }

    private void CancelSmartDetection()
    {
        var request = _smartRequest;
        _smartRequest = null;
        request?.Cancel();
    }

    private void RefreshSmartRows(Guid? changedId = null, bool reset = false)
    {
        _smartRegions = _smartPreview.Select(slice => new CropRegion(slice.Id, slice.Bounds, IsPreview: true)).ToArray();
        var updating = _updating;
        _updating = true;
        try
        {
            if (!SmartPreviewOpen || SelectedSource is not { } image)
            {
                _smartRows = [];
                SmartSlices.ItemsSource = null;
            }
            else if (reset || SmartSlices.ItemsSource is null || changedId is null)
            {
                _smartRows = new(_smartPreview.Select((slice, index) => new SliceRow(image, slice, index + 1)));
                SmartSlices.ItemsSource = _smartRows;
            }
            else
            {
                var oldRow = _smartRows.FirstOrDefault(row => row.Slice.Id == changedId);
                var oldIndex = oldRow is null ? -1 : _smartRows.IndexOf(oldRow);
                var newIndex = Array.FindIndex(_smartPreview, slice => slice.Id == changedId);
                if (newIndex < 0 && oldIndex >= 0)
                    _smartRows.RemoveAt(oldIndex);
                else if (oldIndex < 0 && newIndex >= 0)
                    _smartRows.Insert(newIndex, new SliceRow(image, _smartPreview[newIndex], newIndex + 1));
                else if (oldIndex != newIndex)
                    _smartRows.Move(oldIndex, newIndex);

                // Moving a region can regroup rows. Keep the existing containers wherever
                // possible so scroll position and keyboard focus survive the change.
                if (newIndex >= 0 && !_smartRows.Select(row => row.Slice.Id).SequenceEqual(_smartPreview.Select(slice => slice.Id)))
                {
                    var rows = _smartRows.ToDictionary(row => row.Slice.Id);
                    for (var index = 0; index < _smartPreview.Length; index++)
                    {
                        if (_smartRows[index].Slice.Id != _smartPreview[index].Id)
                            _smartRows.Move(_smartRows.IndexOf(rows[_smartPreview[index].Id]), index);
                    }
                }
                for (var index = 0; index < _smartRows.Count; index++)
                    _smartRows[index].Update(_smartPreview[index], index + 1);
            }
        }
        finally { _updating = updating; }
        SmartFeedback.Text = _smartPreview.Length == 0 ? "暂无选框，可拖动补框。" : $"{_smartPreview.Length} 个选框，可调整后生成字形。";
        RefreshSmartSelection(scrollIntoView: changedId is null);
    }

    private void RefreshSmartSelection(bool scrollIntoView = true)
    {
        _smartBoundsTimer.Stop();
        _smartBoundsDirty = false;
        SetFieldError(SmartBoundsError, null);
        var selected = SelectedSmartSlice?.Bounds;
        var updating = _updating;
        _updating = true;
        try
        {
            var index = Array.FindIndex(_smartPreview, slice => slice.Id == _smartSelectedId);
            if (SmartSlices.SelectedIndex != index)
            {
                SmartSlices.SelectedIndex = index;
                if (scrollIntoView && SmartSlices.SelectedItem is { } row)
                    SmartSlices.ScrollIntoView(row);
            }
            SetFieldText(SmartX, selected?.X.ToString(CultureInfo.InvariantCulture) ?? "");
            SetFieldText(SmartY, selected?.Y.ToString(CultureInfo.InvariantCulture) ?? "");
            SetFieldText(SmartWidth, selected?.Width.ToString(CultureInfo.InvariantCulture) ?? "");
            SetFieldText(SmartHeight, selected?.Height.ToString(CultureInfo.InvariantCulture) ?? "");
        }
        finally { _updating = updating; }
        UpdateSmartActions();
        UpdateCanvas();
    }

    private void UpdateSmartActions()
    {
        var active = SmartPreviewOpen;
        var scanning = _smartRequest is not null;
        var editable = active && !scanning;
        var selected = editable && SelectedSmartSlice is not null;
        SmartScan.Content = scanning ? "取消识别" : "智能切图";
        SmartScan.IsEnabled = active && _smartRequest?.IsCancellationRequested != true;
        SmartSlices.IsEnabled = active;
        SmartBoundsPanel.IsEnabled = RemoveSmart.IsEnabled = selected;
        var validBounds = SmartBoundsError.Visibility != Visibility.Visible;
        var canGenerateSmart = editable && _smartPreview.Length > 0 && validBounds;
        var hasFont = ActiveFont is not null;
        FontNeeded.Visibility = hasFont ? Visibility.Collapsed : Visibility.Visible;
        GenerateGlyphs.IsEnabled = hasFont && (active ? canGenerateSmart : _slicePreview.Length > 0);
        ExportSmartSelected.IsEnabled = selected && validBounds && !_sliceExporting;
        ExportSmartAll.IsEnabled = canGenerateSmart && !_sliceExporting;
    }

    private void SmartSlices_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_updating && SmartSlices.SelectedItem is SliceRow row)
            SelectCanvasRegion(row.Slice.Id);
    }

    internal void SelectCanvasRegion(Guid id)
    {
        if (!SmartPreviewOpen)
        {
            SelectGlyph(id);
            return;
        }
        if (_smartSelectedId == id || !_smartPreview.Any(slice => slice.Id == id))
            return;
        if (CanEditSmart)
            ApplySmartBounds();
        _smartSelectedId = id;
        RefreshSmartSelection();
    }

    private void SmartBounds_Changed(object sender, TextChangedEventArgs e)
    {
        if (!_ready || _updating || !CanEditSmart || _smartSelectedId is null)
            return;
        _smartBoundsDirty = true;
        _smartBoundsTimer.Stop();
        try
        {
            CheckSmartBounds(ReadSmartBounds(), _smartSelectedId);
            SetFieldError(SmartBoundsError, null);
            _smartBoundsTimer.Start();
        }
        catch (InvalidDataException error)
        {
            SetFieldError(SmartBoundsError, error.Message);
        }
        UpdateSmartActions();
    }

    private void SmartBounds_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && e.OriginalSource is TextBox)
        {
            ApplySmartBounds();
            e.Handled = true;
        }
    }

    private void SmartBounds_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (ReferenceEquals(e.NewFocus, Surface))
            ApplySmartBounds();
    }

    private bool ApplySmartBounds()
    {
        _smartBoundsTimer.Stop();
        if (!_smartBoundsDirty)
            return true;
        if (!CanEditSmart || SelectedSmartSlice is not { } selected)
            return false;
        try
        {
            WriteSmartRegion(ReadSmartBounds(), selected.Id);
            return true;
        }
        catch (InvalidDataException error)
        {
            SetFieldError(SmartBoundsError, error.Message);
            UpdateSmartActions();
            return false;
        }
    }

    private Crop ReadSmartBounds() => new(Number(SmartX), Number(SmartY), Number(SmartWidth), Number(SmartHeight));

    internal void CommitCanvasRegion(Crop bounds, Guid? id)
    {
        if (!SmartPreviewOpen)
        {
            CanvasCropCommitted(bounds, id);
            return;
        }
        if (!CanEditSmart)
            return;
        try { WriteSmartRegion(bounds, id); }
        catch (InvalidDataException error) { SetStatus(error.Message); }
    }

    private void CheckSmartBounds(Crop bounds, Guid? id)
    {
        if (SelectedSource is not { } image || !bounds.Fits(image.Width, image.Height))
            throw new InvalidDataException("选框必须位于原图边界内，宽和高必须大于 0。");
        if (_smartPreview.Any(slice => slice.Id != id && slice.Bounds == bounds))
            throw new InvalidDataException("已存在相同的选框。");
    }

    private void WriteSmartRegion(Crop bounds, Guid? id)
    {
        CheckSmartBounds(bounds, id);
        if (id is Guid target)
        {
            var index = Array.FindIndex(_smartPreview, slice => slice.Id == target);
            if (index < 0)
                return;
            if (_smartPreview[index].Bounds == bounds)
            {
                _smartBoundsDirty = false;
                SetFieldError(SmartBoundsError, null);
                UpdateSmartActions();
                return;
            }
            _smartPreview[index] = _smartPreview[index] with { Bounds = bounds };
        }
        else
        {
            id = Guid.NewGuid();
            _smartPreview = [.. _smartPreview, new ImageSlice(id.Value, bounds)];
        }
        _smartPrepared = true;
        _smartSelectedId = id;
        _smartPreview = ImageSliceOperations.Order(_smartPreview, slice => slice.Bounds);
        RefreshSmartRows(changedId: id);
    }

    private void RemoveSmart_Click(object sender, RoutedEventArgs e)
    {
        if (_smartSelectedId is Guid id)
            RemoveCanvasRegion(id);
    }

    private void RemoveCanvasRegion(Guid id)
    {
        if (!SmartPreviewOpen)
        {
            SelectGlyph(id);
            RemoveGlyph_Click(this, new RoutedEventArgs());
            return;
        }
        if (!CanEditSmart)
            return;
        if (_smartSelectedId != id)
            ApplySmartBounds();
        var index = Array.FindIndex(_smartPreview, slice => slice.Id == id);
        if (index < 0)
            return;
        _smartPreview = _smartPreview.Where(slice => slice.Id != id).ToArray();
        if (_smartSelectedId == id)
            _smartSelectedId = _smartPreview.Length == 0 ? null : _smartPreview[Math.Min(index, _smartPreview.Length - 1)].Id;
        RefreshSmartRows(changedId: id);
    }

    private async void ExportSmartSelected_Click(object sender, RoutedEventArgs e) => await ExportSmartSlicesAsync(true);
    private async void ExportSmartAll_Click(object sender, RoutedEventArgs e) => await ExportSmartSlicesAsync(false);

    internal async Task ExportSmartSlicesAsync(bool selectedOnly, string? directory = null)
    {
        if (_sliceExporting || !CanEditSmart || SelectedSource is not { } image || !ApplySmartBounds())
            return;
        var bounds = _smartPreview.Where(slice => !selectedOnly || slice.Id == _smartSelectedId).Select(slice => slice.Bounds).ToArray();
        if (bounds.Length == 0)
            return;
        if (directory is null)
        {
            var dialog = new OpenFolderDialog { Title = "选择 PNG 导出目录" };
            if (dialog.ShowDialog(this) != true)
                return;
            directory = dialog.FolderName;
        }

        _sliceExporting = true;
        UpdateSmartActions();
        SetStatus("正在导出 PNG…");
        try
        {
            var count = await Task.Run(() => ImageSliceOperations.Export(image, bounds, directory));
            SetStatus($"已导出 {count} 张 PNG  ·  {directory}");
        }
        catch (SliceExportException error)
        {
            SetStatus($"导出中断，已保存 {error.WrittenCount} 张 PNG。{error.Message}");
        }
        finally
        {
            _sliceExporting = false;
            UpdateSmartActions();
        }
    }
}
