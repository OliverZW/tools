using Microsoft.Win32;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace AtlasEditor;

internal sealed partial class SliceWindow : Window
{
    private readonly BitmapSource _image;
    private readonly SliceSurface _surface;
    private ObservableCollection<SlicePreview> _rows = [];
    private SlicePreview? _active;
    private bool _updatingList;
    private CancellationTokenSource? _scan;
    private CancellationTokenSource? _export;

    public IReadOnlyList<Area> Regions => _surface.Regions;
    public string Prefix { get; private set; } = "";
    public string? LastExportStatus { get; private set; }

    public SliceWindow(BitmapSource image, string prefix)
    {
        InitializeComponent();
        DialogStyle.Apply(this);
        _image = image;
        _surface = new SliceSurface(image) { IsEnabled = false };
        _surface.RegionsChanged += UpdatePreviews;
        _surface.RegionClicked += index => SelectFromCanvas(_rows[index]);
        CanvasHost.Child = _surface;
        ImageSize.Text = $"{image.PixelWidth} × {image.PixelHeight} px";
        PrefixBox.Text = prefix;
        PrefixBox.TextChanged += (_, _) =>
        {
            var value = PrefixBox.Text.Trim();
            foreach (var row in _rows)
                row.Rename(value);
        };
        PreviewList.ItemsSource = _rows;
        PreviewList.SelectionChanged += (_, args) =>
        {
            if (!_updatingList)
                UpdateSelection(FocusedPreview(Keyboard.FocusedElement) ?? args.AddedItems.OfType<SlicePreview>().LastOrDefault());
        };
        PreviewList.GotKeyboardFocus += (_, args) =>
        {
            if (!_updatingList && FocusedPreview(args.NewFocus) is { } row)
                UpdateSelection(row);
        };
        ExportAllButton.Click += async (_, _) => await ExportAsync(all: true);
        ExportSelectedButton.Click += async (_, _) => await ExportAsync(all: false);
        Loaded += ScanOnLoad;
        Closed += (_, _) => _scan?.Cancel();
    }

    private async void ScanOnLoad(object sender, RoutedEventArgs e)
    {
        Loaded -= ScanOnLoad;
        using var scan = new CancellationTokenSource();
        _scan = scan;
        try
        {
            var regions = await Task.Run(() => Slices.Automatic(_image, scan.Token), scan.Token);
            scan.Token.ThrowIfCancellationRequested();
            _surface.SetRegions(regions);
        }
        catch (OperationCanceledException) when (scan.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (!scan.IsCancellationRequested)
            {
                PreviewEmpty.Text = "可在画布上手动框选";
                Status.Text = $"智能切图失败，可手动框选。{error.Message}";
            }
        }
        finally
        {
            _scan = null;
            if (!scan.IsCancellationRequested)
            {
                _surface.IsEnabled = true;
                UpdateActions();
            }
        }
    }

    private void UpdatePreviews(NotifyCollectionChangedAction action, int index)
    {
        var prefix = PrefixBox.Text.Trim();
        var active = _active;
        _updatingList = true;
        try
        {
            switch (action)
            {
                case NotifyCollectionChangedAction.Reset:
                    _rows = new ObservableCollection<SlicePreview>(Regions.Select((area, i) => new SlicePreview(_image, area, prefix, i)));
                    PreviewList.ItemsSource = _rows;
                    active = null;
                    break;
                case NotifyCollectionChangedAction.Add:
                    active = new SlicePreview(_image, Regions[index], prefix, index);
                    _rows.Add(active);
                    PreviewList.SelectedItems.Add(active);
                    PreviewList.ScrollIntoView(active);
                    break;
                case NotifyCollectionChangedAction.Remove:
                    _rows.RemoveAt(index);
                    for (var i = index; i < _rows.Count; i++)
                        _rows[i].Reindex(prefix, i);
                    break;
                case NotifyCollectionChangedAction.Replace:
                    _rows[index].UpdateArea(Regions[index]);
                    break;
            }
        }
        finally { _updatingList = false; }

        PreviewEmpty.Text = "没有切片，可手动框选";
        PreviewEmpty.Visibility = _rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        Status.Text = _rows.Count == 0 ? "没有切片，可手动框选" : $"{_rows.Count} 个切片";
        UpdateSelection(active);
    }

    private void SelectFromCanvas(SlicePreview row)
    {
        if (!PreviewList.SelectedItems.Contains(row))
            PreviewList.SelectedItem = row;
        UpdateSelection(row);
        PreviewList.ScrollIntoView(row);
    }

    private SlicePreview? FocusedPreview(IInputElement? element) => element is DependencyObject focus &&
        ItemsControl.ContainerFromElement(PreviewList, focus) is ListBoxItem { IsSelected: true, Content: SlicePreview row } ? row : null;

    private void UpdateSelection(SlicePreview? preferred)
    {
        var selected = PreviewList.SelectedItems;
        if (preferred is not null && selected.Contains(preferred))
            _active = preferred;
        else if (_active is null || !selected.Contains(_active))
            _active = selected.Count > 0 ? (SlicePreview?)selected[selected.Count - 1] : null;
        _surface.SetSelection(_active?.Index ?? -1, selected.Cast<SlicePreview>().Select(row => row.Index));
        UpdateActions();
    }

