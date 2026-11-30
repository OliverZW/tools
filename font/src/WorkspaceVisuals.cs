using System.Text;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace ArtFont;

internal sealed record CropRegion(Guid Id, Crop Bounds, bool IsPreview = false);

public sealed class CropSurface : FrameworkElement
{
    [Flags]
    internal enum Edges { None = 0, Left = 1, Top = 2, Right = 4, Bottom = 8 }

    private SourceImage? _source;
    private SourceImage? _requested;
    private BitmapSource? _bitmap;
    private CancellationTokenSource? _decoding;
    private Crop? _locateAfterLoad;
    private readonly VisualCollection _layers;
    private readonly DrawingVisual _checker = new();
    private readonly DrawingVisual _bottom = new();
    private readonly DrawingVisual _boxes = new();
    private readonly DrawingVisual _highlight = new();
    private readonly MatrixTransform _view = new();
    private Pen? _outline;
    private Pen? _gridOutline;
    private bool _baseDirty = true;
    private bool _boxesDirty = true;
    private bool _viewDirty = true;
    private bool _highlightDirty = true;
    private bool _framePending;
    private CropRegion[] _requestedRegions = [];
    private IReadOnlyList<Crop> _requestedPreview = [];
    private Guid? _requestedSelection;
    private CropRegion[] _regions = [];
    private IReadOnlyList<Crop> _preview = [];
    private bool _fit = true;
    private Point _origin;
    private Point _start;
    private Point _panOrigin;
    private Crop? _draft;
    private CropRegion? _editing;
    private Edges _resize;
    private MouseButton? _panButton;

    internal double Zoom { get; private set; } = 1;
    internal Guid? SelectedRegionId { get; private set; }
    internal event Action<Guid>? RegionSelected;
    internal event Action<Guid>? RegionRemoved;
    internal event Action<Crop, Guid?>? CropCommitted;
    internal event Action<double>? ZoomChanged;
    internal event Action<string>? LoadFailed;
    internal int RenderedFrames { get; private set; }

    public CropSurface()
    {
        Focusable = true;
        ClipToBounds = true;
        _layers = new VisualCollection(this) { _checker, _bottom, _boxes, _highlight };
        _bottom.Transform = _boxes.Transform = _view;
        var appearance = ((App)Application.Current).Appearance;
        Loaded += (_, _) => appearance.Changed += ThemeChanged;
        Unloaded += (_, _) =>
        {
            appearance.Changed -= ThemeChanged;
            CancelPendingLoad();
            if (_framePending)
            {
                CompositionTarget.Rendering -= RenderNextFrame;
                _framePending = false;
            }
        };
        SizeChanged += (_, _) => { if (_fit) Fit(); };
    }

    protected override int VisualChildrenCount => _layers.Count;
    protected override Visual GetVisualChild(int index) => _layers[index];

    internal void Show(SourceImage? source, IEnumerable<CropRegion> regions, Guid? selectedId, IReadOnlyList<Crop> preview)
    {
        _requestedRegions = regions as CropRegion[] ?? regions.ToArray();
        _requestedSelection = selectedId;
        _requestedPreview = preview;
        if (ReferenceEquals(source?.Identity, _requested?.Identity) && _decoding is not null)
            return;
        CancelPendingLoad();
        _requested = source;
        if (ReferenceEquals(source?.Identity, _source?.Identity))
        {
            CommitScene(source, _bitmap);
            return;
        }
        if (IsMouseCaptured)
            ReleaseMouseCapture();
        if (source is null)
            CommitScene(null, null);
        else if (source.TryGetBitmap(out var ready))
            CommitScene(source, ready);
        else if ((long)source.Width * source.Height <= 256 * 256)
        {
            // A tiny image is quicker to decode than dispatching a second UI update.
            try { CommitScene(source, source.Bitmap); }
            catch (Exception error) when (FontExports.IsExportError(error)) { ShowLoadFailure(error); }
        }
        else
            _ = DecodeAsync(source);
    }

