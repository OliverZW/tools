using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using ShapePath = System.Windows.Shapes.Path;

namespace BehaviorTreeEditor;

public partial class MainWindow
{
    private const double NodeWidth = 180;
    private const double NodeHeight = 76;
    private const double GridPitch = 24;
    private const int GridCells = 4;
    private const double MinZoom = 0.25;
    private const double MaxZoom = 2.6;
    private const string PaletteFormat = "BehaviorTreeEditor.NodeType";
    private enum NodeCategory { Composite, Decorator, Leaf, Unknown }

    private sealed record NodeAppearance(Geometry Icon, string Tone, NodeCategory Category, string Rule, string? Role = null)
    {
        public string Ink => Tone + "Brush";
        public string Wash => Tone + "WashBrush";
        public string CategoryLabel => Category switch
        {
            NodeCategory.Composite => "组合节点",
            NodeCategory.Decorator => "装饰节点",
            NodeCategory.Leaf => "叶子节点",
            _ => "未知节点"
        };
        public string Label => Role is null ? CategoryLabel : $"{CategoryLabel} · {Role}";
    }
    private sealed record NodeVisual(GraphNode Node, bool IsRoot, Border Tile, TextBlock Title, TextBlock Subtitle, string Category)
    {
        public bool? Selected { get; set; }
    }

    private sealed record GraphEdge(GraphNode Parent, GraphNode Child, ShapePath Line, Border? OrderBadge)
    {
        public bool? Related { get; set; }
    }

    private readonly Dictionary<string, NodeVisual> nodeVisuals = new(StringComparer.Ordinal);
    private readonly Dictionary<(string ParentId, int Slot), GraphEdge> edges = [];
    private readonly HashSet<(string ParentId, int Slot)> visibleEdges = [];
    private readonly MatrixTransform camera = new();
    private TreeDocument? renderedTree;
    private ContextMenu? graphNodeMenu;
    private ShapePath? connectionPreview;
    private DrawingBrush? grid;
    private double scale = 1;
    private double displayedScale;
    private Vector offset;
    private GraphNode? dragNode;
    private GraphEdge[]? dragEdges;
    private Point gestureStart;
    private Point nodeStart;
    private Point dragPosition;
    private Vector panStart;
    private bool panning;
    private Point paletteStart;
    private NodeChoice? paletteDrag;

    private NodeAppearance AppearanceOf(string type)
    {
        var (icon, color, category, rule, role) = type switch
        {
            "sequence" => ("IconFlow", "Flow", NodeCategory.Composite, "按编号执行。任一子节点失败即结束，全部成功时返回成功。", null),
            "selector" => ("IconBranch", "Flow", NodeCategory.Composite, "按编号尝试。任一子节点成功即结束，全部失败时返回失败。", null),
            "parallel" => ("IconParallel", "Flow", NodeCategory.Composite, "每帧按编号推进。任一子节点失败时取消仍在运行的分支，全部成功时返回成功。", null),
            "invert" => ("IconInvert", "Decorator", NodeCategory.Decorator, "交换子节点的成功与失败结果，运行中状态直接返回。", null),
            "repeat" => ("IconRepeat", "Decorator", NodeCategory.Decorator, "重复执行一个子节点，每帧最多完成一次。任一次失败即结束。", null),
            "forceSuccess" => ("IconCheck", "Decorator", NodeCategory.Decorator, "等待子节点结束，再返回成功。", null),
            "retry" => ("IconRepeat", "Decorator", NodeCategory.Decorator, "失败后从下一帧重试，次数包含首次尝试。成功或用尽次数时结束。", null),
            "timeout" => ("IconClock", "Decorator", NodeCategory.Decorator, "从进入后的下一帧开始计时。达到时限时取消正在运行的子树并返回失败。", null),
            "blackboardGuard" => ("IconEquals", "Decorator", NodeCategory.Decorator, "每次推进前比较黑板值的类型和值。不匹配时取消正在运行的子树并返回失败。", null),
            "wait" => ("IconClock", "Leaf", NodeCategory.Leaf, "等待指定秒数后返回成功。", null),
            "success" => ("IconCheck", "Leaf", NodeCategory.Leaf, "立即返回成功。", null),
            "failure" => ("IconCross", "Leaf", NodeCategory.Leaf, "立即返回失败。", null),
            "blackboardSet" => ("IconBoard", "Board", NodeCategory.Leaf, "把指定值写入黑板后返回成功。", "赋值"),
            ProjectFormat.BlackboardComparison => ("IconEquals", "Board", NodeCategory.Leaf, "按运算符比较黑板值与指定值，条件成立时返回成功。", "条件"),
            ProjectFormat.RunSubtree =>
                ("IconStack", "Subtree", NodeCategory.Leaf, "执行目标树并返回其结果。目标树与当前树共享运行实例的黑板。", "子树"),
            _ when type.StartsWith("script:", StringComparison.Ordinal) =>
                ("IconCode", "Script", NodeCategory.Leaf, "执行游戏中注册的任务并使用其返回状态。", "任务"),
            _ => ("IconCode", "Script", NodeCategory.Unknown, "此类型需要有效的节点定义才能导出。", (string?)null)
        };
        return new NodeAppearance((Geometry)FindResource(icon), color, category, rule, role);
    }

