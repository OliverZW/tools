using System.ComponentModel;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;

namespace BehaviorTreeEditor;

public partial class MainWindow : Window
{
    private const string ProjectFilter = "行为树工程 (*.btproj)|*.btproj";
    private const string JsonFilter = "行为树 JSON (*.json)|*.json";
    private record Snapshot(byte[] Document, string? TreeId, string? NodeId);
    private sealed record NodeChoice(string Type, string Name, NodeAppearance Appearance)
    {
        public string Group => Appearance.CategoryLabel;
        public override string ToString() => Name;
    }

    private ProjectDocument project = ProjectFormat.NewProject();
    private string? path;
    private byte[] documentState = [];
    private byte[] savedState = [];
    private string? activeTreeId;
    private string? activeNodeId;
    private string? highlightedChild;
    private string? connectingFrom;
    private readonly List<Snapshot> undo = [];
    private readonly List<Snapshot> redo = [];
    private readonly MenuItem undoItem;
    private readonly MenuItem redoItem;
    private readonly MenuItem exportCurrentItem;
    private readonly MenuItem exportAllItem;
    private static readonly Shortcut ExportShortcut = EditorChrome.Export with { Label = "导出当前树…" };
    private bool refreshing;
    private (string Id, string Name)[] paletteTasks = [];

    private TreeDocument? ActiveTree => project.Trees.Find(tree => tree.Id == activeTreeId);
    private GraphNode? SelectedNode => ActiveTree?.Nodes.Find(node => node.Id == activeNodeId);
    private bool Dirty => !documentState.AsSpan().SequenceEqual(savedState);

    private readonly EditorChrome chrome;
    private static readonly Shortcut DeleteShortcut = new("删除节点", "Delete", "节点画布获得焦点时");

    public MainWindow(string? initialFile = null)
    {
        InitializeComponent();
        EditorChrome.AttachTitleBar(this);
        chrome = new EditorChrome(this, "行为树编辑器",
            ["新建或打开工程，在左侧选择要编辑的行为树。", "从节点库拖入节点，点击父节点输出端和子节点输入端完成连线。", "画布上的连线编号表示组合节点的子节点顺序。在节点属性中调整参数和顺序。", "导出当前树或全部行为树。校验失败时，点击问题可定位。"],
            [ExportShortcut],
            [EditorChrome.Undo, EditorChrome.Redo, DeleteShortcut],
            [new("缩放", "滚轮"), new("平移", "中键拖动"), new("取消连线或拖动", "Esc")]);
        EditorChrome.AttachFileMenu(FileMenu, NewClicked, OpenClicked, SaveClicked, SaveAsClicked);
        undoItem = EditorChrome.Item(EditorChrome.Undo, UndoClicked, (Geometry)FindResource("IconUndo"));
        redoItem = EditorChrome.Item(EditorChrome.Redo, RedoClicked, (Geometry)FindResource("IconRedo"));
        EditorChrome.AttachEditMenu(EditMenu, undoItem, redoItem);
        exportCurrentItem = EditorChrome.Item(ExportShortcut, ExportCurrentClicked);
        exportAllItem = EditorChrome.Item("导出全部…", ExportAllClicked);
        ExportMenu.Items.Add(exportCurrentItem);
        ExportMenu.Items.Add(exportAllItem);
        SettingsMenu.Items.Add(EditorChrome.Item("外观…", AppearanceClicked));
        chrome.AttachHelpMenu(HelpMenu);
        FitButton.ToolTip = $"适应画布 · {EditorChrome.Fit.Keys}";
        InitializeCanvas();
        OpenDocument(project, null);
        SetStatus("新建工程");
        var appearance = ((App)Application.Current).Appearance;
        Loaded += (_, _) =>
        {
            appearance.Changed += RefreshCanvasGrid;
            if (!string.IsNullOrWhiteSpace(initialFile))
                OpenPath(initialFile);
            else
                FitCanvas();
        };
        Unloaded += (_, _) => appearance.Changed -= RefreshCanvasGrid;
    }

