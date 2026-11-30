using System.Collections.Specialized;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace AtlasEditor;

internal static class DialogStyle
{
    public static void Apply(Window window)
    {
        window.SetResourceReference(Control.BackgroundProperty, "BackgroundBrush");
        window.SetResourceReference(Control.ForegroundProperty, "TextBrush");
        window.FontFamily = new FontFamily("Microsoft YaHei UI, Segoe UI");
        window.FontSize = 13;
        window.UseLayoutRounding = true;
        window.SnapsToDevicePixels = true;
        window.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        window.ShowInTaskbar = false;
    }

    public static Button Button(string content, RoutedEventHandler? click = null, bool primary = false)
    {
        var button = new Button
        {
            Content = content, Margin = new Thickness(0, 0, 6, 0), HorizontalAlignment = HorizontalAlignment.Left
        };
        if (primary)
            button.SetResourceReference(FrameworkElement.StyleProperty, "Primary");
        if (click is not null)
            button.Click += click;
        return button;
    }

    public static TextBox Input(string value) => new() { Text = value };
}

internal sealed class PromptWindow : Window
{
    public static string? Ask(Window parent, string title, string label, string initial)
    {
        var window = new PromptWindow { Owner = parent, Title = title, Width = 440, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize };
        DialogStyle.Apply(window);
        var input = DialogStyle.Input(initial);
        var frame = new Border { Margin = new Thickness(14), Padding = new Thickness(16) };
        frame.SetResourceReference(FrameworkElement.StyleProperty, "Surface");
        var panel = new StackPanel();
        frame.Child = panel;
        var heading = new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap };
        heading.SetResourceReference(FrameworkElement.StyleProperty, "SectionLabel");
        panel.Children.Add(heading);
        panel.Children.Add(input);
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        var cancel = DialogStyle.Button("取消");
        cancel.IsCancel = true;
        var confirm = DialogStyle.Button("确定", (_, _) =>
        {
            if (!string.IsNullOrWhiteSpace(input.Text))
                window.DialogResult = true;
            else
                input.Focus();
        }, true);
        confirm.IsDefault = true;
        row.Children.Add(cancel);
        row.Children.Add(confirm);
        panel.Children.Add(row);
        window.Content = frame;
        window.Loaded += (_, _) => { input.Focus(); input.SelectAll(); };
        return window.ShowDialog() == true ? input.Text.Trim() : null;
    }
}

internal sealed class SliceSurface : FrameworkElement
{
    [Flags]
    private enum Edges { None = 0, Left = 1, Top = 2, Right = 4, Bottom = 8 }

    private const double HandleSize = 6;
    private readonly BitmapSource _image;
    private readonly List<Area> _regions = [];
    private double _zoom = 1;
    private Point _origin;
    private Point _start;
    private Point _priorOrigin;
    private int _selected = -1;
    private HashSet<int> _highlighted = [];
    private Area? _original;
    private Area? _preview;
    private Edges _resize;
    private bool _dragging;
    private bool _panning;

    public IReadOnlyList<Area> Regions => _regions;
    public event Action<NotifyCollectionChangedAction, int>? RegionsChanged;
    public event Action<int>? RegionClicked;

