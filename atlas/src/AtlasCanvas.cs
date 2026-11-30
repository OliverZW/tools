using System.Numerics;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace AtlasEditor;

public sealed class AtlasCanvas : FrameworkElement
{
    private const int Ruler = 26;
    private static readonly Geometry EmptyIcon = Geometry.Parse("M 2,2 H 32 V 32 H 2 Z M 2,11 H 32 M 12,11 V 32 M 20,11 V 21 H 32");
    private AtlasPage? _page;
    private HashSet<Guid> _selection = [];
    private HashSet<Guid> _invalid = [];
    private Point _origin;
    private Point _start;
    private Point _startOrigin;
    private double _zoom = 1;
    private bool _panning;
    private bool _showBounds = true;
    private bool _autoFit = true;
    private bool _selectable = true;
    private string? _emptyMessage;
    private Rect ArtViewport => new(Ruler, Ruler, Math.Max(0, ActualWidth - Ruler), Math.Max(0, ActualHeight - Ruler));
    private Point ViewCenter => new((ActualWidth + Ruler) / 2, (ActualHeight + Ruler) / 2);

    public event Action<Guid?, bool>? SelectionRequested;
    public event Action<double>? ZoomChanged;

    public AtlasCanvas()
    {
        Focusable = true;
        ClipToBounds = true;
        Appearance.RedrawOnChange(this);
        SizeChanged += (_, _) =>
        {
            if (_page is not null && _autoFit)
                Fit();
            InvalidateVisual();
        };
    }

    public bool ShowBounds
    {
        get => _showBounds;
        set { _showBounds = value; InvalidateVisual(); }
    }

    public void SetPage(AtlasPage? page, IEnumerable<Guid> selection, IEnumerable<Guid> errors, bool fit,
        string? emptyMessage = null, bool selectable = true)
    {
        var samePage = ReferenceEquals(_page, page);
        var changed = _page?.Number != page?.Number;
        var sizeChanged = _page?.Width != page?.Width || _page?.Height != page?.Height;
        var selectionChanged = !_selection.SetEquals(selection);
        var errorsChanged = !_invalid.SetEquals(errors);
        var redraw = !samePage || page is null && _emptyMessage != emptyMessage || selectionChanged || errorsChanged;
        _page = page;
        _emptyMessage = emptyMessage;
        _selectable = selectable;
        if (selectionChanged)
            _selection = selection.ToHashSet();
        if (errorsChanged)
            _invalid = errors.ToHashSet();
        if (fit || changed || _autoFit && sizeChanged)
            Fit();
        if (redraw)
            InvalidateVisual();
    }

    public void SetSelection(IEnumerable<Guid> selection)
    {
        if (_selection.SetEquals(selection))
            return;
        _selection = selection.ToHashSet();
        InvalidateVisual();
    }

    public void Fit()
    {
        var view = ArtViewport;
        if (_page is null || view.Width < 40 || view.Height < 44)
            return;
        _autoFit = true;
        _zoom = Math.Clamp(Math.Min((view.Width - 56) / _page.Width, (view.Height - 64) / _page.Height), 0.025, 8);
        SetOrigin(new Point(ViewCenter.X - _page.Width * _zoom / 2, ViewCenter.Y - _page.Height * _zoom / 2));
        UpdateZoom();
    }

    public void ZoomBy(double factor) => ZoomAt(ViewCenter, factor);
    public void ActualPixels() => ZoomAt(ViewCenter, 1 / (_zoom * VisualTreeHelper.GetDpi(this).DpiScaleX));

    public void Locate(Sprite sprite)
    {
        if (sprite.Position is not { } position)
            return;
        _autoFit = false;
        var rect = sprite.Footprint(position);
        SetOrigin(new Point(ViewCenter.X - (rect.X + rect.W / 2.0) * _zoom,
            ViewCenter.Y - (rect.Y + rect.H / 2.0) * _zoom));
        InvalidateVisual();
    }

    private void ZoomAt(Point mouse, double factor)
    {
        if (_page is null)
            return;
        _autoFit = false;
        var previous = _zoom;
        _zoom = Math.Clamp(previous * factor, 0.025, 32);
        SetOrigin(mouse + (_origin - mouse) * (_zoom / previous));
        UpdateZoom();
    }

    private void SetOrigin(Point origin)
    {
        var dpi = VisualTreeHelper.GetDpi(this);
        _origin = IsActualSize(_zoom * dpi.DpiScaleX)
            ? new Point(Math.Round(origin.X * dpi.DpiScaleX) / dpi.DpiScaleX,
                Math.Round(origin.Y * dpi.DpiScaleY) / dpi.DpiScaleY)
            : origin;
    }