    private void OpenDocument(ProjectDocument document, string? filePath)
    {
        project = document;
        path = filePath;
        savedState = documentState = ProjectFormat.EncodeHistory(project);
        activeTreeId = project.Trees.FirstOrDefault()?.Id;
        activeNodeId = null;
        connectingFrom = null;
        highlightedChild = null;
        undo.Clear();
        redo.Clear();
        IssuesPanel.Visibility = Visibility.Collapsed;
        Refresh();
        FitCanvas();
    }

    private Snapshot Capture() => new(documentState, activeTreeId, activeNodeId);

    private void Record(Snapshot original)
    {
        undo.Add(original);
        if (undo.Count > 80) undo.RemoveAt(0);
        redo.Clear();
        IssuesPanel.Visibility = Visibility.Collapsed;
    }

    private bool Commit(Action change, string description, bool fullRefresh = true)
    {
        var original = Capture();
        change();
        var updated = ProjectFormat.EncodeHistory(project);
        if (original.Document.AsSpan().SequenceEqual(updated)) return false;
        documentState = updated;
        Record(original);
        if (fullRefresh) Refresh();
        else UpdateHeader();
        SetStatus(description);
        return true;
    }

    private void History(List<Snapshot> from, List<Snapshot> to, string description)
    {
        if (from.Count == 0 || dragNode is not null) return;
        var item = from[^1];
        var previousTreeId = activeTreeId;
        from.RemoveAt(from.Count - 1);
        to.Add(Capture());
        project = ProjectFormat.Decode(item.Document);
        documentState = item.Document;
        activeTreeId = item.TreeId;
        activeNodeId = item.NodeId;
        highlightedChild = null;
        connectingFrom = null;
        IssuesPanel.Visibility = Visibility.Collapsed;
        Refresh();
        if (previousTreeId != activeTreeId) FitCanvas();
        SetStatus(description);
    }

    private void Refresh()
    {
        refreshing = true;
        try
        {
            RefreshTreeList();
            RefreshPalette();
            Palette.IsEnabled = ActiveTree is not null;
            UpdateHeader();
            RenderGraph();
            RenderInspector();
        }
        finally { refreshing = false; }
    }

    private void RefreshTreeList()
    {
        var items = TreeList.Items;
        bool sameRows = items.Count == project.Trees.Count;
        for (int row = 0; sameRows && row < items.Count; row++)
            sameRows = ((ListBoxItem)items[row]).Tag as string == project.Trees[row].Id;
        if (!sameRows)
        {
            items.Clear();
            foreach (var tree in project.Trees)
                items.Add(new ListBoxItem { ContentTemplate = TreeList.ItemTemplate, Tag = tree.Id });
        }
        ListBoxItem? selected = null;
        for (int row = 0; row < items.Count; row++)
        {
            var item = (ListBoxItem)items[row];
            var tree = project.Trees[row];
            if (item.Content as string != tree.Name)
            {
                item.Content = tree.Name;
                item.ToolTip = tree.Name;
            }
            if (tree.Id == activeTreeId) selected = item;
        }
        if (TreeList.SelectedItem != selected) TreeList.SelectedItem = selected;
    }

    private void RefreshPalette()
    {
        var tasks = project.Tasks.Select(task => (task.Id, task.Name));
        if (Palette.ItemsSource is not null && tasks.SequenceEqual(paletteTasks)) return;
        paletteTasks = tasks.ToArray();
        var selectedType = (Palette.SelectedItem as NodeChoice)?.Type;
        var choices = ProjectFormat.BuiltIns.Select(node => new NodeChoice(node.Type,
                node.Type == ProjectFormat.RunSubtree ? node.Name + "…" : node.Name, AppearanceOf(node.Type)))
            .Concat(project.Tasks.Select(task => new NodeChoice(task.Type, task.Name, AppearanceOf(task.Type))))
            .OrderBy(choice => choice.Appearance.Category).ToArray();
        var grouped = CollectionViewSource.GetDefaultView(choices);
        grouped.GroupDescriptions.Add(new PropertyGroupDescription(nameof(NodeChoice.Group)));
        Palette.ItemsSource = grouped;
        Palette.SelectedItem = choices.FirstOrDefault(choice => choice.Type == selectedType);
    }