    public SliceSurface(BitmapSource image)
    {
        _image = image;
        ClipToBounds = true;
        Appearance.RedrawOnChange(this);
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.NearestNeighbor);
        Loaded += (_, _) => Fit();
    }

    public void SetRegions(IReadOnlyList<Area> regions)
    {
        _regions.Clear();
        _regions.AddRange(regions);
        RegionsChanged?.Invoke(NotifyCollectionChangedAction.Reset, -1);
    }

    public void SetSelection(int active, IEnumerable<int> highlighted)
    {
        _selected = active;
        _highlighted = highlighted.ToHashSet();
        InvalidateVisual();
    }

    public void Fit()
    {
        _zoom = Math.Clamp(Math.Min((ActualWidth - 20) / _image.PixelWidth, (ActualHeight - 20) / _image.PixelHeight), 0.02, 8);
        _origin = new Point((ActualWidth - _zoom * _image.PixelWidth) / 2, (ActualHeight - _zoom * _image.PixelHeight) / 2);
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        var outline = new Pen((Brush)FindResource("CanvasOutlineBrush"), 1.25);
        var accent = (Brush)FindResource("AccentBrush");
        var selection = new Pen(accent, 1.5);
        dc.DrawRectangle((Brush)FindResource("CanvasBrush"), null, new Rect(RenderSize));
        var image = Screen(new Area(0, 0, _image.PixelWidth, _image.PixelHeight));
        dc.DrawRectangle((Brush)FindResource("TransparencyBrush"), outline, image);
        dc.DrawImage(_image, image);
        for (var i = 0; i < _regions.Count; i++)
            if (!_highlighted.Contains(i))
                dc.DrawRectangle(null, outline, Screen(_regions[i]));
        foreach (var index in _highlighted)
            if (index != _selected || _original is null && _preview is not null)
                dc.DrawRectangle(null, selection, Screen(_regions[index]));

        var active = _preview ?? (_selected >= 0 ? _regions[_selected] : (Area?)null);
        if (active is not { } area)
            return;
        var rect = Screen(area);
        dc.DrawRectangle(null, selection, rect);
        if (_selected >= 0 && (_preview is null || _original is not null))
        {
            var size = Math.Min(HandleSize, Math.Min(rect.Width, rect.Height) / 3);
            DrawHandle(rect.TopLeft);
            DrawHandle(rect.TopRight);
            DrawHandle(rect.BottomLeft);
            DrawHandle(rect.BottomRight);

            void DrawHandle(Point point) =>
                dc.DrawRectangle(accent, null, new Rect(point.X - size / 2, point.Y - size / 2, size, size));
        }
    }

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        if (IsMouseCaptured)
            return;

        var point = e.GetPosition(this);
        switch (e.ChangedButton)
        {
            case MouseButton.Right:
                var hit = FindRegion(point);
                if (hit >= 0)
                {
                    _regions.RemoveAt(hit);
                    RegionsChanged?.Invoke(NotifyCollectionChangedAction.Remove, hit);
                    InvalidateVisual();
                    UpdateCursor(point);
                }
                break;
            case MouseButton.Middle:
                _start = point;
                _priorOrigin = _origin;
                _panning = CaptureMouse();
                if (_panning)
                    Cursor = Cursors.SizeAll;
                break;
            case MouseButton.Left:
                _start = point;
                _resize = Edges.None;
                if (!Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
                {
                    _resize = HitResize(point);
                    var region = _resize == Edges.None ? FindRegion(point) : _selected;
                    if (region >= 0)
                    {
                        RegionClicked?.Invoke(region);
                        _original = _regions[region];
                    }
                }
                _dragging = CaptureMouse();
                if (!_dragging)
                    _original = null;
                UpdateCursor(point);
                InvalidateVisual();
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var point = e.GetPosition(this);
        if (_panning)
            _origin = _priorOrigin + (point - _start);
        else if (_dragging)
            _preview = DragArea(point);
        else
        {
            UpdateCursor(point);
            return;
        }
        InvalidateVisual();
    }

    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        var point = e.GetPosition(this);
        if (_dragging && e.ChangedButton == MouseButton.Left)
        {
            var area = DragArea(point);
            var edited = _original is not null ? _selected : -1;
            ReleaseMouseCapture();
            if (area is { } result)
            {
                if (edited >= 0 && _regions[edited] != result)
                {
                    _regions[edited] = result;
                    RegionsChanged?.Invoke(NotifyCollectionChangedAction.Replace, edited);
                }
                else if (edited < 0 && _regions.Count < Slices.MaxRegions && !_regions.Contains(result))
                {
                    _regions.Add(result);
                    RegionsChanged?.Invoke(NotifyCollectionChangedAction.Add, _regions.Count - 1);
                }
            }
            InvalidateVisual();
        }
        else if (_panning && e.ChangedButton == MouseButton.Middle)
            ReleaseMouseCapture();
        else
            return;
        UpdateCursor(point);
        e.Handled = true;
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        _dragging = _panning = false;
        _original = null;
        _preview = null;
        Cursor = null;
        InvalidateVisual();
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        if (!IsMouseCaptured)
        {
            var point = e.GetPosition(this);
            var previous = _zoom;
            _zoom = Math.Clamp(_zoom * Math.Pow(1.25, e.Delta / 120.0), 0.02, 32);
            _origin = point + (_origin - point) * (_zoom / previous);
            UpdateCursor(point);
            InvalidateVisual();
        }
        e.Handled = true;
    }

    private int FindRegion(Point point)
    {
        var hit = -1;
        var smallest = int.MaxValue;
        for (var i = _regions.Count - 1; i >= 0; i--)
        {
            var region = _regions[i];
            var size = region.W * region.H;
            if (size >= smallest || !Screen(region).Contains(point))
                continue;
            hit = i;
            smallest = size;
        }
        return hit;
    }

    private Edges HitResize(Point point)
    {
        if (_selected < 0)
            return Edges.None;
        var rect = Screen(_regions[_selected]);
        var x = Math.Min(HandleSize, rect.Width / 3);
        var y = Math.Min(HandleSize, rect.Height / 3);
        if (point.X < rect.Left - x || point.X > rect.Right + x ||
            point.Y < rect.Top - y || point.Y > rect.Bottom + y)
            return Edges.None;
        var horizontal = point.X <= rect.Left + x ? Edges.Left : point.X >= rect.Right - x ? Edges.Right : Edges.None;
        var vertical = point.Y <= rect.Top + y ? Edges.Top : point.Y >= rect.Bottom - y ? Edges.Bottom : Edges.None;
        return horizontal | vertical;
    }

    private void UpdateCursor(Point point)
    {
        var edges = _dragging ? _resize : HitResize(point);
        Cursor = edges switch
        {
            Edges.Left or Edges.Right => Cursors.SizeWE,
            Edges.Top or Edges.Bottom => Cursors.SizeNS,
            (Edges.Left | Edges.Top) or (Edges.Right | Edges.Bottom) => Cursors.SizeNWSE,
            (Edges.Left | Edges.Bottom) or (Edges.Right | Edges.Top) => Cursors.SizeNESW,
            _ when (_dragging ? _original is not null : FindRegion(point) >= 0) => Cursors.SizeAll,
            _ => Cursors.Cross
        };
    }

    private Area? DragArea(Point point)
    {
        var delta = point - _start;
        if (_original is { } area)
        {
            var dx = (int)Math.Round(delta.X / _zoom, MidpointRounding.AwayFromZero);
            var dy = (int)Math.Round(delta.Y / _zoom, MidpointRounding.AwayFromZero);
            if (dx == 0 && dy == 0)
                return null;
            var width = _image.PixelWidth;
            var height = _image.PixelHeight;
            if (_resize == Edges.None)
                return new Area(Math.Clamp(area.X + dx, 0, width - area.W),
                    Math.Clamp(area.Y + dy, 0, height - area.H), area.W, area.H);

            var left = _resize.HasFlag(Edges.Left) ? Math.Clamp(area.X + dx, 0, area.Right - 1) : area.X;
            var top = _resize.HasFlag(Edges.Top) ? Math.Clamp(area.Y + dy, 0, area.Bottom - 1) : area.Y;
            var right = _resize.HasFlag(Edges.Right) ? Math.Clamp(area.Right + dx, area.X + 1, width) : area.Right;
            var bottom = _resize.HasFlag(Edges.Bottom) ? Math.Clamp(area.Bottom + dy, area.Y + 1, height) : area.Bottom;
            return new Area(left, top, right - left, bottom - top);
        }

        if (Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance)
            return null;
        var x = Bound(Math.Min(point.X, _start.X), _origin.X, _image.PixelWidth, false);
        var y = Bound(Math.Min(point.Y, _start.Y), _origin.Y, _image.PixelHeight, false);
        var endX = Bound(Math.Max(point.X, _start.X), _origin.X, _image.PixelWidth, true);
        var endY = Bound(Math.Max(point.Y, _start.Y), _origin.Y, _image.PixelHeight, true);
        return endX > x && endY > y ? new Area(x, y, endX - x, endY - y) : null;
    }

    private Rect Screen(Area a) => new(_origin.X + a.X * _zoom, _origin.Y + a.Y * _zoom, a.W * _zoom, a.H * _zoom);
    private int Bound(double screen, double start, int max, bool ceil) => (int)Math.Clamp(
        ceil ? Math.Ceiling((screen - start) / _zoom) : Math.Floor((screen - start) / _zoom), 0, max);
}