    private void UpdateActions()
    {
        var ready = _scan is null && _export is null && _rows.Count > 0;
        CommitButton.IsEnabled = ExportAllButton.IsEnabled = ready;
        ExportSelectedButton.IsEnabled = ready && PreviewList.SelectedItems.Count > 0;
    }

    private void Fit_Click(object sender, RoutedEventArgs e) => _surface.Fit();

    private void Commit_Click(object sender, RoutedEventArgs e)
    {
        var prefix = PrefixBox.Text.Trim();
        if (prefix.Length == 0 || prefix.Any(char.IsControl))
        {
            Status.Text = "请输入有效的精灵名称前缀。";
            PrefixBox.Focus();
            return;
        }
        Prefix = prefix;
        DialogResult = true;
    }

    private async Task ExportAsync(bool all)
    {
        if (_scan is not null || _export is not null)
            return;
        Slices.ExportItem[] items;
        try
        {
            var indices = all ? null : PreviewList.SelectedItems.Cast<SlicePreview>().Select(row => row.Index);
            items = Slices.PrepareExport(Regions, PrefixBox.Text.Trim(), indices);
        }
        catch (InvalidDataException error)
        {
            NoticeWindow.Warn(this, "无法导出切片", error.Message);
            PrefixBox.Focus();
            return;
        }
        if (items.Length == 0)
            return;

        try
        {
            var picker = new OpenFolderDialog { Title = all ? "导出全部 · 选择输出目录" : "导出所选 · 选择输出目录" };
            if (picker.ShowDialog(this) != true)
                return;
            var directory = picker.FolderName;

            using var export = new CancellationTokenSource();
            _export = export;
            SetExportBusy(true);
            try
            {
                Status.Text = "正在检查导出文件…";
                var conflicts = await Task.Run(() => FindConflicts(directory, items, export.Token), export.Token);
                export.Token.ThrowIfCancellationRequested();
                if (conflicts.Count > 0 && NoticeWindow.Ask(this, "覆盖导出文件",
                        $"目标目录中有 {conflicts.Count} 个同名 PNG。要替换这些文件吗？", "替换并导出", cancelIsDefault: true) != true)
                {
                    Status.Text = "已取消导出";
                    return;
                }
                Status.Text = "正在导出切片…";
                var progress = new Progress<WorkProgress>(value =>
                {
                    if (_export == export && !export.IsCancellationRequested)
                        Status.Text = $"正在导出切片 {value.Done + 1} / {value.Total}";
                });
                await Task.Run(() => Slices.Export(_image, directory, items, conflicts, progress, export.Token), export.Token);
                Status.Text = LastExportStatus = $"已导出 {items.Length} 张 PNG · {directory}";
            }
            catch (OperationCanceledException) when (export.IsCancellationRequested)
            {
                Status.Text = "已取消导出";
            }
            finally
            {
                _export = null;
                SetExportBusy(false);
            }
        }
        catch (Exception error)
        {
            Status.Text = "切片导出失败";
            NoticeWindow.Warn(this, "切片导出失败", error.Message);
        }
    }

    private static HashSet<string> FindConflicts(string directory, IEnumerable<Slices.ExportItem> items, CancellationToken token)
    {
        var conflicts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in items)
        {
            token.ThrowIfCancellationRequested();
            if (File.Exists(Path.Combine(directory, item.FileName)))
                conflicts.Add(item.FileName);
        }
        return conflicts;
    }

    private void SetExportBusy(bool busy)
    {
        PrefixBox.IsEnabled = PreviewList.IsEnabled = CanvasHost.IsEnabled = !busy;
        CloseButton.Content = busy ? "取消导出" : "取消";
        CloseButton.IsEnabled = true;
        CloseButton.IsCancel = !busy;
        UpdateActions();
    }

    private void Close_Click(object sender, RoutedEventArgs e) => CancelExport();

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (e.Key == Key.Escape && CancelExport())
            e.Handled = true;
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (CancelExport())
            e.Cancel = true;
    }

    private bool CancelExport()
    {
        if (_export is null)
            return false;
        _export.Cancel();
        CloseButton.IsEnabled = false;
        Status.Text = "正在取消导出…";
        return true;
    }
}

internal sealed class SlicePreview(BitmapSource image, Area area, string prefix, int index) : INotifyPropertyChanged
{
    private Area _area = area;
    public int Index { get; private set; } = index;
    public string Name { get; private set; } = Slices.Name(prefix, index);
    public string Size => $"{_area.W} × {_area.H} px";
    public BitmapSource Thumbnail
    {
        get
        {
            var crop = Pixels.Crop(image, _area);
            const int maxEdge = 96;
            var edge = Math.Max(_area.W, _area.H);
            if (edge <= maxEdge)
                return crop;
            var width = Math.Max(1, Math.Round(_area.W * (double)maxEdge / edge));
            var height = Math.Max(1, Math.Round(_area.H * (double)maxEdge / edge));
            var thumbnail = new TransformedBitmap(crop, new ScaleTransform(width / _area.W, height / _area.H));
            thumbnail.Freeze();
            return thumbnail;
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public void Rename(string prefix)
    {
        Name = Slices.Name(prefix, Index);
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Name)));
    }

    public void Reindex(string prefix, int index)
    {
        Index = index;
        Rename(prefix);
    }

    public void UpdateArea(Area area)
    {
        _area = area;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Size)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Thumbnail)));
    }
}