    private void UpdateHeader()
    {
        var dirty = Dirty;
        var name = path is null ? project.Name : Path.GetFileNameWithoutExtension(path);
        ProjectLabel.Text = name + (dirty ? "  •" : "");
        Title = $"{name}{(dirty ? " *" : "")} · 行为树编辑器";
        TreeLabel.Text = ActiveTree?.Name ?? "新建一棵树以开始";
        NodeCount.Text = $"{project.Trees.Count} 棵树  ·  {ActiveTree?.Nodes.Count ?? 0} 个节点";
        undoItem.IsEnabled = undo.Count > 0;
        redoItem.IsEnabled = redo.Count > 0;
        exportCurrentItem.IsEnabled = ActiveTree is not null;
        exportAllItem.IsEnabled = project.Trees.Count > 0;
    }

    private void SetStatus(string message) => StatusLabel.Text = message;

    private void SwitchTree(string? id)
    {
        if (id == activeTreeId) return;
        activeTreeId = id;
        activeNodeId = null;
        connectingFrom = null;
        highlightedChild = null;
        Refresh();
        FitCanvas();
    }

    private void SelectNode(string? id)
    {
        if (id == activeNodeId) return;
        activeNodeId = id;
        highlightedChild = null;
        UpdateNodeSelection();
        RenderInspector();
    }

    private bool ReadyToReplace()
    {
        if (!Dirty) return true;
        var choice = Dialogs.Confirm(this, "保存工程", "当前工程有未保存的修改。是否保存？", "保存", "不保存");
        return choice == false || choice == true && Save(false);
    }

    private void NewProject()
    {
        if (!ReadyToReplace()) return;
        OpenDocument(ProjectFormat.NewProject(), null);
        SetStatus("新建工程");
    }

    private void OpenProject()
    {
        if (!ReadyToReplace()) return;
        var dialog = new OpenFileDialog { Filter = ProjectFilter, DefaultExt = ".btproj", CheckFileExists = true };
        if (dialog.ShowDialog(this) == true) OpenPath(dialog.FileName);
    }

    private void OpenPath(string filePath)
    {
        try
        {
            var document = ProjectFormat.Decode(File.ReadAllText(filePath));
            OpenDocument(document, Path.GetFullPath(filePath));
            SetStatus($"已打开 {Path.GetFileName(filePath)}");
        }
        catch (Exception error) when (FileError(error))
        {
            ShowError("打开失败", error.Message);
        }
    }

    private bool Save(bool saveAs)
    {
        var destination = path;
        if (destination is null || saveAs)
        {
            var dialog = new SaveFileDialog
            {
                Filter = ProjectFilter, DefaultExt = ".btproj", AddExtension = true,
                FileName = path is null ? "行为树工程" : Path.GetFileNameWithoutExtension(path)
            };
            if (dialog.ShowDialog(this) != true) return false;
            destination = dialog.FileName;
        }
        try
        {
            var contents = ProjectFormat.Encode(project);
            ProjectFormat.WriteFile(destination, contents);
            path = destination;
            savedState = documentState;
            UpdateHeader();
            SetStatus($"已保存 {Path.GetFileName(destination)}");
            return true;
        }
        catch (Exception error) when (FileError(error))
        {
            ShowError("保存失败", error.Message);
            return false;
        }
    }

    private static bool FileError(Exception error) =>
        error is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or ArgumentException or NotSupportedException;

    private void ShowError(string title, string details) =>
        Dialogs.Warn(this, title, details);