    private void InitializeCanvas()
    {
        World.RenderTransform = camera;
        graphNodeMenu = CreateNodeMenu();
        var menu = new ContextMenu();
        var position = new Point();
        var addSubtree = EditorChrome.Item("运行子树…", (_, _) => AddNode(ProjectFormat.RunSubtree, position, avoidOverlap: true));
        menu.Items.Add(addSubtree);
        Viewport.ContextMenuOpening += (_, e) =>
        {
            var point = e.CursorLeft < 0 ? CanvasCenter() : Mouse.GetPosition(Viewport);
            position = NodeTopLeft(point);
            addSubtree.IsEnabled = ActiveTree is not null;
        };
        Viewport.ContextMenu = menu;
        RefreshCanvasGrid();
    }

    private void RefreshCanvasGrid()
    {
        var tileSize = GridPitch * GridCells;
        var group = new DrawingGroup();
        group.Children.Add(new GeometryDrawing(Brushes.Transparent, null, new RectangleGeometry(new Rect(0, 0, tileSize, tileSize))));
        var dot = (Brush)FindResource("GridDotBrush");
        var anchor = (Brush)FindResource("GridAnchorBrush");
        for (int row = 0; row < GridCells; row++)
            for (int column = 0; column < GridCells; column++)
            {
                bool major = row == 0 && column == 0;
                var radius = major ? 1.4 : 0.92;
                group.Children.Add(new GeometryDrawing(major ? anchor : dot, null,
                    new EllipseGeometry(new Point(2 + column * GridPitch, 2 + row * GridPitch), radius, radius)));
            }
        group.Freeze();
        grid = new DrawingBrush(group)
        {
            TileMode = TileMode.Tile,
            ViewboxUnits = BrushMappingMode.Absolute,
            Viewbox = new Rect(0, 0, tileSize, tileSize),
            ViewportUnits = BrushMappingMode.Absolute,
            Stretch = Stretch.Fill
        };
        CanvasGrid.Background = grid;
        UpdateCamera();
    }

    private void UpdateCamera()
    {
        var matrix = new Matrix(scale, 0, 0, scale, offset.X, offset.Y);
        if (camera.Matrix != matrix) camera.Matrix = matrix;
        var step = Math.Max(12, GridPitch * scale) * GridCells;
        if (grid is not null)
        {
            var tile = new Rect(offset.X % step, offset.Y % step, step, step);
            if (grid.Viewport != tile) grid.Viewport = tile;
        }
        if (displayedScale == scale) return;
        displayedScale = scale;
        ZoomLabel.Text = $"{scale:P0}".Replace(" ", "");
        ZoomOutButton.IsEnabled = scale > MinZoom;
        ZoomInButton.IsEnabled = scale < MaxZoom;
    }

    private Point ToWorld(Point point) => new((point.X - offset.X) / scale, (point.Y - offset.Y) / scale);