internal static class Slices
{
    public const int MaxRegions = 10_000;

    public static string Name(string prefix, int index) => $"{prefix}_{index + 1:000}";

    public readonly record struct ExportItem(string FileName, Area Area);

    public static ExportItem[] PrepareExport(IReadOnlyList<Area> regions, string prefix, IEnumerable<int>? selectedIndices)
    {
        if (string.IsNullOrWhiteSpace(prefix))
            throw new InvalidDataException("请输入有效的精灵名称前缀。");
        var indices = selectedIndices is null ? Enumerable.Range(0, regions.Count) : selectedIndices.Distinct().Order();
        return indices.Select(index =>
        {
            var name = Name(prefix, index);
            FileNames.Validate(name, 251);
            return new ExportItem(name + ".png", regions[index]);
        }).ToArray();
    }

    public static void Export(BitmapSource image, string directory, IReadOnlyList<ExportItem> items,
        IReadOnlySet<string> confirmedOverwrites, IProgress<WorkProgress>? progress, CancellationToken token)
    {
        FileBatch.Write(directory, items.Select(item => item.FileName).ToArray(), (stage, batchToken) =>
        {
            for (var i = 0; i < items.Count; i++)
            {
                batchToken.ThrowIfCancellationRequested();
                var item = items[i];
                progress?.Report(new WorkProgress(i, items.Count, "正在导出切片"));
                using var output = File.Create(Path.Combine(stage, item.FileName));
                Pixels.WritePng(Pixels.Crop(image, item.Area), output);
            }
        }, token, confirmedOverwrites, stageInOutputDirectory: true);
    }