    private void AddTreeClicked(object sender, RoutedEventArgs e)
    {
        var name = Dialogs.Prompt(this, "新建行为树", "树名称", $"行为树 {project.Trees.Count + 1}");
        if (name is null) return;
        var tree = new TreeDocument { Name = name };
        Commit(() =>
        {
            project.Trees.Add(tree);
            activeTreeId = tree.Id;
            activeNodeId = null;
            connectingFrom = null;
        }, $"已添加「{name}」");
        FitCanvas();
    }

    private void RenameTreeClicked(object sender, RoutedEventArgs e)
    {
        if (ActiveTree is not { } tree) return;
        if (Dialogs.Prompt(this, "重命名行为树", "树名称", tree.Name) is { } name)
            Commit(() => tree.Name = name, $"已重命名为「{name}」");
    }

    private void RemoveTreeClicked(object sender, RoutedEventArgs e)
    {
        if (ActiveTree is not { } tree) return;
        var callers = (from caller in project.Trees
                       from node in caller.Nodes
                       where node.Type == ProjectFormat.RunSubtree && node.TargetTreeId == tree.Id
                       select $"{caller.Name} · {ProjectFormat.NodeName(project, node)} [{node.Id}]").ToArray();
        if (callers.Length != 0)
        {
            ShowError("无法删除行为树", "请先处理以下调用：\n" + string.Join("\n", callers));
            return;
        }
        if (Dialogs.Confirm(this, "删除行为树", $"删除「{tree.Name}」及其所有节点？", "删除") != true)
            return;
        Commit(() =>
        {
            project.Trees.Remove(tree);
            activeTreeId = project.Trees.FirstOrDefault()?.Id;
            activeNodeId = null;
            connectingFrom = null;
        }, $"已删除「{tree.Name}」");
        FitCanvas();
    }

    private void ManageCustomNodesClicked(object sender, RoutedEventArgs e)
    {
        var dialog = new TasksDialog(this, ProjectFormat.Decode(documentState));
        if (dialog.ShowDialog() == true)
            Commit(() =>
            {
                project = dialog.Project;
                connectingFrom = null;
            }, "已更新工程的自定义节点");
    }

    private void Export(bool all)
    {
        var trees = all ? project.Trees.ToArray() : ActiveTree is { } current ? [current] : [];
        if (trees.Length == 0)
        {
            SetStatus("工程中没有可导出的行为树。");
            return;
        }
        var exporter = new TreeExporter(project);
        var results = trees.Select(exporter.Export).ToArray();
        var problems = results.Select(result => result.Error).OfType<Diagnostic>().Distinct().ToArray();
        if (problems.Length != 0)
        {
            IssueList.Items.Clear();
            foreach (var problem in problems)
                IssueList.Items.Add(new ListBoxItem { Tag = problem, Content = problem.Message, ToolTip = problem.Message });
            IssuesPanel.Visibility = Visibility.Visible;
            SetStatus("导出校验未通过。选择问题可定位节点。");
            IssueList.SelectedIndex = 0;
            return;
        }
        IssuesPanel.Visibility = Visibility.Collapsed;

        var targets = new List<string>();
        if (all)
        {
            var folder = new OpenFolderDialog { Title = "选择批量导出目录" };
            if (folder.ShowDialog(this) != true) return;
            targets.AddRange(trees.Select(tree => Path.Combine(folder.FolderName, ProjectFormat.ExportFileName(tree))));
            if (targets.Distinct(StringComparer.OrdinalIgnoreCase).Count() != targets.Count || targets.Any(Directory.Exists))
            {
                ShowError("导出路径冲突", "导出文件名重复或与现有目录重名。请调整树的名称或选择其他目录。");
                return;
            }
            var existing = targets.Count(File.Exists);
            if (existing > 0 && Dialogs.Confirm(this, "确认覆盖", $"将覆盖 {existing} 个现有 JSON 文件。继续导出？", "覆盖") != true)
                return;
        }
        else
        {
            var dialog = new SaveFileDialog
            {
                Filter = JsonFilter, FileName = ProjectFormat.ExportFileName(trees[0]), DefaultExt = ".json", AddExtension = true
            };
            if (dialog.ShowDialog(this) != true) return;
            targets.Add(dialog.FileName);
        }
        int written = 0;
        try
        {
            var documents = results.Select(result => JsonSerializer.Serialize(result.Tree, ProjectFormat.Json)).ToArray();
            for (; written < targets.Count; written++)
                ProjectFormat.WriteFile(targets[written], documents[written]);
            SetStatus(all ? $"已导出 {targets.Count} 棵树至 {Path.GetDirectoryName(targets[0])}" :
                $"已导出 {Path.GetFileName(targets[0])}");
        }
        catch (Exception error) when (FileError(error))
        {
            ShowError("导出失败", $"已写入 {written}/{targets.Count} 个文件。\n{error.Message}");
        }
    }