    private async Task DecodeAsync(SourceImage source)
    {
        using var request = new CancellationTokenSource();
        _decoding = request;
        try
        {
            var image = await Task.Run(() => source.Decode(request.Token), request.Token).ConfigureAwait(false);
            await CompleteOnUiAsync(() =>
            {
                if (_decoding == request && !request.IsCancellationRequested)
                    CommitScene(source, image);
            });
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception error) when (FontExports.IsExportError(error))
        {
            await CompleteOnUiAsync(() =>
            {
                if (_decoding == request)
                    ShowLoadFailure(error);
            });
        }
        finally
        {
            await CompleteOnUiAsync(() =>
            {
                if (_decoding == request)
                    _decoding = null;
            });
        }
    }

    private async Task CompleteOnUiAsync(Action complete)
    {
        if (Dispatcher.HasShutdownStarted)
            return;
        try { await Dispatcher.InvokeAsync(complete); }
        catch (TaskCanceledException) when (Dispatcher.HasShutdownStarted) { }
    }

    internal void CancelPendingLoad()
    {
        if (_decoding is not { } request)
            return;
        _decoding = null;
        request.Cancel();
        _locateAfterLoad = null;
    }

    private void ShowLoadFailure(Exception error)
    {
        CommitScene(null, null);
        LoadFailed?.Invoke(error.Message);
    }

    private void CommitScene(SourceImage? source, BitmapSource? bitmap)
    {
        var sourceChanged = !ReferenceEquals(_source?.Identity, source?.Identity);
        var regions = source is null ? [] : _requestedRegions;
        IReadOnlyList<Crop> preview = source is null ? [] : _requestedPreview;
        var selection = source is null ? null : _requestedSelection;
        var boxesChanged = !ReferenceEquals(_regions, regions) && !_regions.AsSpan().SequenceEqual(regions) ||
            !ReferenceEquals(_preview, preview) && !_preview.SequenceEqual(preview);
        if (!sourceChanged && !boxesChanged && SelectedRegionId == selection)
            return;
        _source = source;
        _bitmap = bitmap;
        _regions = regions;
        SelectedRegionId = selection;
        _preview = preview;
        _boxesDirty |= boxesChanged || sourceChanged;
        _highlightDirty = true;
        if (sourceChanged)
        {
            _baseDirty = _viewDirty = true;
            Fit();
            if (_locateAfterLoad is Crop bounds && source is not null)
                LocateNow(bounds);
        }
        _locateAfterLoad = null;
        QueueFrame();
    }

    internal void Fit()
    {
        _fit = true;
        if (_source is null)
            return;
        Zoom = Math.Clamp(Math.Min(Math.Max(1, ActualWidth - 24) / _source.Width,
            Math.Max(1, ActualHeight - 24) / _source.Height), 0.001, 32);
        SetOrigin(new Point((ActualWidth - _source.Width * Zoom) / 2, (ActualHeight - _source.Height * Zoom) / 2));
        UpdateZoom();
    }

    private Point Center => new(ActualWidth / 2, ActualHeight / 2);

    internal void ZoomBy(double factor) => ZoomAt(Center, factor);
    internal void ActualPixels() => ZoomAt(Center, 1 / (Zoom * VisualTreeHelper.GetDpi(this).DpiScaleX));

    internal void Locate(Crop bounds)
    {
        if (_decoding is not null)
            _locateAfterLoad = bounds;
        else
            LocateNow(bounds);
    }

    private void LocateNow(Crop bounds)
    {
        _fit = false;
        SetOrigin(Center - new Vector((bounds.X + bounds.Width / 2.0) * Zoom, (bounds.Y + bounds.Height / 2.0) * Zoom));
    }

    private void ZoomAt(Point anchor, double factor)
    {
        if (_source is null || IsMouseCaptured)
            return;
        _fit = false;
        var before = Zoom;
        Zoom = Math.Clamp(Zoom * factor, 0.001, 32);
        SetOrigin(anchor + (_origin - anchor) * (Zoom / before));
        UpdateZoom();
    }

