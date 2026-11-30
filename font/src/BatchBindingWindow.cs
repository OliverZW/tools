using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace ArtFont;

internal sealed class BatchBindingWindow : Window
{
    private readonly Glyph[] _all;
    private readonly Glyph[] _unassigned;
    private readonly CheckBox _unassignedOnly;
    private readonly TextBlock _instructions;
    private readonly TextBox _characters;
    private readonly TextBlock _feedback;
    private readonly Button _apply;

    public Glyph[] Result { get; private set; } = [];
    private Glyph[] Targets => _unassignedOnly.IsChecked == true ? _unassigned : _all;

    public BatchBindingWindow(MainWindow owner, Glyph[] glyphs)
    {
        _all = glyphs.Where(glyph => !glyph.IsSpace).ToArray();
        _unassigned = _all.Where(glyph => glyph.Character is null).ToArray();
        Owner = owner;
        Title = "批量绑字";
        Width = 450;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        DialogStyle.Apply(this);

        _unassignedOnly = new CheckBox
        {
            Content = "仅绑定未分配的字形", IsChecked = _unassigned.Length > 0 && _unassigned.Length < _all.Length,
            IsEnabled = _unassigned.Length > 0 && _unassigned.Length < _all.Length,
            Margin = new Thickness(0, 12, 0, 12),
        };
        _instructions = new TextBlock
        {
            Text = "按列表顺序输入字符。输入几个就绑定前几个符合条件的字形，空格字形会跳过。",
            TextWrapping = TextWrapping.Wrap,
            LineHeight = 20,
        };
        _characters = new TextBox
        {
            Height = 84, VerticalContentAlignment = VerticalAlignment.Top,
            TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxLength = _all.Length * 2,
        };
        System.Windows.Automation.AutomationProperties.SetName(_characters, "批量绑定字符");
        _feedback = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 16),
        };
        _apply = DialogStyle.Button("应用绑定", primary: true);
        _apply.IsDefault = true;
        _apply.Margin = new Thickness(0);
        var cancel = DialogStyle.Button("取消");
        cancel.IsCancel = true;
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        actions.Children.Add(cancel);
        actions.Children.Add(_apply);
        var layout = new StackPanel();
        layout.Children.Add(_instructions);
        layout.Children.Add(_unassignedOnly);
        layout.Children.Add(_characters);
        layout.Children.Add(_feedback);
        layout.Children.Add(actions);
        var card = new Border { Child = layout, Padding = new Thickness(16) };
        card.SetResourceReference(StyleProperty, "Surface");
        var shell = new Border { Child = card, Padding = new Thickness(16) };
        shell.SetResourceReference(Border.BackgroundProperty, "BackgroundBrush");
        Content = shell;

        _unassignedOnly.Checked += (_, _) => Refresh();
        _unassignedOnly.Unchecked += (_, _) => Refresh();
        _characters.TextChanged += (_, _) => Refresh();
        _apply.Click += (_, _) =>
        {
            if (Refresh())
                DialogResult = true;
        };
        Loaded += (_, _) => _characters.Focus();
        Refresh();
    }

    private bool Refresh()
    {
        var targets = Targets;
        var text = _characters.Text;
        var count = $"已输入 {text.Length} 个字符 · 可绑定 {targets.Length} 个字形";
        _feedback.Text = count;
        _feedback.SetResourceReference(TextBlock.ForegroundProperty, "MutedTextBrush");
        Result = [];
        _apply.IsEnabled = false;
        if (text.Length == 0)
            return false;
        try
        {
            Result = GlyphOperations.BindPrefix(_all, targets, text);
            _apply.IsEnabled = true;
            return true;
        }
        catch (InvalidDataException exception)
        {
            _feedback.Text = count + "\n" + exception.Message;
            _feedback.SetResourceReference(TextBlock.ForegroundProperty, "WarningBrush");
            _apply.IsEnabled = false;
            return false;
        }
    }
}