    private void UpdateZoom()
    {
        var zoom = _zoom * VisualTreeHelper.GetDpi(this).DpiScaleX;
        var sampling = IsActualSize(zoom) ? BitmapScalingMode.NearestNeighbor
            : zoom < 1 ? BitmapScalingMode.HighQuality : BitmapScalingMode.Linear;
        RenderOptions.SetBitmapScalingMode(this, sampling);
        ZoomChanged?.Invoke(zoom);
        InvalidateVisual();
    }

    private static bool IsActualSize(double zoom) => Math.Abs(zoom - 1) < 1e-9;

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        if (_autoFit)
            Fit();
        else
            ZoomAt(ViewCenter, oldDpi.DpiScaleX / newDpi.DpiScaleX);
    }

    protected override void OnRender(DrawingContext dc)
    {
        var accent = ThemeBrush("AccentBrush");
        dc.DrawRectangle(ThemeBrush("CanvasBrush"), null, new Rect(RenderSize));
        dc.DrawRectangle(ThemeBrush("CanvasGridBrush"), null, new Rect(RenderSize));
        if (_page is null)
        {
            var center = new Point(ActualWidth / 2, ActualHeight / 2);
            dc.DrawRoundedRectangle(ThemeBrush("SelectedBrush"), new Pen(ThemeBrush("SelectionBorderBrush"), 1),
                new Rect(center.X - 34, center.Y - 74, 68, 64), 14, 14);
            dc.PushTransform(new TranslateTransform(center.X - 17, center.Y - 59));
            dc.DrawGeometry(null, new Pen(accent, 1.5), EmptyIcon);
            dc.Pop();
            DrawCentered(dc, _emptyMessage is null ? "此文件夹暂无图集" : "图集预览", 19, ThemeBrush("TextBrush"), 8);
            DrawCentered(dc, _emptyMessage ?? "拖入图片、目录或 PLIST", 13, ThemeBrush("MutedTextBrush"), 39);
            return;
        }

        var viewport = ArtViewport;
        dc.PushClip(new RectangleGeometry(viewport));
        var pageRect = Screen(new Area(0, 0, _page.Width, _page.Height));
        var shadow = ThemeBrush("CanvasShadowBrush");
        var outline = ThemeBrush("CanvasOutlineBrush");
        dc.DrawRectangle(shadow, new Pen(shadow, 5),
            new Rect(pageRect.X + 3, pageRect.Y + 5, pageRect.Width, pageRect.Height));
        dc.DrawRectangle(ThemeBrush("TransparencyBrush"), new Pen(outline, 1), pageRect);
        var zoom = _zoom * VisualTreeHelper.GetDpi(this).DpiScaleX;
        foreach (var sprite in _page.Sprites)
        {
            var position = sprite.Position!;
            var rect = Screen(sprite.Footprint(position));
            if (!viewport.IntersectsWith(rect))
                continue;
            var bounds = sprite.Bounds;
            var edge = Math.Max(bounds.W, bounds.H);
            var displayEdge = (int)BitOperations.RoundUpToPowerOf2((uint)Math.Max(128, Math.Ceiling(edge * Math.Min(zoom, 1))));
            var tile = sprite.Asset.Preview(bounds, displayEdge);
            if (position.Rotated)
            {
                dc.PushTransform(new RotateTransform(90, rect.Right, rect.Top));
                dc.DrawImage(tile, new Rect(rect.Right, rect.Top, rect.Height, rect.Width));
                dc.Pop();
            }
            else
                dc.DrawImage(tile, rect);
        }

        var error = ThemeBrush("ErrorBrush");
        var errorText = ThemeBrush("ErrorOnFillBrush");
        var accentText = ThemeBrush("AccentTextBrush");
        foreach (var sprite in _page.Sprites)
        {
            var position = sprite.Position!;
            var rect = Screen(sprite.Footprint(position));
            if (!viewport.IntersectsWith(rect))
                continue;
            var selected = _selection.Contains(sprite.Id);
            var invalid = _invalid.Contains(sprite.Id);
            var color = invalid ? error : selected ? accent : outline;
            if (_showBounds || selected || invalid)
                dc.DrawRectangle(null, new Pen(color, selected ? 1.5 : 0.7), rect);
            if (selected && rect.Width > 24 && rect.Height > 18)
            {
                foreach (var point in new[] { rect.TopLeft, rect.TopRight, rect.BottomLeft, rect.BottomRight })
                    dc.DrawRectangle(color, null, new Rect(point.X - 2, point.Y - 2, 4, 4));
                var tag = LabelText(sprite.Name, 11, invalid ? errorText : accentText);
                tag.Trimming = TextTrimming.CharacterEllipsis;
                tag.MaxTextWidth = Math.Max(20, Math.Min(205, viewport.Width - 20));
                var x = Math.Clamp(rect.X, viewport.Left + 2, Math.Max(viewport.Left + 2, viewport.Right - tag.Width - 14));
                var y = rect.Y - 24 >= viewport.Top ? rect.Y - 24 : Math.Min(viewport.Bottom - 23, rect.Bottom + 3);
                var box = new Rect(x, y, tag.Width + 12, 20);
                dc.DrawRoundedRectangle(color, null, box, 4, 4);
                dc.DrawText(tag, new Point(box.X + 6, box.Y + (box.Height - tag.Height) / 2));
            }
        }
        dc.Pop();
        DrawRulers(dc, _page);
    }

    private void DrawRulers(DrawingContext dc, AtlasPage page)
    {
        var fill = ThemeBrush("RulerBrush");
        var hint = ThemeBrush("MutedTextBrush");
        dc.DrawRectangle(fill, null, new Rect(0, 0, ActualWidth, Ruler));
        dc.DrawRectangle(fill, null, new Rect(0, Ruler, Ruler, Math.Max(0, ActualHeight - Ruler)));
        var pen = new Pen(ThemeBrush("RulerMarkBrush"), 1);
        dc.DrawLine(pen, new Point(0, Ruler - 0.5), new Point(ActualWidth, Ruler - 0.5));
        dc.DrawLine(pen, new Point(Ruler - 0.5, 0), new Point(Ruler - 0.5, ActualHeight));
        var unit = LabelText("px", 10, hint);
        dc.DrawText(unit, new Point((Ruler - unit.Width) / 2, (Ruler - unit.Height) / 2));

        var step = 1;
        while (step * _zoom < 13)
            step *= 2;
        DrawAxis(horizontal: true, page.Width, _origin.X, ActualWidth);
        DrawAxis(horizontal: false, page.Height, _origin.Y, ActualHeight);

        void DrawAxis(bool horizontal, int length, double origin, double end)
        {
            if (end <= Ruler)
                return;
            var band = horizontal ? new Rect(Ruler, 0, end - Ruler, Ruler) : new Rect(0, Ruler, Ruler, end - Ruler);
            dc.PushClip(new RectangleGeometry(band));
            var start = (int)Math.Clamp(Math.Ceiling((Ruler - origin) / (step * _zoom)) * step, 0, length + 1);
            for (var value = start; value <= length; value += step)
            {
                var at = origin + value * _zoom;
                if (at > end)
                    break;
                var major = value % (step * 4) == 0;
                var mark = major ? 8 : 4;
                var from = horizontal ? new Point(at, Ruler - mark - 1) : new Point(Ruler - mark - 1, at);
                var to = horizontal ? new Point(at, Ruler - 1) : new Point(Ruler - 1, at);
                dc.DrawLine(pen, from, to);
                if (!major)
                    continue;
                var text = LabelText(value.ToString(System.Globalization.CultureInfo.InvariantCulture), 9, hint);
                var labelAt = horizontal ? new Point(at + 3, 3) : new Point(Math.Max(1, Ruler - 7 - text.Width), at + 3);
                dc.DrawText(text, labelAt);
            }
            dc.Pop();
        }
    }

    private Rect Screen(Area area) => new(_origin.X + area.X * _zoom, _origin.Y + area.Y * _zoom,
        area.W * _zoom, area.H * _zoom);

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        base.OnMouseDown(e);
        Focus();
        _start = e.GetPosition(this);
        if (e.ChangedButton is MouseButton.Middle or MouseButton.Right ||
            e.ChangedButton == MouseButton.Left && Keyboard.IsKeyDown(Key.Space))
        {
            _panning = true;
            _startOrigin = _origin;
            CaptureMouse();
            e.Handled = true;
            return;
        }
        if (!_selectable || e.ChangedButton != MouseButton.Left || !ArtViewport.Contains(_start))
            return;
        var hit = _page?.Sprites.LastOrDefault(sprite => Screen(sprite.Footprint(sprite.Position!)).Contains(_start));
        var toggle = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        SelectionRequested?.Invoke(hit?.Id, toggle);
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (!_panning)
            return;
        _autoFit = false;
        SetOrigin(_startOrigin + (e.GetPosition(this) - _start));
        InvalidateVisual();
    }

    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        if (!_panning)
            return;
        ReleaseMouseCapture();
        e.Handled = true;
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        _panning = false;
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        ZoomAt(e.GetPosition(this), Math.Pow(1.25, e.Delta / 120.0));
        e.Handled = true;
    }

    private FormattedText LabelText(string text, int size, Brush foreground) =>
        new(text, System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            new Typeface("Microsoft YaHei UI"), size, foreground, VisualTreeHelper.GetDpi(this).PixelsPerDip);

    private void DrawCentered(DrawingContext dc, string text, int size, Brush foreground, int dy)
    {
        var label = LabelText(text, size, foreground);
        dc.DrawText(label, new Point((ActualWidth - label.Width) / 2, (ActualHeight - label.Height) / 2 + dy));
    }

    private Brush ThemeBrush(string key) => (Brush)FindResource(key);
}