    public static Sprite[] CreateSprites(BitmapSource image, IReadOnlyList<Area> regions, string prefix,
        CancellationToken token, IProgress<WorkProgress>? progress = null)
    {
        var sprites = new Sprite[regions.Count];
        for (var i = 0; i < regions.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            progress?.Report(new WorkProgress(i, regions.Count, "正在生成精灵"));
            // The PNG written by Create owns the crop. The view of the sheet stays local to this iteration.
            var crop = Pixels.Crop(image, regions[i]);
            sprites[i] = Pixels.Create(Name(prefix, i), crop, token);
        }
        return sprites;
    }

    public static IReadOnlyList<Area> Automatic(BitmapSource image, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var width = image.PixelWidth;
        var height = image.PixelHeight;
        var count = width * height;
        var alpha = new byte[count];
        var row = new byte[width * 4];
        for (var y = 0; y < height; y++)
        {
            token.ThrowIfCancellationRequested();
            image.CopyPixels(new Int32Rect(0, y, width, 1), row, row.Length, 0);
            for (var x = 0; x < width; x++)
                alpha[y * width + x] = row[x * 4 + 3];
        }
        var areas = new List<Area>();
        var queue = new Queue<int>();
        for (var index = 0; index < count; index++)
        {
            if (index % width == 0)
                token.ThrowIfCancellationRequested();
            if (alpha[index] == 0)
                continue;
            alpha[index] = 0;
            queue.Enqueue(index);
            int left = width, top = height, right = 0, bottom = 0, size = 0;
            while (queue.TryDequeue(out var point))
            {
                if (size % 4096 == 0)
                    token.ThrowIfCancellationRequested();
                var x = point % width;
                var y = point / width;
                left = Math.Min(left, x);
                top = Math.Min(top, y);
                right = Math.Max(right, x);
                bottom = Math.Max(bottom, y);
                size++;
                for (var py = Math.Max(0, y - 1); py <= Math.Min(height - 1, y + 1); py++)
                {
                    for (var px = Math.Max(0, x - 1); px <= Math.Min(width - 1, x + 1); px++)
                    {
                        var neighbor = py * width + px;
                        if (alpha[neighbor] == 0)
                            continue;
                        alpha[neighbor] = 0;
                        queue.Enqueue(neighbor);
                    }
                }
            }
            if (areas.Count == MaxRegions)
                throw new InvalidDataException($"检测到超过 {MaxRegions:N0} 个连通区域。");
            areas.Add(new Area(left, top, right - left + 1, bottom - top + 1));
        }
        return areas;
    }
}