    private void SetOrigin(Point origin)
    {
        var dpi = VisualTreeHelper.GetDpi(this);
        _origin = Math.Abs(Zoom * dpi.DpiScaleX - 1) < 1e-9
            ? new Point(Math.Round(origin.X * dpi.DpiScaleX) / dpi.DpiScaleX, Math.Round(origin.Y * dpi.DpiScaleY) / dpi.DpiScaleY)
            : origin;
        _viewDirty = _highlightDirty = true;
        QueueFrame();
    }

    private void UpdateZoom()
    {
        var pixels = Zoom * VisualTreeHelper.GetDpi(this).DpiScaleX;
        ZoomChanged?.Invoke(pixels);
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        if (_fit)
            Fit();
        else if (Math.Abs(Zoom * oldDpi.DpiScaleX - 1) < 1e-9)
            ActualPixels();
        else
            UpdateZoom();
    }

    protected override void OnRender(DrawingContext context)
    {
        context.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        DrawPendingFrame();
    }

    private void ThemeChanged()
    {
        _outline = _gridOutline = null;
        _boxesDirty = _viewDirty = _highlightDirty = true;
        QueueFrame();
    }

    private void QueueFrame()
    {
        if (_framePending)
            return;
        _framePending = true;
        if (IsLoaded)
            CompositionTarget.Rendering += RenderNextFrame;
        else
            Dispatcher.BeginInvoke(DispatcherPriority.Render, DrawPendingFrame);
    }

    private void RenderNextFrame(object? sender, EventArgs args)
    {
        DrawPendingFrame();
    }

    internal void DrawPendingFrame()
    {
        if (_framePending)
            CompositionTarget.Rendering -= RenderNextFrame;
        _framePending = false;
        if (!_baseDirty && !_boxesDirty && !_highlightDirty && !_viewDirty)
            return;
        RenderedFrames++;
        if (_baseDirty)
        {
            using var layer = _bottom.RenderOpen();
            if (_source is { } image && _bitmap is not null)
                layer.DrawImage(_bitmap, image.FullBounds.ToRect());
        }
        if (_viewDirty)
        {
            _view.Matrix = new Matrix(Zoom, 0, 0, Zoom, _origin.X, _origin.Y);
            var scale = Zoom * VisualTreeHelper.GetDpi(this).DpiScaleX;
            RenderOptions.SetBitmapScalingMode(_bottom, Math.Abs(scale - 1) < 1e-9 ? BitmapScalingMode.NearestNeighbor :
                scale < 1 ? BitmapScalingMode.HighQuality : BitmapScalingMode.Linear);
            using var layer = _checker.RenderOpen();
            if (_source is { } image)
                layer.DrawRectangle(ThemeBrush("TransparencyBrush"), null, Scaled(image.FullBounds));
        }
        _outline ??= new Pen(ThemeBrush("CanvasOutlineBrush"), 1);
        _gridOutline ??= new Pen(ThemeBrush("GridOutlineBrush"), 1) { DashStyle = DashStyles.Dash };
        _outline.Thickness = _gridOutline.Thickness = 1 / Zoom;
        if (_boxesDirty)
        {
            using var layer = _boxes.RenderOpen();
            if (_source is { } image)
            {
                layer.DrawRectangle(null, _outline, image.FullBounds.ToRect());
                foreach (var crop in _preview)
                    layer.DrawRectangle(null, _gridOutline, crop.ToRect());
                foreach (var region in _regions)
                    layer.DrawRectangle(null, region.IsPreview ? _gridOutline : _outline, region.Bounds.ToRect());
            }
        }
        if (_highlightDirty)
        {
            using var layer = _highlight.RenderOpen();
            DrawHighlight(layer);
        }
        _baseDirty = _boxesDirty = _viewDirty = _highlightDirty = false;
    }

