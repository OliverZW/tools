using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using ShapePath = System.Windows.Shapes.Path;

namespace BehaviorTreeEditor;

internal static class Dialogs
{
    public static readonly string[] Kinds = ["string", "number", "boolean"];
    public static readonly string[] KindNames = ["字符串", "数值", "布尔"];

    public static string DefaultValue(string kind) => kind switch
    {
        "number" => "0",
        "boolean" => "false",
        _ => ""
    };

    public static Window Frame(Window owner, string title, double width, double height = 0)
    {
        var window = new Window
        {
            Owner = owner,
            Title = title,
            Width = width,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false,
            ResizeMode = ResizeMode.NoResize,
            UseLayoutRounding = true,
            Style = (Style)owner.FindResource(typeof(Window))
        };
        if (height == 0) window.SizeToContent = SizeToContent.Height;
        else window.Height = height;
        return window;
    }

    public static StackPanel Footer(int top = 13) => new()
    {
        Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, top, 0, 0)
    };

    public static Button Button(Window window, string text, bool primary, Action? action = null, bool cancel = false,
        string? icon = null)
    {
        var button = new Button
        {
            Content = text,
            IsDefault = primary,
            IsCancel = cancel,
            Margin = new Thickness(6, 0, 0, 0),
            MinWidth = 68
        };
        if (primary) button.Style = (Style)window.FindResource("Primary");
        if (icon is not null)
        {
            var content = new StackPanel { Orientation = Orientation.Horizontal };
            var glyph = Icon(window, icon, 13, "ButtonGlyph");
            glyph.Margin = new Thickness(0, 0, 7, 0);
            content.Children.Add(glyph);
            content.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
            button.Content = content;
            AutomationProperties.SetName(button, text);
        }
        if (action is not null) button.Click += (_, _) => action();
        return button;
    }

    public static TextBlock Label(Window window, string text, int top = 0) => new()
    {
        Text = text, Style = (Style)window.FindResource("Hint"), Margin = new Thickness(0, top, 0, 5)
    };

    public static ShapePath Icon(Window window, string key, double size = 16, string style = "Glyph") => new()
    {
        Data = (Geometry)window.FindResource(key), Style = (Style)window.FindResource(style), Width = size, Height = size
    };

    public static Border Card(UIElement child, Thickness padding)
    {
        var card = new Border { Child = child, Padding = padding, CornerRadius = new CornerRadius(9), BorderThickness = new Thickness(1) };
        card.SetResourceReference(Border.BackgroundProperty, "PanelBrush");
        card.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        return card;
    }

    public static DockPanel Sheet(Window window, string title, string help, string icon, UIElement actions)
    {
        var layout = new DockPanel();
        layout.SetResourceReference(Panel.BackgroundProperty, "BackgroundBrush");
        window.Content = layout;
        var header = new DockPanel { LastChildFill = true };
        var mark = Icon(window, icon, 19);
        mark.SetResourceReference(ShapePath.StrokeProperty, "AccentTextBrush");
        var badge = new Border
        {
            Width = 42, Height = 42, CornerRadius = new CornerRadius(10),
            Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center, Child = mark
        };
        badge.SetResourceReference(Border.BackgroundProperty, "AccentBrush");
        DockPanel.SetDock(badge, Dock.Left);
        header.Children.Add(badge);
        var copy = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        copy.Children.Add(new TextBlock
        {
            Text = title, FontSize = 19, FontWeight = FontWeights.SemiBold
        });
        var subtitle = new TextBlock
        {
            Text = help, FontSize = 12, TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 4, 0, 0)
        };
        subtitle.SetResourceReference(TextBlock.ForegroundProperty, "MutedTextBrush");
        copy.Children.Add(subtitle);
        header.Children.Add(copy);
        var top = new Border { Padding = new Thickness(18, 14, 18, 15), Child = header };
        top.SetResourceReference(Border.BackgroundProperty, "ElevatedBrush");
        DockPanel.SetDock(top, Dock.Top);
        layout.Children.Add(top);

        var footer = new Border
        {
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(18, 11, 18, 11), Child = actions
        };
        footer.SetResourceReference(Border.BackgroundProperty, "PanelBrush");
        footer.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        DockPanel.SetDock(footer, Dock.Bottom);
        layout.Children.Add(footer);
        return layout;
    }

    private static StackPanel CardContent(Window window)
    {
        var content = new StackPanel();
        var shell = new Border { Padding = new Thickness(16), Child = Card(content, new Thickness(16)) };
        shell.SetResourceReference(Border.BackgroundProperty, "BackgroundBrush");
        window.Content = shell;
        return content;
    }

    public static void ShowAppearance(Window owner, Appearance appearance)
    {
        var window = Frame(owner, "设置", 380);
        var content = CardContent(window);
        var label = new TextBlock { Text = "外观", Style = (Style)window.FindResource("Section"), Margin = new Thickness(0, 0, 0, 8) };
        content.Children.Add(label);
        var selector = new ComboBox { ItemsSource = new[] { "深色", "浅色" }, SelectedIndex = appearance.Current == Theme.Dark ? 0 : 1 };
        AutomationProperties.SetLabeledBy(selector, label);
        content.Children.Add(selector);
        var status = Label(window, "无法保存外观设置，本次打开仍使用所选主题。", 8);
        status.SetResourceReference(TextBlock.ForegroundProperty, "ErrorBrush");
        status.Visibility = Visibility.Collapsed;
        content.Children.Add(status);
        selector.SelectionChanged += (_, _) =>
        {
            if (selector.SelectedIndex >= 0)
                status.Visibility = appearance.Select(selector.SelectedIndex == 0 ? Theme.Dark : Theme.Light)
                    ? Visibility.Collapsed : Visibility.Visible;
        };
        var footer = Footer(12);
        footer.Children.Add(Button(window, "关闭", false, cancel: true));
        content.Children.Add(footer);
        window.Loaded += (_, _) => selector.Focus();
        window.ShowDialog();
    }

    public static bool? Confirm(Window owner, string title, string message, string accept, string? reject = null) =>
        Notice(owner, title, message, accept, reject, error: false);

    public static void Warn(Window owner, string title, string message) =>
        Notice(owner, title, message, "确定", null, error: true);

    private static bool? Notice(Window owner, string title, string message, string accept, string? reject, bool error)
    {
        var window = Frame(owner, title, 460);
        var content = CardContent(window);
        var text = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap };
        if (error)
            text.SetResourceReference(TextBlock.ForegroundProperty, "ErrorBrush");
        content.Children.Add(new ScrollViewer
        {
            Content = text, MaxHeight = Math.Min(320, SystemParameters.WorkArea.Height / 2),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        });
        var footer = Footer(16);
        bool? result = null;
        if (!error)
            footer.Children.Add(Button(window, "取消", false, cancel: true));
        if (reject is not null)
            footer.Children.Add(Button(window, reject, false, () => { result = false; window.Close(); }));
        footer.Children.Add(error
            ? Button(window, accept, true, cancel: true)
            : Button(window, accept, true, () => { result = true; window.Close(); }));
        content.Children.Add(footer);
        window.ShowDialog();
        return result;
    }

    public static string? Prompt(Window owner, string title, string field, string initial)
    {
        var window = Frame(owner, title, 390);
        var content = new StackPanel { Margin = new Thickness(17) };
        window.Content = content;
        content.Children.Add(Label(window, field));
        var input = new TextBox { Text = initial };
        content.Children.Add(input);
        var footer = Footer();
        footer.Children.Add(Button(window, "取消", false, cancel: true));
        footer.Children.Add(Button(window, "确定", true, () =>
        {
            if (!string.IsNullOrWhiteSpace(input.Text))
                window.DialogResult = true;
        }));
        content.Children.Add(footer);
        window.Loaded += (_, _) => { input.Focus(); input.SelectAll(); };
        return window.ShowDialog() == true ? input.Text.Trim() : null;
    }

    public static TreeDocument? ChooseSubtree(Window owner, TreeDocument[] targets, string? currentId, string title)
    {
        if (targets.Length == 0)
        {
            Warn(owner, title, "没有可用的目标树。请新建另一棵行为树，或检查现有子树引用。");
            return null;
        }

        var window = Frame(owner, title, 510, 370);
        var footer = Footer(0);
        var layout = Sheet(window, title, "选择本工程中的目标树。", "IconStack", footer);
        var choices = new ListBox { Padding = new Thickness(3) };
        choices.Resources[typeof(ScrollBar)] = window.FindResource("SlimScrollBar");
        AutomationProperties.SetName(choices, "目标树");
        var names = targets.ToLookup(tree => tree.Name, StringComparer.Ordinal);
        foreach (var target in targets)
        {
            var name = names[target.Name].Count() > 1 ? $"{target.Name} · {target.Id}" : target.Name;
            var row = new ListBoxItem { Content = name, Tag = target, ToolTip = name };
            choices.Items.Add(row);
            if (target.Id == currentId) choices.SelectedItem = row;
        }

        var body = Card(choices, new Thickness(4));
        body.Margin = new Thickness(18, 14, 18, 14);
        layout.Children.Add(body);
        TreeDocument? Selection() => (choices.SelectedItem as ListBoxItem)?.Tag as TreeDocument;
        footer.Children.Add(Button(window, "取消", false, cancel: true));
        var confirm = Button(window, "确定", true, () => { if (Selection() is not null) window.DialogResult = true; });
        confirm.IsEnabled = Selection() is not null;
        choices.SelectionChanged += (_, _) => confirm.IsEnabled = Selection() is not null;
        footer.Children.Add(confirm);
        window.Loaded += (_, _) => choices.Focus();
        return window.ShowDialog() == true ? Selection() : null;
    }

    private sealed record ParameterRow(Grid Panel, TextBox Key, ComboBox Kind, TextBox Value);

    public static TaskDefinition? EditTask(Window owner, ProjectDocument project, TaskDefinition? existing)
    {
        var title = existing is null ? "新建节点" : "编辑节点";
        var window = Frame(owner, title, 624, 532);
        var actions = Footer(0);
        var footer = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(actions, Dock.Right);
        footer.Children.Add(actions);
        var error = Label(window, "");
        error.SetResourceReference(TextBlock.ForegroundProperty, "ErrorBrush");
        error.Margin = new Thickness(0);
        var errorBox = new Border
        {
            CornerRadius = new CornerRadius(6), Padding = new Thickness(8, 4, 8, 4),
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0),
            Visibility = Visibility.Collapsed, Child = error
        };
        errorBox.SetResourceReference(Border.BackgroundProperty, "ErrorSurfaceBrush");
        footer.Children.Add(errorBox);
        var layout = Sheet(window, title, "在 Unity 或 Cocos 游戏代码中实现节点逻辑，并用 NodeRegistry 注册相同的类型标识。",
            "IconCode", footer);
        var form = new StackPanel();
        var scroll = new ScrollViewer
        {
            Content = form, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Margin = new Thickness(18, 14, 18, 14)
        };
        scroll.Resources[typeof(ScrollBar)] = window.FindResource("SlimScrollBar");
        var choiceStyle = (Style)window.FindResource("DialogChoice");
        var name = new TextBox { Text = existing?.Name ?? "" };
        var id = new TextBox { Text = existing?.Id ?? "", IsReadOnly = existing is not null };
        AutomationProperties.SetName(name, "显示名称");
        AutomationProperties.SetName(id, "类型标识");
        var rows = new List<ParameterRow>();
        var parameters = new StackPanel();
        var columnLabels = ParameterGrid();
        var empty = Label(window, "为需要在画布中配置的值添加参数。");
        empty.Margin = new Thickness(0, 3, 0, 4);
        TaskDefinition? result = null;
        actions.Children.Add(Button(window, "取消", false, cancel: true));
        actions.Children.Add(Button(window, "确定", true, () =>
        {
            var typeId = id.Text.Trim();
            var displayName = name.Text.Trim();
            if (displayName.Length == 0) { ShowError("请输入显示名称。"); return; }
            if (!ProjectFormat.Identifier(typeId)) { ShowError("类型标识需要以英文字母开头，可包含数字、点、下划线和连字符。"); return; }
            if (project.Tasks.Any(item => item != existing && item.Id == typeId)) { ShowError("类型标识已存在。"); return; }

            var args = new List<NodeArg>();
            foreach (var row in rows)
            {
                if (row.Kind.SelectedIndex < 0) { ShowError("请选择参数类型。"); return; }
                var key = row.Key.Text.Trim();
                var kind = Kinds[row.Kind.SelectedIndex];
                var value = kind == "string" ? row.Value.Text : row.Value.Text.Trim();
                var arg = new NodeArg(key, kind, value);
                if (!ProjectFormat.Identifier(key) || args.Any(other => other.Key == key))
                {
                    ShowError("参数名必须是唯一的标识，以英文字母开头。");
                    return;
                }
                if (!ProjectFormat.ValidValue(arg))
                {
                    ShowError($"参数「{key}」的默认值无效。布尔值使用 true 或 false，数值使用小数点。");
                    return;
                }
                args.Add(arg);
            }
            result = new TaskDefinition
            {
                Name = displayName, Id = typeId, Parameters = args
            };
            window.DialogResult = true;
        }));
        layout.Children.Add(scroll);

        var fieldCard = new StackPanel();
        var fields = new Grid();
        fields.ColumnDefinitions.Add(new ColumnDefinition());
        fields.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
        fields.ColumnDefinitions.Add(new ColumnDefinition());
        AddColumn(fields, Field("显示名称", name), 0);
        AddColumn(fields, Field("类型标识", id), 2);
        fieldCard.Children.Add(fields);
        form.Children.Add(Card(fieldCard, new Thickness(12)));

        var parametersContent = new StackPanel();
        var parametersHeader = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        var add = Button(window, "添加参数", false, () => AddParameter(new NodeArg("", "string", "")), icon: "IconPlus");
        DockPanel.SetDock(add, Dock.Right);
        parametersHeader.Children.Add(add);
        parametersHeader.Children.Add(new TextBlock
        {
            Text = "参数", Style = (Style)window.FindResource("Section"), VerticalAlignment = VerticalAlignment.Center
        });
        parametersContent.Children.Add(parametersHeader);
        AddColumn(columnLabels, Label(window, "参数名"), 0);
        AddColumn(columnLabels, Label(window, "类型"), 1);
        AddColumn(columnLabels, Label(window, "默认值"), 2);
        parametersContent.Children.Add(columnLabels);
        parametersContent.Children.Add(parameters);
        parametersContent.Children.Add(empty);
        var card = Card(parametersContent, new Thickness(12));
        card.Margin = new Thickness(0, 10, 0, 0);
        form.Children.Add(card);
        if (existing is not null)
            foreach (var arg in existing.Parameters) AddParameter(arg);
        UpdateParameterVisibility();
        window.Loaded += (_, _) => name.Focus();
        return window.ShowDialog() == true ? result : null;

        StackPanel Field(string caption, Control control)
        {
            var field = new StackPanel();
            field.Children.Add(Label(window, caption));
            field.Children.Add(control);
            return field;
        }

        void ShowError(string message)
        {
            error.Text = message;
            errorBox.Visibility = Visibility.Visible;
        }

        void UpdateParameterVisibility()
        {
            columnLabels.Visibility = rows.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            empty.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        void AddParameter(NodeArg arg)
        {
            var panel = ParameterGrid();
            panel.Margin = new Thickness(0, 0, 0, 7);
            var key = new TextBox { Text = arg.Key, Margin = new Thickness(0, 0, 7, 0) };
            var kind = new ComboBox
            {
                Style = choiceStyle, ItemsSource = KindNames, SelectedIndex = Array.IndexOf(Kinds, arg.Kind),
                Margin = new Thickness(0, 0, 7, 0)
            };
            var value = new TextBox { Text = arg.Value, Margin = new Thickness(0, 0, 7, 0) };
            AutomationProperties.SetName(key, "参数名");
            AutomationProperties.SetName(kind, "参数类型");
            AutomationProperties.SetName(value, "默认值");
            var row = new ParameterRow(panel, key, kind, value);
            var remove = Button(window, "移除", false, () =>
            {
                rows.Remove(row);
                parameters.Children.Remove(row.Panel);
                UpdateParameterVisibility();
            });
            remove.MinWidth = 48;
            remove.Padding = new Thickness(6, 4, 6, 4);
            remove.Margin = new Thickness(0);
            remove.Style = (Style)window.FindResource("DangerButton");
            AddColumn(panel, key, 0);
            AddColumn(panel, kind, 1);
            AddColumn(panel, value, 2);
            AddColumn(panel, remove, 3);
            kind.SelectionChanged += (_, _) =>
            {
                if (kind.SelectedIndex >= 0) value.Text = DefaultValue(Kinds[kind.SelectedIndex]);
            };
            rows.Add(row);
            parameters.Children.Add(panel);
            UpdateParameterVisibility();
        }
    }

    private static Grid ParameterGrid() => new()
    {
        ColumnDefinitions =
        {
            new ColumnDefinition { Width = new GridLength(1.2, GridUnitType.Star) },
            new ColumnDefinition { Width = new GridLength(105) },
            new ColumnDefinition(),
            new ColumnDefinition { Width = new GridLength(50) }
        }
    };

    private static void AddColumn(Grid grid, UIElement item, int column)
    {
        Grid.SetColumn(item, column);
        grid.Children.Add(item);
    }
}

