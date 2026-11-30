using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ShapePath = System.Windows.Shapes.Path;

namespace BehaviorTreeEditor;

public partial class MainWindow
{
    private void RenderInspector()
    {
        Inspector.Children.Clear();
        if (ActiveTree is not { } tree || SelectedNode is not { } node)
        {
            var prompt = new StackPanel();
            prompt.Children.Add(new ShapePath
            {
                Data = (Geometry)FindResource("IconTune"), Style = (Style)FindResource("Glyph"),
                Width = 20, Height = 20, Margin = new Thickness(0, 0, 0, 9)
            });
            var hint = InspectorText("选择画布上的节点查看属性", "Hint");
            hint.TextAlignment = TextAlignment.Center;
            prompt.Children.Add(hint);
            var card = new Border
            {
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8), Padding = new Thickness(9, 18, 9, 18), Child = prompt
            };
            card.SetResourceReference(Border.BackgroundProperty, "ElevatedBrush");
            card.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
            Inspector.Children.Add(card);
            return;
        }

        var title = InspectorText(ProjectFormat.NodeName(project, node), "Section", 7);
        title.FontSize = 19;
        Inspector.Children.Add(title);
        var definition = ProjectFormat.TaskFor(project, node.Type);
        var appearance = AppearanceOf(node.Type);
        var classification = node.Id == tree.RootId ? $"根节点 · {appearance.Label}" : appearance.Label;
        var nodeKind = InspectorText(classification, "Hint");
        nodeKind.SetResourceReference(TextBlock.ForegroundProperty, appearance.Ink);
        var categoryBadge = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Left, CornerRadius = new CornerRadius(6),
            Padding = new Thickness(7, 3, 7, 4), Margin = new Thickness(0, 0, 0, 8), Child = nodeKind
        };
        categoryBadge.SetResourceReference(Border.BackgroundProperty, appearance.Wash);
        Inspector.Children.Add(categoryBadge);
        var detail = definition is not null ? $"任务类型 · {definition.Id}" : ProjectFormat.TypeName(project, node.Type);
        if (detail != title.Text)
            Inspector.Children.Add(InspectorText(detail, "Hint", 4));
        Inspector.Children.Add(InspectorText(appearance.Rule, "Hint", 12));

        Inspector.Children.Add(InspectorText("显示名称", "Hint", 4));
        var label = AddTextEditor(node.Label, text =>
        {
            var name = text.Trim();
            if (node == SelectedNode && node.Label != name &&
                Commit(() => node.Label = name, "已更新节点名称", false))
            {
                title.Text = ProjectFormat.NodeName(project, node);
                RefreshNodeContent(node);
            }
        });
        label.ToolTip = "留空时使用节点类型名称";

        if (node.Type == ProjectFormat.RunSubtree)
            AddSubtreeControls(tree, node);

        if (node.Args.Count > 0)
            AddInspectorSection("参数");
        var isComparison = node.Type == ProjectFormat.BlackboardComparison;
        foreach (var arg in node.Args.ToArray())
        {
            if (isComparison && arg.Key == ProjectFormat.ComparisonOperatorKey) continue;
            var isComparisonValue = isComparison && arg.Key == "value";
            var caption = definition is null ? ProjectFormat.ParameterName(node.Type, arg.Key) : arg.Key;
            Inspector.Children.Add(InspectorText(isComparisonValue ? "值类型" : caption, "Hint", 4));
            if (ProjectFormat.UsesBlackboardValue(node.Type) && arg.Key == "value")
            {
                var kindPicker = AddChoices(Dialogs.KindNames, Array.IndexOf(Dialogs.Kinds, arg.Kind));
                kindPicker.SelectionChanged += (_, _) =>
                {
                    if (kindPicker.SelectedIndex < 0 || node != SelectedNode) return;
                    var kind = Dialogs.Kinds[kindPicker.SelectedIndex];
                    if (kind != arg.Kind)
                    {
                        ChangeArgument(node, arg.Key, kind, Dialogs.DefaultValue(kind));
                        RenderInspector();
                    }
                };
            }
            if (isComparisonValue)
            {
                AddComparisonOperator(node, arg.Kind);
                Inspector.Children.Add(InspectorText("比较值", "Hint", 4));
            }
            if (arg.Kind == "boolean")
            {
                var values = AddChoices(["true", "false"], arg.Value == "true" ? 0 : arg.Value == "false" ? 1 : -1);
                values.SelectionChanged += (_, _) =>
                {
                    if (values.SelectedIndex >= 0 && node == SelectedNode)
                        ChangeArgument(node, arg.Key, arg.Kind, (string)values.SelectedItem);
                };
            }
            else
            {
                AddTextEditor(arg.Value, text =>
                {
                    if (node == SelectedNode)
                        ChangeArgument(node, arg.Key, arg.Kind, arg.Kind == "number" ? text.Trim() : text);
                });
            }
        }

        if (ProjectFormat.BuiltInFor(node.Type) is { Max: > 0 })
        {
            bool ordered = appearance.Category == NodeCategory.Composite;
            AddInspectorSection(ordered ? "子节点执行顺序" : "子节点");
            if (node.Children.Count == 0)
                Inspector.Children.Add(InspectorText("从输出端口连线以添加子节点。", "Hint", 8));
            else
                AddChildList(tree, node, ordered);
        }

        var actions = new Button
        {
            Content = "节点操作 ▾", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 12, 0, 0),
            ContextMenu = CreateNodeMenu()
        };
        System.Windows.Automation.AutomationProperties.SetName(actions, "节点操作");
        actions.Click += (_, _) => EditorChrome.OpenMenu(actions);
        Inspector.Children.Add(actions);
    }

    private void AddSubtreeControls(TreeDocument tree, GraphNode node)
    {
        AddInspectorSection("目标树");
        var target = project.Trees.Find(candidate => candidate.Id == node.TargetTreeId);
        var targetLabel = InspectorText(target?.Name ?? $"目标树缺失 · {node.TargetTreeId}", "Hint", 8);
        if (target is null) targetLabel.SetResourceReference(TextBlock.ForegroundProperty, "ErrorBrush");
        Inspector.Children.Add(targetLabel);
        var actions = new WrapPanel();
        var open = InspectorButton("打开目标树", () => SwitchTree(target?.Id));
        open.IsEnabled = target is not null && target != tree;
        actions.Children.Add(open);
        actions.Children.Add(InspectorButton("更换目标", () =>
        {
            var selected = Dialogs.ChooseSubtree(this, ProjectFormat.SubtreeTargets(project, tree), node.TargetTreeId, "更换目标树");
            if (selected is not null && selected.Id != node.TargetTreeId)
                Commit(() => node.TargetTreeId = selected.Id, $"已更换目标树为「{selected.Name}」");
        }));
        Inspector.Children.Add(actions);
    }

    private ContextMenu CreateNodeMenu()
    {
        var root = EditorChrome.Item("设为根节点", (_, _) => SetSelectedRoot());
        var disconnect = EditorChrome.Item("断开父节点", (_, _) => DisconnectSelected());
        var delete = EditorChrome.Item(DeleteShortcut, (_, _) => DeleteSelectedNode());
        var menu = new ContextMenu();
        menu.Items.Add(root);
        menu.Items.Add(disconnect);
        menu.Items.Add(delete);
        menu.Opened += (_, _) =>
        {
            if (menu.PlacementTarget is Border { Tag: string nodeId })
                SelectNode(nodeId);
            var selected = SelectedNode;
            var tree = ActiveTree;
            root.IsEnabled = selected is not null && tree is not null && selected.Id != tree.RootId;
            disconnect.IsEnabled = selected is not null && tree is not null && tree.Nodes.Any(parent => parent.Children.Contains(selected.Id));
            delete.IsEnabled = selected is not null;
        };
        return menu;
    }

    private void AddChildList(TreeDocument tree, GraphNode node, bool ordered)
    {
        var list = new ListBox
        {
            Style = (Style)FindResource("OrderList"), MaxHeight = 194, Margin = new Thickness(0, 0, 0, 8)
        };
        for (int i = 0; i < node.Children.Count; i++)
        {
            var id = node.Children[i];
            var target = tree.Nodes.Find(candidate => candidate.Id == id);
            var name = target is not null ? ProjectFormat.NodeName(project, target) : "缺失节点 " + id;
            list.Items.Add(new ListBoxItem
            {
                Content = ordered ? $"{i + 1}. {name}" : name,
                Tag = id
            });
        }
        list.SelectedIndex = highlightedChild is null ? -1 : node.Children.IndexOf(highlightedChild);
        list.MouseDoubleClick += (_, _) =>
        {
            if (tree.Nodes.Find(candidate => candidate.Id == highlightedChild) is { } target)
            {
                SelectNode(target.Id);
                CenterNode(target);
            }
        };
        Inspector.Children.Add(list);
        var actions = new WrapPanel();
        var up = InspectorButton("上移", () => MoveChild(node, -1));
        var down = InspectorButton("下移", () => MoveChild(node, 1));
        var disconnect = InspectorButton("断开", () =>
        {
            if (highlightedChild is not { } id) return;
            Commit(() =>
            {
                node.Children.Remove(id);
                highlightedChild = null;
            }, "已断开连线");
        });
        if (ordered)
        {
            actions.Children.Add(up);
            actions.Children.Add(down);
        }
        actions.Children.Add(disconnect);
        Inspector.Children.Add(actions);
        list.SelectionChanged += (_, _) =>
        {
            highlightedChild = (list.SelectedItem as ListBoxItem)?.Tag as string;
            UpdateCommands();
            UpdateNodeSelection();
        };
        UpdateCommands();

        void UpdateCommands()
        {
            var index = list.SelectedIndex;
            up.IsEnabled = index > 0;
            down.IsEnabled = index >= 0 && index < list.Items.Count - 1;
            disconnect.IsEnabled = index >= 0;
        }
    }

    private void MoveChild(GraphNode parent, int amount)
    {
        if (highlightedChild is null) return;
        int current = parent.Children.IndexOf(highlightedChild);
        int next = current + amount;
        if (current < 0 || next < 0 || next >= parent.Children.Count) return;
        Commit(() => (parent.Children[next], parent.Children[current]) = (parent.Children[current], parent.Children[next]),
            "已更新子节点执行顺序");
    }

    private TextBlock InspectorText(string value, string style, int bottom = 0) => new()
    {
        Text = value,
        Style = (Style)FindResource(style),
        Margin = new Thickness(0, 0, 0, bottom),
        TextWrapping = TextWrapping.Wrap
    };

    private void AddInspectorSection(string caption)
    {
        var divider = new Border { Height = 1, Margin = new Thickness(0, 8, 0, 13) };
        divider.SetResourceReference(Border.BackgroundProperty, "BorderBrush");
        Inspector.Children.Add(divider);
        Inspector.Children.Add(InspectorText(caption, "Section", 8));
    }

    private static Button InspectorButton(string caption, Action action)
    {
        var button = new Button { Content = caption, Margin = new Thickness(0, 0, 5, 6), Padding = new Thickness(8, 5, 8, 5) };
        button.Click += (_, _) => action();
        return button;
    }

    private TextBox AddTextEditor(string value, Action<string> apply)
    {
        var control = new TextBox { Text = value, Margin = new Thickness(0, 0, 0, 9) };
        var previous = value;
        control.LostKeyboardFocus += (_, _) =>
        {
            if (control.Text == previous) return;
            previous = control.Text;
            apply(previous);
        };
        control.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            Viewport.Focus();
            e.Handled = true;
        };
        Inspector.Children.Add(control);
        return control;
    }

    private ComboBox AddChoices(IEnumerable<string> choices, int selected)
    {
        var control = new ComboBox { ItemsSource = choices, SelectedIndex = selected, Margin = new Thickness(0, 0, 0, 6) };
        Inspector.Children.Add(control);
        return control;
    }

    private void AddComparisonOperator(GraphNode node, string valueKind)
    {
        const string caption = "比较运算符";
        Inspector.Children.Add(InspectorText(caption, "Hint", 4));
        var operators = ProjectFormat.ComparisonOperators(valueKind);
        var picker = AddChoices(operators, Array.IndexOf(operators, ProjectFormat.ComparisonOperator(node)));
        AutomationProperties.SetName(picker, caption);
        picker.SelectionChanged += (_, _) =>
        {
            if (node != SelectedNode || picker.SelectedItem is not string operation) return;
            if (Commit(() =>
            {
                node.Args.RemoveAll(arg => arg.Key == ProjectFormat.ComparisonOperatorKey);
                if (operation != ProjectFormat.DefaultComparisonOperator)
                    node.Args.Add(new NodeArg(ProjectFormat.ComparisonOperatorKey, "string", operation));
            }, "已更新比较运算符", false))
                RefreshNodeContent(node);
        };
    }

    private void ChangeArgument(GraphNode node, string key, string kind, string text)
    {
        var index = node.Args.FindIndex(item => item.Key == key);
        if (index < 0) return;
        var current = node.Args[index];
        if (current.Kind == kind && current.Value == text) return;
        if (Commit(() =>
        {
            node.Args[index] = new NodeArg(key, kind, text);
            if (node.Type == ProjectFormat.BlackboardComparison && key == "value" && current.Kind != kind &&
                !ProjectFormat.ComparisonOperators(kind).Contains(ProjectFormat.ComparisonOperator(node)))
                node.Args.RemoveAll(arg => arg.Key == ProjectFormat.ComparisonOperatorKey);
        }, "已更新节点参数", false))
            RefreshNodeContent(node);
    }

    private void SetSelectedRoot()
    {
        if (ActiveTree is not { } tree || SelectedNode is not { } node || tree.RootId == node.Id) return;
        StopConnection();
        Commit(() =>
        {
            foreach (var parent in tree.Nodes) parent.Children.RemoveAll(id => id == node.Id);
            tree.RootId = node.Id;
        }, "已设置根节点");
    }

    private void DisconnectSelected()
    {
        if (ActiveTree is not { } tree || SelectedNode is not { } node) return;
        StopConnection();
        Commit(() =>
        {
            foreach (var parent in tree.Nodes) parent.Children.RemoveAll(id => id == node.Id);
        }, "已断开父节点");
    }

    private void DeleteSelectedNode()
    {
        if (ActiveTree is not { } tree || SelectedNode is not { } node) return;
        StopConnection();
        Commit(() =>
        {
            tree.Nodes.Remove(node);
            foreach (var parent in tree.Nodes) parent.Children.RemoveAll(id => id == node.Id);
            if (tree.RootId == node.Id) tree.RootId = null;
            activeNodeId = null;
            highlightedChild = null;
        }, "已删除节点");
    }
}