    private void DrawHighlight(DrawingContext context)
    {
        if (_source is null)
            return;
        var activeOutline = new Pen(ThemeBrush("AccentBrush"), 1.6);
        var activeFill = ThemeBrush("OverlayFillBrush");
        var selected = _regions.FirstOrDefault(region => region.Id == SelectedRegionId);
        var active = _draft ?? selected?.Bounds;
        if (active is Crop cropBounds)
        {
            var rect = Scaled(cropBounds);
            context.DrawRectangle(activeFill, activeOutline, rect);
            if (selected is not null && (_draft is null || _editing is not null))
            {
                var size = Math.Min(6, Math.Min(rect.Width, rect.Height) / 3);
                foreach (var corner in new[] { rect.TopLeft, rect.TopRight, rect.BottomLeft, rect.BottomRight })
                    context.DrawRectangle(activeOutline.Brush, null, new Rect(corner.X - size / 2, corner.Y - size / 2, size, size));
            }
        }
    }

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        if (_source is null || _decoding is not null || IsMouseCaptured)
            return;
        var point = e.GetPosition(this);
        Focus();
        if (e.ChangedButton == MouseButton.Middle || (e.ChangedButton == MouseButton.Left && Keyboard.IsKeyDown(Key.Space)))
        {
            if (CaptureMouse())
            {
                _panButton = e.ChangedButton;
                _start = point;
                _panOrigin = _origin;
                Cursor = Cursors.SizeAll;
            }
        }
        else if (e.ChangedButton == MouseButton.Right)
        {
            if (Hit(point) is { } hit)
                RegionRemoved?.Invoke(hit.Id);
        }
        else if (e.ChangedButton == MouseButton.Left)
        {
            _start = point;
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
            {
                _resize = Edges.None;
                _editing = null;
            }
            else
            {
                var selected = _regions.FirstOrDefault(region => region.Id == SelectedRegionId);
                _resize = selected is null ? Edges.None : HitEdges(Scaled(selected.Bounds), point);
                _editing = _resize == Edges.None ? Hit(point) : selected;
                if (_editing is { } target && target.Id != SelectedRegionId)
                    RegionSelected?.Invoke(target.Id);
            }
            CaptureMouse();
        }
        else
            return;
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (_source is null || _decoding is not null)
            return;
        var point = e.GetPosition(this);
        if (_panButton is not null)
        {
            _fit = false;
            SetOrigin(_panOrigin + (point - _start));
        }
        else if (IsMouseCaptured)
        {
            var draft = Preview(point);
            if (_draft != draft)
            {
                _draft = draft;
                _highlightDirty = true;
                QueueFrame();
            }
        }
        else
        {
            var selected = _regions.FirstOrDefault(region => region.Id == SelectedRegionId);
            var edges = selected is null ? Edges.None : HitEdges(Scaled(selected.Bounds), point);
            Cursor = edges switch
            {
                Edges.Left or Edges.Right => Cursors.SizeWE,
                Edges.Top or Edges.Bottom => Cursors.SizeNS,
                (Edges.Left | Edges.Top) or (Edges.Right | Edges.Bottom) => Cursors.SizeNWSE,
                (Edges.Left | Edges.Bottom) or (Edges.Right | Edges.Top) => Cursors.SizeNESW,
                _ => Hit(point) is null ? Cursors.Cross : Cursors.SizeAll
            };
            return;
        }
    }

    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        if (!IsMouseCaptured)
            return;
        if (_panButton == e.ChangedButton)
            ReleaseMouseCapture();
        else if (_panButton is null && e.ChangedButton == MouseButton.Left)
        {
            var bounds = Preview(e.GetPosition(this));
            var editing = _editing;
            ReleaseMouseCapture();
            if (bounds is Crop crop && crop != editing?.Bounds)
                CropCommitted?.Invoke(crop, editing?.Id);
        }
        else
            return;
        e.Handled = true;
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        _draft = null;
        _editing = null;
        _resize = Edges.None;
        _panButton = null;
        Cursor = null;
        _highlightDirty = true;
        QueueFrame();
        base.OnLostMouseCapture(e);
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        if (_source is null || _decoding is not null)
            return;
        ZoomAt(e.GetPosition(this), Math.Pow(1.25, e.Delta / 120.0));
        e.Handled = true;
    }

    private CropRegion? Hit(Point point)
    {
        CropRegion? hit = null;
        var bestArea = long.MaxValue;
        for (var i = _regions.Length - 1; i >= 0; i--)
        {
            var region = _regions[i];
            var area = (long)region.Bounds.Width * region.Bounds.Height;
            if (area >= bestArea || !Scaled(region.Bounds).Contains(point))
                continue;
            hit = region;
            bestArea = area;
        }
        return hit;
    }

    private static Edges HitEdges(Rect rect, Point point)
    {
        var x = Math.Min(6, rect.Width / 3);
        var y = Math.Min(6, rect.Height / 3);
        if (point.X < rect.Left - x || point.X > rect.Right + x || point.Y < rect.Top - y || point.Y > rect.Bottom + y)
            return Edges.None;
        var horizontal = point.X <= rect.Left + x ? Edges.Left : point.X >= rect.Right - x ? Edges.Right : Edges.None;
        var vertical = point.Y <= rect.Top + y ? Edges.Top : point.Y >= rect.Bottom - y ? Edges.Bottom : Edges.None;
        return horizontal | vertical;
    }

    private Crop? Preview(Point point)
    {
        if (_source is null)
            return null;
        if (_editing is not { } region)
            return DragBounds(ToImage(_start), ToImage(point));
        var delta = (point - _start) / Zoom;
        return AdjustBounds(region.Bounds, _resize, (int)Math.Round(delta.X), (int)Math.Round(delta.Y), _source.Width, _source.Height);
    }

    internal static Crop AdjustBounds(Crop crop, Edges edges, int dx, int dy, int width, int height)
    {
        if (edges == Edges.None)
            return crop with { X = Math.Clamp(crop.X + dx, 0, width - crop.Width), Y = Math.Clamp(crop.Y + dy, 0, height - crop.Height) };
        var right = crop.X + crop.Width;
        var bottom = crop.Y + crop.Height;
        var x = edges.HasFlag(Edges.Left) ? Math.Clamp(crop.X + dx, 0, right - 1) : crop.X;
        var y = edges.HasFlag(Edges.Top) ? Math.Clamp(crop.Y + dy, 0, bottom - 1) : crop.Y;
        if (edges.HasFlag(Edges.Right))
            right = Math.Clamp(right + dx, crop.X + 1, width);
        if (edges.HasFlag(Edges.Bottom))
            bottom = Math.Clamp(bottom + dy, crop.Y + 1, height);
        return new Crop(x, y, right - x, bottom - y);
    }

    internal Crop? DragBounds(Point start, Point end)
    {
        if ((end - start).Length * Zoom < 3)
            return null;
        var x = (int)Math.Floor(Math.Min(start.X, end.X));
        var y = (int)Math.Floor(Math.Min(start.Y, end.Y));
        var right = (int)Math.Ceiling(Math.Max(start.X, end.X));
        var bottom = (int)Math.Ceiling(Math.Max(start.Y, end.Y));
        return right > x && bottom > y ? new Crop(x, y, right - x, bottom - y) : null;
    }

    internal Point ToImage(Point point) => new(Math.Clamp((point.X - _origin.X) / Zoom, 0, _source!.Width),
        Math.Clamp((point.Y - _origin.Y) / Zoom, 0, _source.Height));

    internal Point ToViewport(Point point) => _origin + (Vector)point * Zoom;

    private Rect Scaled(Crop crop) => new(ToViewport(new Point(crop.X, crop.Y)), new Size(crop.Width * Zoom, crop.Height * Zoom));

    private Brush ThemeBrush(string key) => (Brush)FindResource(key);
}