internal sealed class TasksDialog
{
    private readonly Window window;
    private readonly ListBox definitions;
    private readonly TextBlock count;
    private readonly StackPanel empty;
    private readonly Button editButton;
    private readonly Button deleteButton;
    public ProjectDocument Project { get; }

    public TasksDialog(Window owner, ProjectDocument project)
    {
        Project = project;
        window = Dialogs.Frame(owner, "自定义节点", 680, 452);
        var footer = new DockPanel { LastChildFill = false };
        var actions = Dialogs.Footer(0);
        DockPanel.SetDock(actions, Dock.Right);
        footer.Children.Add(actions);
        actions.Children.Add(Dialogs.Button(window, "取消", false, cancel: true));
        actions.Children.Add(Dialogs.Button(window, "应用", true, () => window.DialogResult = true));

        var selectionActions = new StackPanel { Orientation = Orientation.Horizontal };
        editButton = Dialogs.Button(window, "编辑", false, Edit, icon: "IconEdit");
        editButton.Margin = new Thickness(0);
        deleteButton = Dialogs.Button(window, "删除", false, Remove, icon: "IconTrash");
        deleteButton.Style = (Style)window.FindResource("DangerButton");
        selectionActions.Children.Add(editButton);
        selectionActions.Children.Add(deleteButton);
        footer.Children.Add(selectionActions);
        var layout = Dialogs.Sheet(window, "自定义节点", "设置节点参数和默认值。节点逻辑由游戏代码提供。", "IconCode", footer);

        var body = new DockPanel { Margin = new Thickness(18, 15, 18, 14) };
        layout.Children.Add(body);
        var toolbar = new DockPanel { Margin = new Thickness(0, 0, 0, 9) };
        DockPanel.SetDock(toolbar, Dock.Top);
        body.Children.Add(toolbar);
        var create = Dialogs.Button(window, "新建节点", false, Add, icon: "IconPlus");
        DockPanel.SetDock(create, Dock.Right);
        toolbar.Children.Add(create);

        var listHeading = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        listHeading.Children.Add(new TextBlock
        {
            Text = "节点定义", Style = (Style)window.FindResource("Section"), VerticalAlignment = VerticalAlignment.Center
        });
        count = Dialogs.Label(window, "");
        count.Margin = new Thickness(0);
        count.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
        var countBadge = new Border
        {
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(7, 2, 7, 3), Margin = new Thickness(8, 0, 0, 0), Child = count
        };
        countBadge.SetResourceReference(Border.BackgroundProperty, "SelectedBrush");
        listHeading.Children.Add(countBadge);
        toolbar.Children.Add(listHeading);

        var list = new Grid();
        definitions = new ListBox { Padding = new Thickness(0) };
        definitions.Resources[typeof(ScrollBar)] = window.FindResource("SlimScrollBar");
        AutomationProperties.SetName(definitions, "节点定义");
        definitions.MouseDoubleClick += (_, _) => Edit();
        definitions.SelectionChanged += (_, _) => UpdateSelection();
        list.Children.Add(definitions);
        empty = new StackPanel
        {
            IsHitTestVisible = false, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
        };
        var emptyIcon = Dialogs.Icon(window, "IconCode", 22);
        emptyIcon.Margin = new Thickness(0, 0, 0, 9);
        empty.Children.Add(emptyIcon);
        var emptyText = Dialogs.Label(window, "新建自定义节点后，可从节点库插入到行为树。");
        emptyText.TextAlignment = TextAlignment.Center;
        empty.Children.Add(emptyText);
        list.Children.Add(empty);
        body.Children.Add(Dialogs.Card(list, new Thickness(5)));
        Refresh(null);
    }

