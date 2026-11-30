using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Shell;
using System.Windows.Threading;
using BehaviorTreeEditor;
using IOPath = System.IO.Path;

internal static class Program
{
    private sealed class TestApp : App
    {
        protected override void OnStartup(StartupEventArgs e)
        {
            // The smoke test opens its own project and uses isolated settings.
        }
    }

    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            if (args is ["--sdk", .. var sdkArgs])
                SdkVerification.Run(sdkArgs);
            else
                Run(args);
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error);
            return 1;
        }
    }

    private static void Run(string[] args)
    {
        if (args.Length != 2)
            throw new ArgumentException("Expected an example project path and a screenshot path.");
        var directory = IOPath.GetDirectoryName(IOPath.GetFullPath(args[1]))!;
        Directory.CreateDirectory(directory);
        var settings = IOPath.Combine(directory, "appearance", "theme.txt");
        var app = new TestApp { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.InitializeAppearance(settings);
        Check(app.Appearance.Current == Theme.Dark, "First launch uses dark");
        var projectFolder = IOPath.Combine(directory, "nested", "projects");
        Directory.CreateDirectory(projectFolder);
        var exampleCopy = IOPath.Combine(projectFolder, "editor-example.btproj");
        File.Copy(args[0], exampleCopy, overwrite: true);
        var originalProject = ProjectFormat.Encode(ProjectFormat.Decode(File.ReadAllText(exampleCopy)));
        var window = new MainWindow(exampleCopy)
        {
            ShowInTaskbar = false,
            ShowActivated = false,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -10000,
            Top = -10000
        };
        app.MainWindow = window;
        window.Show();
        window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);

        var treeList = Named<ListBox>("TreeList");
        var graph = Named<Canvas>("World");
        var inspector = Named<StackPanel>("Inspector");
        Check(treeList.Items.Count == 6 && treeList.SelectedIndex == 0, "Open the six lessons");
        Check(Named<TextBlock>("ProjectLabel") is { Text: "editor-example", ToolTip: null } &&
            window.Title == "editor-example · 行为树编辑器", "Project card displays only the short name");
        Check(Node("choose") is not null, "Draw the blackboard and branch lesson");
        Check(Order("choose", "alert") == "1" && Order("choose", "idle") == "2" &&
            NodeText("choose").Contains("根节点 · 组合节点"), "Draw the root category and real branch order");
        treeList.SelectedIndex = 1;
        Check(NodeText("scan-a").Contains("叶子节点 · 子树") && NodeText("scan-a").Contains("05 可复用扫描子树") &&
            Order("scans", "scan-a") == "1" && Order("scans", "scan-b") == "2", "Show subtree references and target names");
        ClickPort(Node("scan-a")!, VerticalAlignment.Top);
        Check(InspectorHas("叶子节点 · 子树") && InspectorHas("目标树") && InspectorHas("05 可复用扫描子树"), "Inspect subtree target and category");
        CheckSubtreeWorkflow();
        treeList.SelectedIndex = 2;
        Check(Order("work", "timer") == "1" && Order("work", "repeat") == "2" && Order("repeat", "invert") is null,
            "Parallel children have an order while decorator edges have no number");
        ClickPort(Node("repeat")!, VerticalAlignment.Top);
        Check(NodeText("repeat").Contains("装饰节点") && InspectorHas("装饰节点") && InspectorHas("子节点") &&
            InspectorHas("重复执行一个子节点，每帧最多完成一次。任一次失败即结束。") &&
            !InspectorHas("子节点执行顺序") && ChildName(0) == "取反得到成功", "Inspect the decorator rule and single child");
        treeList.SelectedIndex = 3;
        Check(NodeText("move").Contains("叶子节点 · 任务") && Order("parallel", "move") == "1" &&
            Order("parallel", "monitor") == "2", "Show the task role and parallel progression in the cancellation lesson");
        CheckDecoratorLesson();
        treeList.SelectedIndex = 0;
        var root = Node("choose")!;
        ClickPort(root, VerticalAlignment.Bottom);
        ClickPort(root, VerticalAlignment.Bottom);

        Check(!InspectorButton("上移").IsEnabled && !InspectorButton("下移").IsEnabled &&
            !InspectorButton("断开").IsEnabled, "Child operations need a selection");
        ChildList().SelectedIndex = 1;
        Check(InspectorButton("上移").IsEnabled && !InspectorButton("下移").IsEnabled, "Child reorder respects lower edge");
        var alertTile = Node("alert");
        var selectedRow = treeList.SelectedItem;
        var paletteItems = Named<ListBox>("Palette").ItemsSource;
        Click(InspectorButton("上移"));
        Check(ChildName(0) == "1. 无警报时待命" && Order("choose", "idle") == "1" && Order("choose", "alert") == "2",
            "Reorder children through the inspector and update the canvas");
        Check(ReferenceEquals(root, Node("choose")) && ReferenceEquals(alertTile, Node("alert")) &&
            ReferenceEquals(selectedRow, treeList.SelectedItem) && ReferenceEquals(paletteItems, Named<ListBox>("Palette").ItemsSource),
            "Reordering connections keeps the existing node tiles, selected tree row and node library");
        Check(Named<TextBlock>("ProjectLabel").Text.EndsWith('•'), "Dirty marker is visible on the project card");
        ChooseMenuItem("EditMenu", EditorChrome.Undo.Label);
        Check(ChildName(0) == "1. 警报处理" && Order("choose", "alert") == "1", "Undo child reorder on the canvas");
        ChooseMenuItem("EditMenu", EditorChrome.Redo.Label);
        Check(ChildName(0) == "1. 无警报时待命" && Order("choose", "idle") == "1", "Redo child reorder on the canvas");
        ChooseMenuItem("EditMenu", EditorChrome.Undo.Label);

        ChildList().SelectedIndex = 0;
        Click(InspectorButton("断开"));
        Check(ChildList().Items.Count == 1, "Disconnect a child");
        ChooseMenuItem("ExportMenu", "导出当前树…");
        Check(Named<Border>("IssuesPanel").Visibility == Visibility.Visible, "Invalid export shows diagnostics");
        Check(inspector.Children.OfType<TextBlock>().First().Text == "警报处理", "Select invalid node from diagnostic");

        ClickPort(Node("choose")!, VerticalAlignment.Bottom);
        ClickPort(Node("alert")!, VerticalAlignment.Top);
        Check(ChildName(1) == "2. 警报处理" && Order("choose", "alert") == "2", "Connect graph ports and update the order");
        ChooseMenuItem("EditMenu", EditorChrome.Undo.Label);
        ChooseMenuItem("EditMenu", EditorChrome.Undo.Label);
        Check(ChildName(0) == "1. 警报处理" && !window.Title.Contains('*'), "Restore original project");
        Click(Named<Button>("FitButton"));

        var zoomBefore = Named<TextBlock>("ZoomLabel").Text;
        Click(Named<Button>("ZoomInButton"));
        Check(Named<TextBlock>("ZoomLabel").Text != zoomBefore, "Zoom in from the canvas toolbar");
        Click(Named<Button>("ZoomOutButton"));
        Check(Named<TextBlock>("ZoomLabel").Text == zoomBefore, "Zoom out from the canvas toolbar");

        var palette = Named<ListBox>("Palette");
        window.UpdateLayout();
        var groups = palette.Items.Groups?.OfType<CollectionViewGroup>().ToArray();
        Check(groups is { Length: 3 } && groups.Select(group => group.Name).SequenceEqual(new[] { "组合节点", "装饰节点", "叶子节点" }) &&
            groups[0].Items.Select(item => item.ToString()).SequenceEqual(new[] { "顺序", "选择", "并行" }) &&
            groups[1].Items.Select(item => item.ToString()).SequenceEqual(new[] { "取反", "有限重复", "强制成功", "失败重试", "超时", "黑板守卫" }) &&
            groups[2].Items.Select(item => item.ToString()).SequenceEqual(new[] { "等待", "成功", "失败", "写入黑板", "比较黑板值", "运行子树…", "训练移动" }),
            "Draw the three node categories with all built-ins and the custom task");
        var beforeAdd = graph.Children.OfType<Border>().Count(tile => tile.Tag is string);
        var option = (ListBoxItem)palette.ItemContainerGenerator.ContainerFromIndex(0);
        Check(option is not null, "Realize the first grouped library row");
        palette.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
            { RoutedEvent = Control.MouseDoubleClickEvent, Source = option });
        Check(graph.Children.OfType<Border>().Count(tile => tile.Tag is string) == beforeAdd + 1, "Add a node from the grouped node library");
        ChooseMenuItem("EditMenu", EditorChrome.Undo.Label);

        ClickPort(Node("check-alert")!, VerticalAlignment.Top);
        Check(NodeText("check-alert").Contains("叶子节点 · 条件") && NodeText("check-alert").Contains("alert == true") &&
            NodeText("alert-result").Contains("叶子节点 · 赋值") && NodeText("alert-result").Contains("result ← \"alert\"") &&
            NodeText("raise-level").Contains("alertLevel ← 2") && InspectorHas("叶子节点 · 条件"), "Show the typed blackboard operations");
        var condition = inspector.Children.OfType<ComboBox>().Last();
        var conditionTile = Node("check-alert");
        var otherTile = Node("alert-result");
        var existingWires = graph.Children.OfType<System.Windows.Shapes.Path>().ToArray();
        condition.SelectedItem = "false";
        Check(NodeText("check-alert").Contains("alert == false"), "Edit a node parameter in the inspector");
        Check(ReferenceEquals(conditionTile, Node("check-alert")) && ReferenceEquals(otherTile, Node("alert-result")) &&
            existingWires.SequenceEqual(graph.Children.OfType<System.Windows.Shapes.Path>()),
            "Changing a parameter updates its text without replacing canvas tiles or wires");
        ChooseMenuItem("EditMenu", EditorChrome.Undo.Label);
        Check(NodeText("check-alert").Contains("alert == true"), "Undo a parameter edit");
        CheckBlackboardComparison();
        Choose(FindButton(window, "节点操作"), "设为根节点");
        Check(((Grid)Node("check-alert")!.Child).Children.OfType<Ellipse>().All(port => port.VerticalAlignment != VerticalAlignment.Top),
            "Set a leaf as root and release its parent connection");
        ChooseMenuItem("EditMenu", EditorChrome.Undo.Label);
        Choose(FindButton(window, "节点操作"), "删除节点");
        Check(Node("check-alert") is null, "Delete a node");
        ChooseMenuItem("EditMenu", EditorChrome.Undo.Label);
        Check(Node("check-alert") is not null, "Undo a node deletion");
        window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        ClickPort(Node("check-alert")!, VerticalAlignment.Top);
        Check(!Press(treeList, Key.Delete) && Node("check-alert") is not null, "Delete in the tree list leaves the selected node alone");
        var deletedFromCanvas = Press(Named<Grid>("Viewport"), Key.Delete);
        Check(deletedFromCanvas && Node("check-alert") is null, $"Delete in the canvas removes the selected node ({Keyboard.Modifiers})");
        ChooseMenuItem("EditMenu", EditorChrome.Undo.Label);

        treeList.SelectedIndex = 3;
        window.UpdateLayout();
        var manage = Visuals<Button>(palette).Single(button => Equals(button.Content, "自定义节点…") && button.IsVisible);
        Check(manage.DataContext is CollectionViewGroup { Name: "叶子节点" } &&
            !Visuals<Button>(window).Any(button => Equals(button.Content, "管理任务")),
            "Show the custom node editor only in the leaf node group");
        WithDialog(window, manage, "自定义节点", manager =>
        {
            var definitions = Visuals<ListBox>(manager).Single();
            var edit = FindButton(manager, "编辑");
            var remove = FindButton(manager, "删除");
            Check(definitions.Items.Count == 1 && !edit.IsEnabled && !remove.IsEnabled, "The task manager only lists task definitions");
            definitions.SelectedIndex = 0;
            Check(edit.IsEnabled && remove.IsEnabled, "Enable editing the selected task");
            CaptureDialog(manager, ".tasks-dark-96.png");
            CaptureDialog(manager, ".tasks-dark-120.png", 120);
            Check(app.Appearance.Select(Theme.Light), "Save light while the definition manager is visible");
            manager.UpdateLayout();
            Check(ColorOf(manager.Background) == Color.FromRgb(241, 242, 248), "The open definition manager recolors");
            CaptureDialog(manager, ".tasks-light-96.png");
            CaptureDialog(manager, ".tasks-light-120.png", 120);
            Check(app.Appearance.Select(Theme.Dark), "Restore dark");
            WithDialog(manager, edit, "编辑节点", definition =>
            {
                var fields = Visuals<TextBox>(definition).ToArray();
                Check(fields.Length == 8 && fields[1].IsReadOnly && fields[1].Text == "trainingMove",
                    "Edit the task definition with its three parameters and stable type ID");
                var kind = Visuals<ComboBox>(definition).First();
                var toggle = (ToggleButton)kind.Template.FindName("Toggle", kind);
                toggle.SetCurrentValue(ToggleButton.IsCheckedProperty, true);
                Check(kind.IsDropDownOpen && ((Popup)kind.Template.FindName("PART_Popup", kind)).IsOpen,
                    "Open the styled parameter type picker from its button");
                kind.SetCurrentValue(ComboBox.IsDropDownOpenProperty, false);
                CaptureDialog(definition, ".task-definition.png");
                Click(FindButton(definition, "确定"));
            });

            WithDialog(manager, FindButton(manager, "新建节点"), "新建节点", definition =>
            {
                var fields = Visuals<TextBox>(definition).ToArray();
                fields[0].Text = "验证任务";
                fields[1].Text = "auditScript";
                Click(FindButton(definition, "添加参数"));
                definition.UpdateLayout();
                fields = Visuals<TextBox>(definition).ToArray();
                fields[2].Text = "speed";
                var kind = Visuals<ComboBox>(definition).Single();
                kind.SelectedIndex = 1;
                fields[3].Text = "2.5";
                Click(FindButton(definition, "确定"));
            });
            Click(FindButton(manager, "应用"));
        });
        DoubleClickPalette("验证任务");
        Check(InspectorHas("任务类型 · auditScript") && InspectorHas("speed") &&
            inspector.Children.OfType<TextBox>().Last().Text == "2.5", "New task instances use the definition's default argument");
        ChooseMenuItem("EditMenu", EditorChrome.Undo.Label);
        ChooseMenuItem("EditMenu", EditorChrome.Undo.Label);
        Check(!window.Title.Contains('*') && !palette.Items.Cast<object>().Any(item => item.ToString() == "验证任务"), "Undo the new task and its instance");
        treeList.SelectedIndex = 0;

        WithDialog(window, FindButton(window, "新建行为树"), "新建行为树", dialog =>
        {
            Visuals<TextBox>(dialog).Single().Text = "验证行为树";
            Click(FindButton(dialog, "确定"));
        });
        Check(treeList.Items.Count == 7 && graph.Children.Count == 0, "Create and switch to a new tree");
        treeList.SelectedIndex = 0;
        ChooseMenuItem("ExportMenu", "导出全部…");
        Check(Named<Border>("IssuesPanel").Visibility == Visibility.Visible &&
            Named<TextBlock>("TreeLabel").Text == "验证行为树", "Batch validation locates an invalid tree outside the active tree");
        ChooseMenuItem("EditMenu", EditorChrome.Undo.Label);
        Check(treeList.Items.Count == 6 && !window.Title.Contains('*'), "Undo tree creation");

        ClickPort(Node("choose")!, VerticalAlignment.Bottom);
        ClickPort(Node("choose")!, VerticalAlignment.Bottom);
        Click(Named<Button>("FitButton"));

        window.UpdateLayout();
        Capture((FrameworkElement)window.Content, args[1]);
        Capture((FrameworkElement)window.Content, IOPath.ChangeExtension(args[1], ".full-dark-125.png"), 120);

        window.Width = window.MinWidth;
        window.Height = window.MinHeight;
        window.UpdateLayout();
        Click(Named<Button>("FitButton"));
        window.UpdateLayout();
        Capture((FrameworkElement)window.Content, IOPath.ChangeExtension(args[1], ".compact.png"));
        Capture((FrameworkElement)window.Content, IOPath.ChangeExtension(args[1], ".dark-125.png"), 120);
        CheckFileMenu("dark");
        CheckHelp(".help-dark.png", 96);

        var selectedRoot = Node("choose")!;
        var category = Visuals<System.Windows.Shapes.Path>(Node("check-alert")!).Single();
        var darkCategory = ColorOf(category.Stroke);
        var paletteBadge = Visuals<Border>(palette).First(badge => badge.Name == "CategoryBadge");
        var darkBadge = ColorOf(paletteBadge.Background);
        var selectedNodeColor = ColorOf(selectedRoot.Background);
        var orderBadge = OrderBadge("choose", "alert")!;
        var darkOrderColor = ColorOf(orderBadge.Background);
        var darkGrid = (DrawingBrush)Named<Border>("CanvasGrid").Background;
        var camera = ((MatrixTransform)graph.RenderTransform).Matrix;
        var zoom = Named<TextBlock>("ZoomLabel").Text;
        WithDialog(window, () => ChooseMenuItem("SettingsMenu", "外观…"), "设置", dialog =>
        {
            var selector = Visuals<ComboBox>(dialog).Single();
            Check(selector.SelectedIndex == 0, "Settings reflect the current theme");
            selector.SelectedIndex = 1;
            window.UpdateLayout();
            var lightGrid = (DrawingBrush)Named<Border>("CanvasGrid").Background;
            Check(!ReferenceEquals(darkGrid, lightGrid) && darkGrid.Viewport == lightGrid.Viewport, "Canvas grid redraws at the same offset and scale");
            Check(ReferenceEquals(Node("choose"), selectedRoot) && ((MatrixTransform)graph.RenderTransform).Matrix == camera &&
                Named<TextBlock>("ZoomLabel").Text == zoom, "Changing theme preserves graph visuals and camera");
            Check(ColorOf(selectedRoot.Background) != selectedNodeColor && ColorOf(category.Stroke) != darkCategory &&
                ColorOf(paletteBadge.Background) != darkBadge && ColorOf(orderBadge.Background) != darkOrderColor &&
                ColorOf(dialog.Background) == Color.FromRgb(241, 242, 248), "Node, category, branch number, palette and settings switch to light");
            Check(new Appearance(new ResourceDictionary(), settings).Current == Theme.Light, "New session reads saved light");
            Capture((FrameworkElement)window.Content, IOPath.ChangeExtension(args[1], ".light.png"));
            Capture((FrameworkElement)window.Content, IOPath.ChangeExtension(args[1], ".light-125.png"), 120);
            CaptureDialog(dialog, ".settings-light-125.png", 120);
            CheckFileMenu("light");
            CheckHelp(".help-light-125.png", 120);
            window.Width = 1430;
            window.Height = 880;
            window.UpdateLayout();
            Click(Named<Button>("FitButton"));
            Capture((FrameworkElement)window.Content, IOPath.ChangeExtension(args[1], ".full-light.png"));
            Capture((FrameworkElement)window.Content, IOPath.ChangeExtension(args[1], ".full-light-125.png"), 120);
            selector.SelectedIndex = 0;
            Check(ColorOf(selectedRoot.Background) == selectedNodeColor && File.ReadAllText(settings) == "dark", "Dark is reapplied and saved");
            dialog.Close();
        });
        var invalid = IOPath.Combine(directory, "appearance", "invalid.txt");
        File.WriteAllText(invalid, "invalid");
        Check(new Appearance(new ResourceDictionary(), invalid).Current == Theme.Dark, "Invalid preferences default to dark");

        ChooseMenuItem("FileMenu", EditorChrome.Save.Label);
        Check(ProjectFormat.Encode(ProjectFormat.Decode(File.ReadAllText(exampleCopy))) == originalProject,
            "The editor saved the existing learning project without changing its data");
        CheckProjectOpening();
        window.Close();
        app.Shutdown();
        Console.WriteLine("WPF editor passed subtree references, custom tasks, graph editing, v2 save and live theme checks.");

        T Named<T>(string name) where T : class => (T)window.FindName(name);
        Border? Node(string id) => graph.Children.OfType<Border>().FirstOrDefault(tile => tile.Tag is string nodeId && nodeId == id);
        string? Order(string parent, string child) => ((TextBlock?)OrderBadge(parent, child)?.Child)?.Text;
        Border? OrderBadge(string parent, string child) => graph.Children.OfType<Border>()
            .SingleOrDefault(badge => badge.Name == "ChildOrderBadge" && Equals(badge.Tag, (parent, child)));
        IEnumerable<string> NodeText(string id) => Visuals<TextBlock>(Node(id)!).Select(text => text.Text);
        bool InspectorHas(string caption) => Visuals<TextBlock>(inspector).Any(text => text.Text == caption);
        ListBox ChildList() => inspector.Children.OfType<ListBox>().Single();
        string ChildName(int index) => ((ListBoxItem)ChildList().Items[index]).Content.ToString()!;
        Button InspectorButton(string text) => inspector.Children.OfType<WrapPanel>()
            .SelectMany(panel => panel.Children.OfType<Button>()).Single(button => (string)button.Content == text);
        void DoubleClickPalette(string name)
        {
            var library = Named<ListBox>("Palette");
            var choice = library.Items.Cast<object>().Single(item => item.ToString() == name);
            library.ScrollIntoView(choice);
            window.UpdateLayout();
            var row = library.ItemContainerGenerator.ContainerFromItem(choice);
            Check(row is ListBoxItem, "Realize the library row for " + name);
            library.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
                { RoutedEvent = Control.MouseDoubleClickEvent, Source = row });
        }
        void CheckSubtreeWorkflow()
        {
            var nodesBefore = graph.Children.OfType<Border>().Count(tile => tile.Tag is string);
            var addFromCanvas = Named<Grid>("Viewport").ContextMenu.Items.OfType<MenuItem>()
                .Single(item => Equals(item.Header, "运行子树…"));
            WithDialog(window, () => addFromCanvas.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)), "运行子树", dialog =>
            {
                Check(Visuals<ListBox>(dialog).Single().SelectedIndex == -1 && !FindButton(dialog, "确定").IsEnabled,
                    "Add requires the user to select a subtree target");
                dialog.Close();
            });
            Check(graph.Children.OfType<Border>().Count(tile => tile.Tag is string) == nodesBefore && !window.Title.Contains('*'),
                "Canceling subtree placement leaves the graph unchanged");
            WithDialog(window, () => DoubleClickPalette("运行子树…"), "运行子树", dialog =>
            {
                var targets = Visuals<ListBox>(dialog).Single();
                Check(targets.Items.Count == 5 && !targets.Items.OfType<ListBoxItem>().Any(item => ((TreeDocument)item.Tag).Id == "lesson-02"),
                    "The subtree picker excludes the current tree");
                CaptureDialog(dialog, ".subtree-picker-dark-96.png");
                CaptureDialog(dialog, ".subtree-picker-dark-120.png", 120);
                Check(app.Appearance.Select(Theme.Light), "Switch the subtree picker to light");
                CaptureDialog(dialog, ".subtree-picker-light-96.png");
                CaptureDialog(dialog, ".subtree-picker-light-120.png", 120);
                Check(app.Appearance.Select(Theme.Dark), "Restore dark theme after subtree picker captures");
                AcceptTarget(dialog, "lesson-05");
            });
            Check(graph.Children.OfType<Border>().Count(tile => tile.Tag is string) == nodesBefore + 1 &&
                InspectorHas("运行子树") && InspectorHas("05 可复用扫描子树"), "Place a direct subtree call from the node library");
            ChooseMenuItem("EditMenu", EditorChrome.Undo.Label);
            Check(graph.Children.OfType<Border>().Count(tile => tile.Tag is string) == nodesBefore, "Undo subtree insertion");
            ChooseMenuItem("EditMenu", EditorChrome.Redo.Label);
            Check(graph.Children.OfType<Border>().Count(tile => tile.Tag is string) == nodesBefore + 1, "Redo subtree insertion");
            ChooseMenuItem("EditMenu", EditorChrome.Undo.Label);

            ClickPort(Node("scan-a")!, VerticalAlignment.Top);
            WithDialog(window, InspectorButton("更换目标"), "更换目标树", dialog =>
            {
                var selected = (ListBoxItem)Visuals<ListBox>(dialog).Single().SelectedItem;
                Check(((TreeDocument)selected.Tag).Id == "lesson-05", "Retargeting starts with the current target selected");
                AcceptTarget(dialog, "lesson-01");
            });
            Check(NodeText("scan-a").Contains("01 黑板与分支") && NodeText("scan-b").Contains("05 可复用扫描子树"),
                "Retarget only the selected subtree call");
            ChooseMenuItem("EditMenu", EditorChrome.Undo.Label);
            Check(NodeText("scan-a").Contains("05 可复用扫描子树"), "Undo subtree retargeting");
            ChooseMenuItem("EditMenu", EditorChrome.Redo.Label);
            Check(NodeText("scan-a").Contains("01 黑板与分支"), "Redo subtree retargeting");
            ChooseMenuItem("EditMenu", EditorChrome.Undo.Label);
            ClickPort(Node("scan-a")!, VerticalAlignment.Top);
            Click(InspectorButton("打开目标树"));
            Check(Node("scan") is not null && Named<TextBlock>("TreeLabel").Text == "05 可复用扫描子树", "Open the target tree from the inspector");
            WithDialog(window, () => addFromCanvas.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)), "运行子树", dialog =>
            {
                var targets = Visuals<ListBox>(dialog).Single().Items.OfType<ListBoxItem>().Select(item => ((TreeDocument)item.Tag).Id);
                Check(!targets.Contains("lesson-02"), "Exclude callers that would form a subtree cycle");
                dialog.Close();
            });
            var delete = treeList.ContextMenu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "删除当前树"));
            WithDialog(window, () => delete.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)), "无法删除行为树", dialog =>
            {
                Check(Visuals<TextBlock>(dialog).Any(text => text.Text.Contains("第一次扫描 [scan-a]") && text.Text.Contains("第二次扫描 [scan-b]")),
                    "Deletion protection identifies both call sites");
                dialog.Close();
            });
            Check(treeList.Items.Count == 6 && !window.Title.Contains('*'), "The referenced target stays in the project");
        }
        void CheckProjectOpening()
        {
            var previousVersion = IOPath.Combine(projectFolder, "v1-example.btproj");
            File.WriteAllText(previousVersion, """{"formatVersion":1,"name":"旧工程","trees":[],"customNodes":[]}""");
            var oldWindow = ScratchWindow(previousVersion);
            WithDialog(oldWindow, () =>
            {
                oldWindow.Show();
                oldWindow.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            }, "打开失败", dialog =>
            {
                Check(Visuals<TextBlock>(dialog).Any(text => text.Text.Contains("不支持工程格式 v1") && text.Text.Contains("v2")),
                    "The editor explains which format it opens");
                dialog.Close();
            });
            oldWindow.Close();

            var broken = ProjectFormat.Decode(originalProject);
            broken.Trees[0].Name = broken.Trees[4].Name;
            broken.Trees[1].Nodes.Single(node => node.Id == "scan-a").TargetTreeId = "missing-target";
            var repairPath = IOPath.Combine(projectFolder, "repair-subtree.btproj");
            File.WriteAllText(repairPath, ProjectFormat.Encode(broken));
            var repair = ScratchWindow(repairPath);
            repair.Show();
            repair.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            ((ListBox)repair.FindName("TreeList")).SelectedIndex = 1;
            var canvas = (Canvas)repair.FindName("World");
            ClickPort(canvas.Children.OfType<Border>().Single(tile => Equals(tile.Tag, "scan-a")), VerticalAlignment.Top);
            Check(!FindButton(repair, "打开目标树").IsEnabled && Visuals<TextBlock>(repair).Any(text => text.Text == "目标树缺失 · missing-target"),
                "A valid v2 project can open with a missing subtree target");
            WithDialog(repair, FindButton(repair, "更换目标"), "更换目标树", dialog =>
            {
                var targets = Visuals<ListBox>(dialog).Single().Items.OfType<ListBoxItem>().Select(item => item.Content.ToString());
                Check(targets.Contains("05 可复用扫描子树 · lesson-01") && targets.Contains("05 可复用扫描子树 · lesson-05"),
                    "The picker disambiguates duplicate names with tree IDs");
                AcceptTarget(dialog, "lesson-05");
            });
            var save = ((MenuItem)repair.FindName("FileMenu")).Items.OfType<MenuItem>().Single(item => Equals(item.Header, EditorChrome.Save.Label));
            save.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            var saved = ProjectFormat.Decode(File.ReadAllText(repairPath));
            Check(saved.Trees[1].Nodes.Single(node => node.Id == "scan-a").TargetTreeId == "lesson-05" &&
                new TreeExporter(saved).Export(saved.Trees[1]).Tree is not null, "Repair, save, reopen and export the missing reference");
            repair.Close();
        }
        MainWindow ScratchWindow(string projectPath) => new(projectPath)
        {
            ShowInTaskbar = false, ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000, Top = -10000
        };
        static void AcceptTarget(Window dialog, string id)
        {
            var list = Visuals<ListBox>(dialog).Single();
            list.SelectedItem = list.Items.OfType<ListBoxItem>().Single(item => ((TreeDocument)item.Tag).Id == id);
            Click(FindButton(dialog, "确定"));
        }
        void CheckDecoratorLesson()
        {
            treeList.SelectedIndex = 5;
            foreach (var id in new[] { "alert-guard", "optional", "retry-move", "move-timeout" })
                Check(NodeText(id).Contains("装饰节点"), "Render decorator: " + id);
            Check(NodeText("optional").Contains("强制成功") && NodeText("retry-move").Contains("最多尝试 3 次") &&
                NodeText("move-timeout").Contains("限时 0.5 秒") && NodeText("alert-guard").Contains("alert == true"),
                "Render decorator rules and parameters on the canvas");

            var selectorNode = Node("respond-or-fallback")!;
            ClickPort(selectorNode, VerticalAlignment.Bottom);
            ClickPort(selectorNode, VerticalAlignment.Bottom);
            ChildList().SelectedIndex = 1;
            Click(InspectorButton("断开"));
            ClickPort(Node("alert-guard")!, VerticalAlignment.Bottom);
            ClickPort(Node("fallback")!, VerticalAlignment.Top);
            Check(Named<TextBlock>("StatusLabel").Text == "父节点的子节点数量已达上限。" && ChildList().Items.Count == 1,
                "A decorator rejects a second child through the canvas ports");
            Press(Named<Grid>("Viewport"), Key.Escape);
            ChooseMenuItem("EditMenu", EditorChrome.Undo.Label);

            ClickPort(Node("retry-move")!, VerticalAlignment.Top);
            Check(InspectorHas("最多尝试次数"), "Show the retry parameter name");
            EditLastField("2");
            ClickPort(Node("move-timeout")!, VerticalAlignment.Top);
            Check(InspectorHas("超时秒数"), "Show the timeout parameter name");
            EditLastField("0.75");
            ClickPort(Node("alert-guard")!, VerticalAlignment.Top);
            inspector.Children.OfType<ComboBox>().First().SelectedIndex = 0;
            EditLastField("true");
            Check(NodeText("retry-move").Contains("最多尝试 2 次") && NodeText("move-timeout").Contains("限时 0.75 秒") &&
                NodeText("alert-guard").Contains("alert == \"true\""), "Edit retry, timeout and typed guard values");
            ChooseMenuItem("FileMenu", EditorChrome.Save.Label);
            var savedProject = ProjectFormat.Decode(File.ReadAllText(exampleCopy));
            var lesson = savedProject.Trees.Single(tree => tree.Id == "lesson-06");
            var exported = new TreeExporter(savedProject).Export(lesson).Tree;
            Check(exported is not null &&
                exported.Nodes.Single(node => node.Id == "retry-move").Args.Single() == new NodeArg("attempts", "number", "2") &&
                exported.Nodes.Single(node => node.Id == "move-timeout").Args.Single() == new NodeArg("seconds", "number", "0.75") &&
                exported.Nodes.Single(node => node.Id == "alert-guard").Args.Single(arg => arg.Key == "value") == new NodeArg("value", "string", "true"),
                "The edited decorator arguments survive save and export");
            for (int i = 0; i < 4; i++) ChooseMenuItem("EditMenu", EditorChrome.Undo.Label);
            ChooseMenuItem("FileMenu", EditorChrome.Save.Label);

            ClickPort(Node("alert-guard")!, VerticalAlignment.Top);
            treeList.ScrollIntoView(treeList.SelectedItem);
            Click(Named<Button>("FitButton"));
            var content = (FrameworkElement)window.Content;
            window.UpdateLayout();
            Capture(content, IOPath.ChangeExtension(args[1], ".decorators-dark-96.png"));
            Capture(content, IOPath.ChangeExtension(args[1], ".decorators-dark-120.png"), 120);
            Check(app.Appearance.Select(Theme.Light), "Render decorators in light theme");
            window.UpdateLayout();
            Capture(content, IOPath.ChangeExtension(args[1], ".decorators-light-96.png"));
            Capture(content, IOPath.ChangeExtension(args[1], ".decorators-light-120.png"), 120);
            Check(app.Appearance.Select(Theme.Dark), "Restore dark theme after decorator captures");
        }
        void CheckBlackboardComparison()
        {
            ComboBox OperatorPicker() => inspector.Children.OfType<ComboBox>()
                .Single(picker => AutomationProperties.GetName(picker) == "比较运算符");

            Check(InspectorHas("比较黑板值") && OperatorPicker().Items.Cast<string>().SequenceEqual(["==", "!="]) &&
                Equals(OperatorPicker().SelectedItem, "=="), "Open a legacy boolean comparison with equality selected");
            OperatorPicker().SelectedItem = "!=";
            Check(NodeText("check-alert").Contains("alert != true"), "Show the chosen boolean operator on the canvas");
            ChooseMenuItem("EditMenu", EditorChrome.Undo.Label);

            inspector.Children.OfType<ComboBox>().First().SelectedIndex = 1;
            Check(OperatorPicker().Items.Cast<string>().SequenceEqual(["==", "!=", ">", ">=", "<", "<="]),
                "Offer all six operators for numbers");
            EditField(inspector.Children.OfType<TextBox>().ElementAt(1), "hpPercent");
            EditLastField("30");
            OperatorPicker().SelectedItem = "<";
            Check(NodeText("check-alert").Contains("hpPercent < 30"), "Draw the numeric condition on the canvas");

            var content = (FrameworkElement)window.Content;
            window.UpdateLayout();
            Capture(content, IOPath.ChangeExtension(args[1], ".comparison-dark-96.png"));
            Capture(content, IOPath.ChangeExtension(args[1], ".comparison-dark-120.png"), 120);
            Check(app.Appearance.Select(Theme.Light), "Render comparisons in light theme");
            window.UpdateLayout();
            Capture(content, IOPath.ChangeExtension(args[1], ".comparison-light-96.png"));
            Capture(content, IOPath.ChangeExtension(args[1], ".comparison-light-120.png"), 120);
            Check(app.Appearance.Select(Theme.Dark), "Restore dark theme after comparison captures");

            inspector.Children.OfType<ComboBox>().First().SelectedIndex = 0;
            Check(OperatorPicker().Items.Cast<string>().SequenceEqual(["==", "!="]) && Equals(OperatorPicker().SelectedItem, "=="),
                "Changing to a string resets the numeric-only operator to equality");
            ChooseMenuItem("EditMenu", EditorChrome.Undo.Label);
            Check(Equals(OperatorPicker().SelectedItem, "<") && NodeText("check-alert").Contains("hpPercent < 30"),
                "Undo restores the value type and operator together");

            ChooseMenuItem("FileMenu", EditorChrome.Save.Label);
            var saved = ProjectFormat.Decode(File.ReadAllText(exampleCopy));
            var exported = new TreeExporter(saved).Export(saved.Trees[0]).Tree;
            Check(exported?.Nodes.Single(node => node.Id == "check-alert").Args.SequenceEqual(
                [new("key", "string", "hpPercent"), new("value", "number", "30"), new("operator", "string", "<")]) == true,
                "Save and export the selected comparison operator");
            for (int i = 0; i < 4; i++) ChooseMenuItem("EditMenu", EditorChrome.Undo.Label);
            ChooseMenuItem("FileMenu", EditorChrome.Save.Label);
        }
        void EditLastField(string value) => EditField(inspector.Children.OfType<TextBox>().Last(), value);
        void EditField(TextBox field, string value)
        {
            field.Text = value;
            field.RaiseEvent(new KeyboardFocusChangedEventArgs(Keyboard.PrimaryDevice, Environment.TickCount, field, Named<Grid>("Viewport"))
                { RoutedEvent = Keyboard.LostKeyboardFocusEvent, Source = field });
        }
        bool Press(UIElement source, Key key)
        {
            // The offscreen test dispatches directly to the window shortcut handler with the intended origin.
            var input = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(window)!, 0, key)
                { RoutedEvent = Keyboard.PreviewKeyDownEvent, Source = source };
            window.RaiseEvent(input);
            return input.Handled;
        }
        void Choose(Button button, string label)
        {
            Click(button);
            var menu = button.ContextMenu;
            Check(menu.IsOpen, "Open action menu");
            var item = menu.Items.OfType<MenuItem>().Single(entry => Equals(entry.Header, label));
            Check(item.IsEnabled, "Action is enabled: " + label);
            menu.IsOpen = false;
            item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        }
        void ChooseMenuItem(string name, string label)
        {
            var item = Named<MenuItem>(name).Items.OfType<MenuItem>().Single(entry => Equals(entry.Header, label));
            Check(item.IsEnabled, "Menu action is enabled: " + label);
            item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        }
        void CheckFileMenu(string theme)
        {
            var frame = WindowChrome.GetWindowChrome(window);
            var bar = Named<Border>("TitleBar");
            Check(bar.ActualHeight == frame.CaptionHeight + frame.ResizeBorderThickness.Top &&
                WindowChrome.GetIsHitTestVisibleInChrome(Named<Menu>("MenuBar")), "Single interactive title row");
            foreach (var name in new[] { "MinimizeButton", "MaximizeButton", "CloseButton" })
            {
                var button = Named<Button>(name);
                Check(button.IsEnabled && WindowChrome.GetIsHitTestVisibleInChrome(button) &&
                    Visuals<System.Windows.Shapes.Path>(button).Single() is { Data: not null } glyph &&
                    ReferenceEquals(glyph.Stroke, window.FindResource("MutedTextBrush")), "Caption glyph uses the current theme");
            }
            Check(Named<Menu>("MenuBar").Items.OfType<MenuItem>().Select(item => item.Header)
                .SequenceEqual(new[] { "文件", "编辑", "导出", "设置", "帮助" }), "Title bar menu order");
            var export = Named<MenuItem>("ExportMenu").Items.OfType<MenuItem>().ToArray();
            Check(export.Select(item => item.Header).SequenceEqual(new[] { "导出当前树…", "导出全部…" }) &&
                export[0].InputGestureText == EditorChrome.Export.Keys, "Export scopes and primary shortcut");
            var menu = Named<MenuItem>("FileMenu");
            menu.ApplyTemplate();
            var popup = (Popup)menu.Template.FindName("PART_Popup", menu);
            // The offscreen window cannot enter WPF menu mode and acquire mouse capture.
            popup.SetCurrentValue(Popup.IsOpenProperty, true);
            try
            {
                Check(menu.Items.Count == 4, "File menu contains the project commands");
                window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                Check(popup.IsOpen, "File submenu opens its themed popup");
                var content = (FrameworkElement)popup.Child;
                var item = (MenuItem)menu.Items[1];
                var point = item.TransformToAncestor(content).Transform(new Point(3, item.ActualHeight / 2));
                var expected = ColorOf((Brush)item.FindResource(item.IsHighlighted ? "SelectedBrush" : "PanelBrush"));
                foreach (var dpi in new[] { 96, 120 })
                {
                    var bitmap = Capture(content, IOPath.ChangeExtension(args[1], $".file-menu-{theme}-{dpi}.png"), dpi);
                    var pixel = new byte[4];
                    bitmap.CopyPixels(new Int32Rect((int)(point.X * dpi / 96), (int)(point.Y * dpi / 96), 1, 1), pixel, pixel.Length, 0);
                    Check(Color.FromArgb(pixel[3], pixel[2], pixel[1], pixel[0]) == expected, $"File menu at {dpi} DPI uses the row background");
                }
            }
            finally { popup.SetCurrentValue(Popup.IsOpenProperty, false); }
        }
        void CheckHelp(string extension, double dpi)
        {
            window.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(window)!, 0, Key.F1)
                { RoutedEvent = Keyboard.PreviewKeyDownEvent });
            var help = window.OwnedWindows.OfType<Window>().Single(candidate => candidate.Title == "帮助");
            try
            {
                ChooseMenuItem("HelpMenu", "快捷键");
                Check(window.OwnedWindows.OfType<Window>().Count(candidate => candidate.Title == "帮助") == 1, "Help opens one window");
                help.UpdateLayout();
                var sections = Visuals<ListBox>(help).Single();
                Check(sections.SelectedIndex == 0 && help.Icon == window.Icon, "Help opens on shortcuts");
                CaptureDialog(help, extension, dpi);
                ChooseMenuItem("HelpMenu", "快速上手");
                Check(sections.SelectedIndex == 1, "Quick Start opens in the same help window");
                ChooseMenuItem("HelpMenu", "关于");
                Check(sections.SelectedIndex == 2, "About opens in the same help window");
                help.UpdateLayout();
                Check(Visuals<TextBlock>(help).Any(text => text.Text == $"版本 {EditorChrome.Version}"), "Help shows the build version");
            }
            finally { help.Close(); }
        }
        void CaptureDialog(Window dialog, string extension, double dpi = 96)
        {
            dialog.UpdateLayout();
            Capture((FrameworkElement)dialog.Content, IOPath.ChangeExtension(args[1], extension), dpi);
        }
    }

    private static void ClickPort(Border node, VerticalAlignment location)
    {
        var port = ((Grid)node.Child).Children.OfType<Ellipse>().Single(ellipse => ellipse.VerticalAlignment == location);
        port.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
            { RoutedEvent = UIElement.MouseLeftButtonDownEvent, Source = port });
    }

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, button));

    private static Button FindButton(Window window, string name) => Visuals<Button>(window).Single(
        button => Equals(button.Content, name) || AutomationProperties.GetName(button) == name);

    private static IEnumerable<T> Visuals<T>(DependencyObject parent) where T : DependencyObject
    {
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            var child = VisualTreeHelper.GetChild(parent, index);
            if (child is T element) yield return element;
            foreach (var descendant in Visuals<T>(child)) yield return descendant;
        }
    }

    private static void WithDialog(Window owner, Button button, string title, Action<Window> interact) =>
        WithDialog(owner, () => Click(button), title, interact);

    private static void WithDialog(Window owner, Action open, string title, Action<Window> interact)
    {
        Exception? failure = null;
        var interaction = owner.Dispatcher.InvokeAsync(() =>
        {
            var dialog = Application.Current.Windows.OfType<Window>().LastOrDefault(window => window.Owner == owner);
            try
            {
                if (dialog is null || dialog.Title != title)
                    throw new InvalidOperationException("Expected dialog: " + title);
                interact(dialog);
                Check(!dialog.IsVisible, "Accept " + title);
            }
            catch (Exception error)
            {
                failure = error;
            }
            finally
            {
                if (dialog?.IsVisible == true) dialog.Close();
            }
        }, DispatcherPriority.ApplicationIdle);
        open();
        if (interaction.Status != DispatcherOperationStatus.Completed)
        {
            interaction.Abort();
            throw new InvalidOperationException("Dialog did not run: " + title);
        }
        if (failure is not null) throw new InvalidOperationException("Dialog verification failed: " + title, failure);
    }

    private static Color ColorOf(Brush brush) => ((SolidColorBrush)brush).Color;

    private static RenderTargetBitmap Capture(FrameworkElement content, string path, double dpi = 96)
    {
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(content.ActualWidth * dpi / 96),
            (int)Math.Ceiling(content.ActualHeight * dpi / 96), dpi, dpi, PixelFormats.Pbgra32);
        bitmap.Render(content);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(path);
        encoder.Save(stream);
        return bitmap;
    }

    private static void Check(bool valid, string message)
    {
        if (!valid) throw new InvalidOperationException("Editor check failed: " + message);
    }
}