    private void IssueSelected(object sender, SelectionChangedEventArgs e)
    {
        if ((IssueList.SelectedItem as ListBoxItem)?.Tag is Diagnostic issue)
        {
            SwitchTree(issue.TreeId);
            SelectNode(issue.NodeId);
            if (SelectedNode is { } node) CenterNode(node);
        }
    }

    private void TreeSelected(object sender, SelectionChangedEventArgs e)
    {
        if (!refreshing && (TreeList.SelectedItem as ListBoxItem)?.Tag is string id)
            SwitchTree(id);
    }

    private void WindowKeys(object sender, KeyEventArgs e)
    {
        if (chrome.HandleGlobalKey(e, FileMenu))
            return;
        var textEntry = e.OriginalSource is System.Windows.Controls.Primitives.TextBoxBase;
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            switch (e.Key)
            {
                case Key.N: MoveTextFocus(); NewProject(); break;
                case Key.O: MoveTextFocus(); OpenProject(); break;
                case Key.S: MoveTextFocus(); Save(Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)); break;
                case Key.E when Keyboard.Modifiers == ModifierKeys.Control && exportCurrentItem.IsEnabled:
                    MoveTextFocus(); Export(false); break;
                case Key.Z when !textEntry: History(undo, redo, "已撤销"); break;
                case Key.Y when !textEntry: History(redo, undo, "已重做"); break;
                default: return;
            }
        }
        else
        {
            switch (e.Key)
            {
                case Key.Escape when dragNode is not null || connectingFrom is not null:
                    CancelCanvasGesture(); break;
                case Key.Delete when EditorChrome.KeyOriginatesIn(e, Viewport) && Keyboard.Modifiers == ModifierKeys.None:
                    DeleteSelectedNode(); break;
                case Key.F when EditorChrome.KeyOriginatesIn(e, Viewport) && Keyboard.Modifiers == ModifierKeys.None:
                    FitCanvas(); break;
                default: return;
            }
        }
        e.Handled = true;
    }

    private void MoveTextFocus() => Viewport.Focus();
    private void WindowClosing(object? sender, CancelEventArgs e)
    {
        MoveTextFocus();
        e.Cancel = !ReadyToReplace();
    }

    private void NewClicked(object sender, RoutedEventArgs e) => NewProject();
    private void AppearanceClicked(object sender, RoutedEventArgs e) =>
        Dialogs.ShowAppearance(this, ((App)Application.Current).Appearance);
    private void OpenClicked(object sender, RoutedEventArgs e) => OpenProject();
    private void SaveClicked(object sender, RoutedEventArgs e) => Save(false);
    private void SaveAsClicked(object sender, RoutedEventArgs e) => Save(true);
    private void UndoClicked(object sender, RoutedEventArgs e) => History(undo, redo, "已撤销");
    private void RedoClicked(object sender, RoutedEventArgs e) => History(redo, undo, "已重做");
    private void FitClicked(object sender, RoutedEventArgs e) => FitCanvas();
    private void ExportAllClicked(object sender, RoutedEventArgs e) => Export(true);
    private void ExportCurrentClicked(object sender, RoutedEventArgs e) => Export(false);
    private void CloseIssues(object sender, RoutedEventArgs e) => IssuesPanel.Visibility = Visibility.Collapsed;
}