    public bool? ShowDialog() => window.ShowDialog();

    private void Refresh(string? selected)
    {
        definitions.Items.Clear();
        foreach (var node in Project.Tasks)
        {
            var item = new ListBoxItem { Content = DefinitionRow(node), Tag = node, Padding = new Thickness(9, 7, 9, 7) };
            AutomationProperties.SetName(item, node.Name);
            definitions.Items.Add(item);
            if (node.Id == selected) definitions.SelectedItem = item;
        }
        count.Text = $"{definitions.Items.Count} 个";
        empty.Visibility = definitions.Items.IsEmpty ? Visibility.Visible : Visibility.Collapsed;
        UpdateSelection();
    }

    private TaskDefinition? Selection => (definitions.SelectedItem as ListBoxItem)?.Tag as TaskDefinition;

    private void UpdateSelection()
    {
        editButton.IsEnabled = Selection is not null;
        deleteButton.IsEnabled = editButton.IsEnabled;
    }

    private DockPanel DefinitionRow(TaskDefinition node)
    {
        var glyph = Dialogs.Icon(window, "IconCode", 16);
        glyph.SetResourceReference(ShapePath.StrokeProperty, "ScriptBrush");
        var badge = new Border
        {
            CornerRadius = new CornerRadius(8), Width = 34, Height = 34, Child = glyph,
            Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center
        };
        badge.SetResourceReference(Border.BackgroundProperty, "ScriptWashBrush");
        var row = new DockPanel();
        DockPanel.SetDock(badge, Dock.Left);
        row.Children.Add(badge);

        var details = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        details.Children.Add(new TextBlock { Text = node.Name, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
        var metadataLabel = new TextBlock
        {
            Text = $"类型标识 · {node.Id}", FontSize = 12,
            Margin = new Thickness(0, 3, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis
        };
        metadataLabel.SetResourceReference(TextBlock.ForegroundProperty, "MutedTextBrush");
        details.Children.Add(metadataLabel);
        row.Children.Add(details);
        return row;
    }

    private void Add()
    {
        var added = Dialogs.EditTask(window, Project, null);
        if (added is null) return;
        Project.Tasks.Add(added);
        Refresh(added.Id);
    }

    private void Edit()
    {
        if (Selection is not { } old) return;
        var edited = Dialogs.EditTask(window, Project, old);
        if (edited is null) return;
        Project.Tasks[Project.Tasks.IndexOf(old)] = edited;
        foreach (var node in Project.Trees.SelectMany(tree => tree.Nodes).Where(node => node.Type == old.Type))
        {
            node.Args = edited.Parameters.Select(param =>
                node.Args.Find(arg => arg.Key == param.Key && arg.Kind == param.Kind) ?? param).ToList();
        }
        Refresh(edited.Id);
    }

    private void Remove()
    {
        if (Selection is not { } selected) return;
        var locations = (from tree in Project.Trees
                         from node in tree.Nodes
                         where node.Type == selected.Type
                         select $"{tree.Name} · {ProjectFormat.NodeName(Project, node)} [{node.Id}]").ToArray();
        if (locations.Length > 0)
        {
            Dialogs.Warn(window, "无法删除自定义节点", "请先处理以下引用：\n" + string.Join("\n", locations));
            return;
        }
        Project.Tasks.Remove(selected);
        Refresh(null);
    }
}