    private void FitCanvas()
    {
        var viewWidth = Viewport.ActualWidth;
        var viewHeight = Viewport.ActualHeight;
        if (viewWidth < 20 || viewHeight < 20) return;
        if (ActiveTree is not { Nodes.Count: > 0 } tree)
        {
            scale = 1;
            offset = default;
        }
        else
        {
            var left = tree.Nodes.Min(node => node.X);
            var top = tree.Nodes.Min(node => node.Y);
            var width = Math.Max(NodeWidth, tree.Nodes.Max(node => node.X) - left + NodeWidth);
            var height = Math.Max(NodeHeight, tree.Nodes.Max(node => node.Y) - top + NodeHeight);
            scale = Math.Clamp(Math.Min((viewWidth - 72) / width, (viewHeight - 100) / height), MinZoom, 1.15);
            offset = new Vector((viewWidth - width * scale) / 2 - left * scale, (viewHeight - height * scale) / 2 - top * scale);
        }
        UpdateCamera();
    }

    private void CenterNode(GraphNode node)
    {
        offset = new Vector(Viewport.ActualWidth / 2 - (node.X + NodeWidth / 2) * scale,
            Viewport.ActualHeight / 2 - (node.Y + NodeHeight / 2) * scale);
        UpdateCamera();
    }

    private void RenderGraph()
    {
        var tree = ActiveTree;
        if (!ReferenceEquals(renderedTree, tree))
        {
            dragNode = null;
            dragEdges = null;
            if (Mouse.Captured == Viewport) Mouse.Capture(null);
            World.Children.Clear();
            edges.Clear();
            nodeVisuals.Clear();
            connectionPreview = null;
            renderedTree = tree;
            UpdateConnectionHint();
        }
        CanvasEmpty.Visibility = tree is null || tree.Nodes.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        CanvasEmptyLabel.Text = tree is null ? "先在左侧新建行为树" : "从节点库拖入第一个节点";
        if (tree is null) return;

        var index = tree.Nodes.ToDictionary(node => node.Id, StringComparer.Ordinal);
        if (dragNode is { } dragged && (!index.TryGetValue(dragged.Id, out var current) || current != dragged))
        {
            dragNode = null;
            dragEdges = null;
            if (Mouse.Captured == Viewport) Mouse.Capture(null);
        }
        foreach (var id in nodeVisuals.Keys.Where(id => !index.ContainsKey(id)).ToArray())
        {
            World.Children.Remove(nodeVisuals[id].Tile);
            nodeVisuals.Remove(id);
        }
        foreach (var node in tree.Nodes)
        {
            bool isRoot = node.Id == tree.RootId;
            if (!nodeVisuals.TryGetValue(node.Id, out var visual) || visual.Node != node || visual.IsRoot != isRoot)
            {
                if (visual is not null) World.Children.Remove(visual.Tile);
                visual = CreateNode(node, isRoot);
                nodeVisuals[node.Id] = visual;
                World.Children.Add(visual.Tile);
            }
            UpdateNodeContent(visual);
            PlaceNode(visual.Tile, node == dragNode ? dragPosition : new Point(node.X, node.Y));
        }

        visibleEdges.Clear();
        foreach (var node in tree.Nodes)
        {
            bool ordered = node.Type is "sequence" or "selector" or "parallel";
            for (int i = 0; i < node.Children.Count; i++)
            {
                if (!index.TryGetValue(node.Children[i], out var child)) continue;
                var key = (node.Id, i);
                visibleEdges.Add(key);
                if (!edges.TryGetValue(key, out var edge) || edge.Parent != node || edge.Child != child)
                {
                    if (edge is not null) RemoveEdgeVisual(edge);
                    edge = new GraphEdge(node, child, NewLine(), ordered ? CreateOrderBadge(node, child, i + 1) : null);
                    edges[key] = edge;
                    World.Children.Add(edge.Line);
                    if (edge.OrderBadge is { } badge) World.Children.Add(badge);
                }
                UpdateEdgeGeometry(edge, dragNode, dragPosition);
            }
        }
        foreach (var key in edges.Keys.Where(key => !visibleEdges.Contains(key)).ToArray())
        {
            RemoveEdgeVisual(edges[key]);
            edges.Remove(key);
        }
        if (dragEdges is not null && dragNode is { } moving) dragEdges = ConnectedEdges(moving);
        UpdateNodeSelection();
    }

    private void RemoveEdgeVisual(GraphEdge edge)
    {
        World.Children.Remove(edge.Line);
        if (edge.OrderBadge is { } badge) World.Children.Remove(badge);
    }