public sealed class FontPreview : FrameworkElement
{
    private const int Padding = 14;
    private const int MaxPreviewBytes = 32 * 1024 * 1024;
    private sealed record Rendered(object Source, Crop Crop, FontEffects Effects, BitmapSource Image);
    private readonly List<(BitmapSource Image, Rect Bounds)> _draws = [];
    private Dictionary<Guid, Rendered> _rendered = [];
    private Vector _origin;

    public FontPreview()
    {
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.NearestNeighbor);
    }

    internal void Clear()
    {
        _draws.Clear();
        _rendered.Clear();
        Width = Height = 0;
        InvalidateVisual();
    }

    internal string Show(FontFace font, IReadOnlyList<SourceImage> images, FontLayout layout, string text, Glyph? sample = null)
    {
        _draws.Clear();
        var metrics = layout.Metrics;
        var sources = images.ToDictionary(image => image.Entry.Id);
        var glyphs = new Dictionary<char, Glyph>();
        foreach (var glyph in font.Glyphs)
        {
            if (glyph.Character is char character)
                glyphs.TryAdd(character, glyph);
        }
        var current = new Dictionary<Guid, Rendered>();
        var skipped = new HashSet<Guid>();
        var bytes = 0L;
        var missing = new HashSet<string>();
        var logicalBounds = new Rect(0, 0, 1, metrics.LineHeight);
        var x = 0;
        var y = 0;
        if (sample is not null)
            Draw(sample);
        foreach (var rune in text.Replace("\r\n", "\n").Replace('\r', '\n').EnumerateRunes())
        {
            if (rune.Value == '\n')
            {
                x = 0;
                y += metrics.LineHeight;
                logicalBounds.Union(new Point(0, y + metrics.LineHeight));
                continue;
            }
            if (!rune.IsBmp || !glyphs.TryGetValue((char)rune.Value, out var glyph))
            {
                missing.Add(rune.Value == ' ' ? "空格" : rune.ToString());
                continue;
            }
            Draw(glyph);
        }
        _rendered = current;
        _origin = new Vector(Padding - logicalBounds.Left, Padding - logicalBounds.Top);
        Width = Math.Ceiling(logicalBounds.Width + Padding * 2);
        Height = Math.Ceiling(logicalBounds.Height + Padding * 2);
        InvalidateVisual();
        var notice = missing.Count == 0 ? "" :
            "缺少字形  " + string.Join("、", missing.Take(12)) + (missing.Count > 12 ? $" 等 {missing.Count} 个" : "");
        if (skipped.Count > 0)
            notice += (notice.Length == 0 ? "" : "  ·  ") + "部分字形超出预览内存上限，可减少预览字符或缩小裁切区域。";
        return notice;

        void Draw(Glyph glyph)
        {
            var style = layout.Glyphs[glyph.Id];
            if (!skipped.Contains(glyph.Id) && glyph.ImageId is Guid id && sources.TryGetValue(id, out var source))
            {
                if (!current.TryGetValue(glyph.Id, out var rendered))
                {
                    var cost = (long)style.Bounds.Width * style.Bounds.Height * 4;
                    if (bytes + cost > MaxPreviewBytes || style.Effects.IsActive &&
                        (style.Bounds.Width > GlyphRenderer.MaxSide || style.Bounds.Height > GlyphRenderer.MaxSide))
                        skipped.Add(glyph.Id);
                    else
                    {
                        bytes += cost;
                        if (!_rendered.TryGetValue(glyph.Id, out rendered) || !ReferenceEquals(rendered.Source, source.Identity) ||
                            rendered.Crop != glyph.Bounds || rendered.Effects != style.Effects)
                            rendered = new Rendered(source.Identity, glyph.Bounds, style.Effects,
                                style.Effects.IsActive ? GlyphRenderer.Render(source, glyph, style) :
                                SourceImage.DetachedCrop(source.Bitmap, glyph.Bounds));
                        current.Add(glyph.Id, rendered);
                    }
                }
                if (!skipped.Contains(glyph.Id) && rendered is not null)
                {
                    var bounds = new Rect(x + style.XOffset, y + style.YOffset, style.Bounds.Width, style.Bounds.Height);
                    _draws.Add((rendered.Image, bounds));
                    logicalBounds.Union(bounds);
                }
            }
            x += style.Advance;
            logicalBounds.Union(new Point(x, y));
        }
    }

    protected override void OnRender(DrawingContext context)
    {
        foreach (var (image, bounds) in _draws)
        {
            var translated = bounds;
            translated.Offset(_origin);
            context.DrawImage(image, translated);
        }
    }
}