    private ShapePath NewLine() => new()
    {
        IsHitTestVisible = false,
        StrokeThickness = 2,
        StrokeStartLineCap = PenLineCap.Round,
        StrokeEndLineCap = PenLineCap.Round
    };

    private static Border CreateOrderBadge(GraphNode parent, GraphNode child, int order)
    {
        var number = new TextBlock
        {
            Text = order.ToString(System.Globalization.CultureInfo.InvariantCulture), FontSize = 11,
            FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center,
            TextAlignment = TextAlignment.Center
        };
        number.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
        var badge = new Border
        {
            Name = "ChildOrderBadge", Tag = (parent.Id, child.Id), Child = number,
            MinWidth = 20, Height = 20, Padding = new Thickness(3, 0, 3, 0), CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1), IsHitTestVisible = false
        };
        badge.SetResourceReference(Border.BackgroundProperty, "PanelBrush");
        Panel.SetZIndex(badge, 1);
        return badge;
    }

    private NodeVisual CreateNode(GraphNode node, bool isRoot)
    {
        var builtin = ProjectFormat.BuiltInFor(node.Type);
        var appearance = AppearanceOf(node.Type);
        var category = isRoot ? $"根节点 · {appearance.Label}" : appearance.Label;
        var tile = new Border
        {
            Width = NodeWidth, Height = NodeHeight, CornerRadius = new CornerRadius(10),
            BorderThickness = new Thickness(1.25), Tag = node.Id,
            Cursor = Cursors.SizeAll,
            ContextMenu = graphNodeMenu
        };
        var content = new Grid();
        tile.Child = content;

        var icon = new ShapePath
        {
            Style = (Style)FindResource("Glyph"), Data = appearance.Icon, Width = 16, Height = 16
        };
        icon.SetResourceReference(Shape.StrokeProperty, appearance.Ink);
        var badge = new Border
        {
            Width = 32, Height = 34, Margin = new Thickness(10, 0, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center,
            CornerRadius = new CornerRadius(8), Child = icon
        };
        badge.SetResourceReference(Border.BackgroundProperty, appearance.Wash);
        content.Children.Add(badge);
        var description = new StackPanel { Margin = new Thickness(50, 0, 9, 0), VerticalAlignment = VerticalAlignment.Center };
        var title = new TextBlock
        {
            FontSize = 13, FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        description.Children.Add(title);
        var classification = new TextBlock
        {
            Text = category, FontSize = 11.5, Margin = new Thickness(0, 2, 0, 0),
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        classification.SetResourceReference(TextBlock.ForegroundProperty, isRoot ? "AccentBrush" : "MutedTextBrush");
        description.Children.Add(classification);
        var subtitle = new TextBlock
        {
            FontSize = 11.5, TextTrimming = TextTrimming.CharacterEllipsis, Visibility = Visibility.Collapsed
        };
        subtitle.SetResourceReference(TextBlock.ForegroundProperty, "MutedTextBrush");
        description.Children.Add(subtitle);
        content.Children.Add(description);

        if (!isRoot)
            content.Children.Add(Port(node, false, appearance.Ink));
        if (builtin is { Max: > 0 })
            content.Children.Add(Port(node, true, appearance.Ink));

        tile.MouseLeftButtonDown += (_, e) => StartNodeDrag(node, e);
        tile.PreviewMouseRightButtonDown += (_, _) => SelectNode(node.Id);
        return new NodeVisual(node, isRoot, tile, title, subtitle, category);
    }

    private void RefreshNodeContent(GraphNode node)
    {
        if (nodeVisuals.TryGetValue(node.Id, out var visual) && visual.Node == node)
            UpdateNodeContent(visual);
    }

    private void UpdateNodeContent(NodeVisual visual)
    {
        var node = visual.Node;
        var name = ProjectFormat.NodeName(project, node);
        var detail = node.Type switch
        {
            "wait" when node.Args.Count == 1 => $"{node.Args[0].Value} 秒",
            "repeat" when node.Args.Count == 1 => $"{node.Args[0].Value} 次",
            "retry" when node.Args.Count == 1 => $"最多尝试 {node.Args[0].Value} 次",
            "timeout" when node.Args.Count == 1 => $"限时 {node.Args[0].Value} 秒",
            _ when ProjectFormat.UsesBlackboardValue(node.Type) => BlackboardSummary(node),
            ProjectFormat.RunSubtree => SubtreeTargetName(node.TargetTreeId),
            _ when ProjectFormat.TaskFor(project, node.Type) is { } task => task.Id,
            _ when !string.IsNullOrWhiteSpace(node.Label) => ProjectFormat.TypeName(project, node.Type),
            _ when ProjectFormat.BuiltInFor(node.Type) is { Max: > 0 } => $"{node.Children.Count} 个子节点",
            _ => null
        };
        var visibility = detail is null ? Visibility.Collapsed : Visibility.Visible;
        if (visual.Tile.ToolTip is not null && visual.Title.Text == name &&
            visual.Subtitle.Text == (detail ?? "") && visual.Subtitle.Visibility == visibility)
            return;
        visual.Title.Text = name;
        visual.Subtitle.Text = detail ?? "";
        visual.Subtitle.Visibility = visibility;
        visual.Tile.ToolTip = detail is null ? $"{name}\n{visual.Category}" : $"{name}\n{visual.Category}\n{detail}";
    }

    private string SubtreeTargetName(string? targetId) =>
        project.Trees.Find(tree => tree.Id == targetId)?.Name ?? "目标树缺失";

    private static string BlackboardSummary(GraphNode node)
    {
        var key = node.Args.Find(arg => arg.Key == "key")?.Value;
        var value = node.Args.Find(arg => arg.Key == "value");
        var operation = node.Type == "blackboardSet" ? "←" : ProjectFormat.ComparisonOperator(node);
        var display = value?.Kind == "string" ? JsonSerializer.Serialize(value.Value, ProjectFormat.Json) : value?.Value;
        return $"{key ?? "未设置键"} {operation} {display ?? "未设置值"}";
    }

    private Ellipse Port(GraphNode node, bool output, string tint)
    {
        var port = new Ellipse
        {
            Width = 14, Height = 14, StrokeThickness = 2,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = output ? VerticalAlignment.Bottom : VerticalAlignment.Top,
            Margin = output ? new Thickness(0, 0, 0, -7) : new Thickness(0, -7, 0, 0),
            Cursor = Cursors.Hand,
            ToolTip = output ? "从此处连出" : "连接到此节点"
        };
        port.SetResourceReference(Shape.StrokeProperty, tint);
        port.SetResourceReference(Shape.FillProperty, "PanelBrush");
        port.MouseEnter += (_, _) => port.SetResourceReference(Shape.FillProperty, tint);
        port.MouseLeave += (_, _) => port.SetResourceReference(Shape.FillProperty, "PanelBrush");
        port.MouseLeftButtonDown += (_, e) =>
        {
            Viewport.Focus();
            if (output) StartConnection(node);
            else if (connectingFrom is not null) ConnectTo(node);
            else SelectNode(node.Id);
            e.Handled = true;
        };
        return port;
    }

    private static void PlaceNode(Border visual, Point position)
    {
        if (Canvas.GetLeft(visual) != position.X) Canvas.SetLeft(visual, position.X);
        if (Canvas.GetTop(visual) != position.Y) Canvas.SetTop(visual, position.Y);
    }

    private static Point Input(GraphNode node) => new(node.X + NodeWidth / 2, node.Y);
    private static Point Output(GraphNode node) => new(node.X + NodeWidth / 2, node.Y + NodeHeight);

    private static bool UpdateCurve(ShapePath line, Point start, Point end)
    {
        var bend = Math.Max(35, Math.Abs(end.Y - start.Y) * 0.42);
        var firstControl = start + new Vector(0, bend);
        var secondControl = end - new Vector(0, bend);
        if (line.Data is PathGeometry geometry)
        {
            var figure = geometry.Figures[0];
            var segment = (BezierSegment)figure.Segments[0];
            if (figure.StartPoint == start && segment.Point3 == end) return false;
            figure.StartPoint = start;
            segment.Point1 = firstControl;
            segment.Point2 = secondControl;
            segment.Point3 = end;
        }
        else
        {
            var figure = new PathFigure { StartPoint = start, IsFilled = false };
            figure.Segments.Add(new BezierSegment(firstControl, secondControl, end, true));
            line.Data = new PathGeometry([figure]);
        }
        return true;
    }

    private static void UpdateEdgeGeometry(GraphEdge edge, GraphNode? moved = null, Point position = default)
    {
        var start = edge.Parent == moved ? position + new Vector(NodeWidth / 2, NodeHeight) : Output(edge.Parent);
        var end = edge.Child == moved ? position + new Vector(NodeWidth / 2, 0) : Input(edge.Child);
        if (!UpdateCurve(edge.Line, start, end) || edge.OrderBadge is not { } badge) return;
        var curve = (PathGeometry)edge.Line.Data;
        curve.GetPointAtFractionLength(0.82, out var point, out _);
        Canvas.SetLeft(badge, point.X + 6);
        Canvas.SetTop(badge, point.Y - badge.Height / 2);
    }

    private void UpdateNodeSelection()
    {
        foreach (var (id, visual) in nodeVisuals)
        {
            bool selected = id == activeNodeId || id == connectingFrom;
            if (visual.Selected == selected) continue;
            visual.Selected = selected;
            visual.Tile.SetResourceReference(Border.BorderBrushProperty, selected || visual.IsRoot ? "AccentBrush" : "NodeBorderBrush");
            visual.Tile.SetResourceReference(Border.BackgroundProperty, selected ? "SelectedBrush" : visual.IsRoot ? "RootNodeBrush" : "NodeBrush");
            visual.Tile.BorderThickness = new Thickness(selected ? 1.75 : 1.25);
            Panel.SetZIndex(visual.Tile, selected ? 3 : 2);
        }
        foreach (var edge in edges.Values)
        {
            var (parent, child, line, badge) = edge;
            bool related = parent.Id == activeNodeId || child.Id == activeNodeId;
            if (edge.Related != related)
            {
                edge.Related = related;
                line.SetResourceReference(Shape.StrokeProperty, related ? "AccentBrush" : "WireBrush");
                badge?.SetResourceReference(Border.BorderBrushProperty, related ? "AccentBrush" : "WireBrush");
            }
            var thickness = parent.Id == activeNodeId && child.Id == highlightedChild ? 3 : related ? 2.2 : 1.8;
            if (line.StrokeThickness != thickness) line.StrokeThickness = thickness;
        }
    }

    private void StartNodeDrag(GraphNode node, MouseButtonEventArgs e)
    {
        if (ActiveTree is null || panning) return;
        Viewport.Focus();
        if (connectingFrom is not null)
        {
            ConnectTo(node);
            e.Handled = true;
            return;
        }
        SelectNode(node.Id);
        gestureStart = e.GetPosition(Viewport);
        nodeStart = new Point(node.X, node.Y);
        dragPosition = nodeStart;
        dragNode = node;
        Mouse.Capture(Viewport);
        e.Handled = true;
    }

    private void ViewportMouseDown(object sender, MouseButtonEventArgs e)
    {
        Viewport.Focus();
        if (e.ChangedButton == MouseButton.Middle && dragNode is null)
        {
            panning = true;
            gestureStart = e.GetPosition(Viewport);
            panStart = offset;
            Viewport.Cursor = Cursors.SizeAll;
            Mouse.Capture(Viewport);
            e.Handled = true;
        }
        else if (e.ChangedButton == MouseButton.Left && !panning && dragNode is null)
        {
            StopConnection();
            SelectNode(null);
        }
    }

    private void ViewportMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (panning && e.ChangedButton == MouseButton.Middle)
        {
            panning = false;
            Viewport.ClearValue(CursorProperty);
            Mouse.Capture(null);
            e.Handled = true;
        }
        if (dragNode is not null && e.ChangedButton == MouseButton.Left)
        {
            FinishDrag();
            Mouse.Capture(null);
            e.Handled = true;
        }
    }

    private void ViewportLostCapture(object sender, MouseEventArgs e)
    {
        FinishDrag();
        panning = false;
        Viewport.ClearValue(CursorProperty);
    }

    private void FinishDrag()
    {
        var node = dragNode;
        dragNode = null;
        dragEdges = null;
        if (node is not null && dragPosition != nodeStart)
        {
            Commit(() =>
            {
                node.X = dragPosition.X;
                node.Y = dragPosition.Y;
            }, "已移动节点", false);
        }
    }

    private GraphEdge[] ConnectedEdges(GraphNode node) =>
        edges.Values.Where(edge => edge.Parent == node || edge.Child == node).ToArray();

    private void ViewportMouseMove(object sender, MouseEventArgs e)
    {
        var position = e.GetPosition(Viewport);
        if (panning)
        {
            offset = panStart + (position - gestureStart);
            UpdateCamera();
        }
        else if (dragNode is { } node)
        {
            var delta = position - gestureStart;
            if (dragEdges is null && delta.LengthSquared < 9) return;
            dragEdges ??= ConnectedEdges(node);
            var next = new Point(Math.Round(nodeStart.X + delta.X / scale, 1), Math.Round(nodeStart.Y + delta.Y / scale, 1));
            if (next == dragPosition) return;
            dragPosition = next;
            PlaceNode(nodeVisuals[node.Id].Tile, dragPosition);
            foreach (var edge in dragEdges)
                UpdateEdgeGeometry(edge, node, dragPosition);
        }
        else if (connectingFrom is { } from && ActiveTree?.Nodes.Find(node => node.Id == from) is { } source)
        {
            if (connectionPreview is null)
            {
                connectionPreview = NewLine();
                connectionPreview.SetResourceReference(Shape.StrokeProperty, "AccentBrush");
                connectionPreview.StrokeDashArray = new DoubleCollection([4, 3]);
                Panel.SetZIndex(connectionPreview, -1);
                World.Children.Add(connectionPreview);
            }
            UpdateCurve(connectionPreview, Output(source), ToWorld(position));
        }
    }

    private void ViewportWheel(object sender, MouseWheelEventArgs e)
    {
        ZoomAt(e.GetPosition(Viewport), e.Delta / 120.0);
        e.Handled = true;
    }

    private void ZoomOutClicked(object sender, RoutedEventArgs e) => ZoomAt(CanvasCenter(), -1);
    private void ZoomInClicked(object sender, RoutedEventArgs e) => ZoomAt(CanvasCenter(), 1);
    private Point CanvasCenter() => new(Viewport.ActualWidth / 2, Viewport.ActualHeight / 2);

    private void ZoomAt(Point point, double steps)
    {
        if (panning || dragNode is not null) return;
        var next = Math.Clamp(scale * Math.Pow(1.15, steps), MinZoom, MaxZoom);
        if (next == scale) return;
        var anchor = ToWorld(point);
        scale = next;
        offset = new Vector(point.X - anchor.X * scale, point.Y - anchor.Y * scale);
        UpdateCamera();
    }

    private void StartConnection(GraphNode node)
    {
        if (connectingFrom == node.Id)
        {
            StopConnection();
            return;
        }
        StopConnection();
        connectingFrom = node.Id;
        if (activeNodeId == node.Id) UpdateNodeSelection();
        else SelectNode(node.Id);
        UpdateConnectionHint();
    }

    private void StopConnection()
    {
        if (connectingFrom is null && connectionPreview is null) return;
        connectingFrom = null;
        if (connectionPreview is not null)
        {
            World.Children.Remove(connectionPreview);
            connectionPreview = null;
        }
        UpdateConnectionHint();
        UpdateNodeSelection();
    }

    private void UpdateConnectionHint()
    {
        CanvasHint.Text = connectingFrom is null ? "端口连线 · 滚轮缩放 · 中键平移" : "点击子节点或输入端口 · Esc 取消";
        CanvasHint.SetResourceReference(TextBlock.ForegroundProperty, connectingFrom is null ? "MutedTextBrush" : "AccentBrush");
    }

    private void ConnectTo(GraphNode child)
    {
        if (ActiveTree is not { } tree || tree.Nodes.Find(node => node.Id == connectingFrom) is not { } parent)
            return;
        var max = ProjectFormat.BuiltInFor(parent.Type)?.Max ?? 0;
        if (parent.Children.Contains(child.Id))
            SetStatus("这两个节点已连接。");
        else if (child.Id == tree.RootId || tree.Nodes.Any(node => node.Children.Contains(child.Id)))
            SetStatus("请先解除该节点的父节点关系，或将根节点移到其他节点。");
        else if (parent.Children.Count >= max)
            SetStatus("父节点的子节点数量已达上限。");
        else if (Reaches(tree, child.Id, parent.Id))
            SetStatus("连接会形成循环。");
        else
        {
            StopConnection();
            Commit(() => parent.Children.Add(child.Id), "已连接节点");
        }
    }

    private static bool Reaches(TreeDocument tree, string from, string target)
    {
        var index = tree.Nodes.ToDictionary(node => node.Id, StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Stack<string>();
        pending.Push(from);
        while (pending.TryPop(out var id))
        {
            if (id == target) return true;
            if (seen.Add(id) && index.TryGetValue(id, out var node))
                foreach (var child in node.Children) pending.Push(child);
        }
        return false;
    }

    private void CancelCanvasGesture()
    {
        if (dragNode is { } node)
        {
            PlaceNode(nodeVisuals[node.Id].Tile, nodeStart);
            if (dragEdges is not null)
                foreach (var edge in dragEdges)
                    UpdateEdgeGeometry(edge);
            dragNode = null;
            dragEdges = null;
            Mouse.Capture(null);
        }
        StopConnection();
    }

    private void PaletteMouseDown(object sender, MouseButtonEventArgs e)
    {
        paletteStart = e.GetPosition(Palette);
        paletteDrag = e.OriginalSource is DependencyObject source &&
            ItemsControl.ContainerFromElement(Palette, source) is ListBoxItem item ? item.Content as NodeChoice : null;
    }

    private void PaletteMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || paletteDrag is not { } choice) return;
        var delta = e.GetPosition(Palette) - paletteStart;
        if (Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        paletteDrag = null;
        DragDrop.DoDragDrop(Palette, new DataObject(PaletteFormat, choice.Type), DragDropEffects.Copy);
    }

    private void PaletteDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source &&
            ItemsControl.ContainerFromElement(Palette, source) is ListBoxItem { Content: NodeChoice choice })
        {
            AddNode(choice.Type, NodeTopLeft(CanvasCenter()), avoidOverlap: true);
        }
    }

    private void ViewportDragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(PaletteFormat) && ActiveTree is not null ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void ViewportDrop(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(PaletteFormat) && e.Data.GetData(PaletteFormat) is string type)
        {
            var position = NodeTopLeft(e.GetPosition(Viewport));
            if (type == ProjectFormat.RunSubtree)
            {
                var tree = ActiveTree;
                // Open the target picker after WPF has released the drag operation.
                _ = Dispatcher.InvokeAsync(() => { if (ActiveTree == tree) AddNode(type, position); });
            }
            else
                AddNode(type, position);
            e.Handled = true;
        }
    }

    private Point NodeTopLeft(Point anchor) => ToWorld(anchor) - new Vector(NodeWidth / 2, NodeHeight / 2);

    private void AddNode(string type, Point point, bool avoidOverlap = false)
    {
        if (ActiveTree is not { } tree) return;
        IReadOnlyList<NodeArg>? args = ProjectFormat.BuiltInFor(type)?.Defaults;
        args ??= ProjectFormat.TaskFor(project, type)?.Parameters;
        if (args is null) return;
        string? targetId = null;
        if (type == ProjectFormat.RunSubtree)
        {
            var target = Dialogs.ChooseSubtree(this, ProjectFormat.SubtreeTargets(project, tree), null, "运行子树");
            if (target is null) return;
            targetId = target.Id;
        }
        if (avoidOverlap)
        {
            while (tree.Nodes.Any(node => Math.Abs(node.X - point.X) < NodeWidth + 10 &&
                                          Math.Abs(node.Y - point.Y) < NodeHeight + 10))
                point += new Vector(0, NodeHeight + 34);
        }
        var added = new GraphNode { Type = type, X = point.X, Y = point.Y, Args = args.ToList(), TargetTreeId = targetId };
        Viewport.Focus();
        StopConnection();
        Commit(() =>
        {
            tree.Nodes.Add(added);
            tree.RootId ??= added.Id;
            activeNodeId = added.Id;
            highlightedChild = null;
        }, $"已添加「{ProjectFormat.TypeName(project, type)}」");
        if (avoidOverlap && (point.Y + NodeHeight) * scale + offset.Y > Viewport.ActualHeight - 25)
            CenterNode(added);
    }
}
