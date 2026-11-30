using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace ArtFont;

internal sealed class StyleInspector : StackPanel
{
    private readonly bool _forGlyph;
    private readonly ComboBox? _styleMode;
    private readonly List<Action> _loaders = [];
    private readonly List<TextBox> _parameters = [];
    private readonly List<ComboBox> _choices = [];
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(300) };
    private Action? _pending;
    private FontEffects _effects = FontEffects.Empty;
    private FontEffects _parent = FontEffects.Empty;
    private Guid? _owner;
    private bool _custom;
    private bool _loading;
    private bool CanEdit => _owner is not null && (!_forGlyph || _custom);

    public event Action<FontEffects?, bool>? Edited;

    public StyleInspector(bool forGlyph)
    {
        _forGlyph = forGlyph;
        var title = new TextBlock { Text = "样式", Margin = new Thickness(0, 0, 0, 8) };
        title.SetResourceReference(StyleProperty, "SectionLabel");
        Children.Add(title);
        if (forGlyph)
        {
            _styleMode = new ComboBox
            {
                ItemsSource = new[] { "继承字体", "自定义" },
                Margin = new Thickness(0, 0, 0, 12)
            };
            AutomationProperties.SetName(_styleMode, "样式模式");
            _styleMode.SelectionChanged += (_, _) =>
            {
                if (_loading || _owner is null || _styleMode.SelectedIndex < 0)
                    return;
                var custom = _styleMode.SelectedIndex == 1;
                CommitPending();
                var effects = custom && _effects == FontEffects.Empty ? FontEffects.Defaults.Resolve(_parent) : _effects;
                Apply(effects, custom);
                RefreshControls();
            };
            Children.Add(_styleMode);
        }
        _timer.Tick += (_, _) => CommitPending();
        Unloaded += (_, _) => CancelPending();

        BuildGradient();
        Add("加粗", new BoldEffect(), effect => effect.Bold, (all, effect) => all with { Bold = effect },
            effect => effect.Enabled, (effect, on) => effect with { Enabled = on },
            panel =>
            {
                var width = Input(panel, "加粗像素");
                width.ToolTip = "沿字形轮廓向上下左右各扩展的像素数";
                return (effect => Set(width, effect.Width), effect => effect with { Width = Integer(width, 1, 16) });
            });
        Add("斜体", new ItalicEffect(), effect => effect.Italic, (all, effect) => all with { Italic = effect },
            effect => effect.Enabled, (effect, on) => effect with { Enabled = on },
            panel =>
            {
                var angle = Input(panel, "倾斜角度");
                return (effect => Set(angle, effect.Angle), effect => effect with { Angle = Integer(angle, -45, 45) });
            });
        Add("描边", new OutlineEffect(), effect => effect.Outline, (all, effect) => all with { Outline = effect },
            effect => effect.Enabled, (effect, on) => effect with { Enabled = on },
            panel =>
            {
                var color = Input(panel, "描边颜色", color: true, alpha: true);
                var width = Input(panel, "描边宽度");
                return (effect => { SetColor(color, effect.Color, alpha: true); Set(width, effect.Width); },
                    effect => effect with { Color = ReadColor(color, alpha: true), Width = Integer(width, 1, 16) });
            });
        Add("阴影", new ShadowEffect(), effect => effect.Shadow, (all, effect) => all with { Shadow = effect },
            effect => effect.Enabled, (effect, on) => effect with { Enabled = on },
            panel =>
            {
                var color = Input(panel, "阴影颜色", color: true, alpha: true);
                var x = Input(panel, "阴影 X");
                var y = Input(panel, "阴影 Y");
                var blur = Input(panel, "模糊半径");
                return (effect => { SetColor(color, effect.Color, alpha: true); Set(x, effect.X); Set(y, effect.Y); Set(blur, effect.Blur); },
                    effect => effect with { Color = ReadColor(color, alpha: true), X = Integer(x, -64, 64),
                        Y = Integer(y, -64, 64), Blur = Integer(blur, 0, 24) });
            });
    }

    private void BuildGradient()
    {
        Add("渐变", new GradientEffect(), effect => effect.Gradient, (all, effect) => all with { Gradient = effect },
            effect => effect.Enabled, (effect, on) => effect with { Enabled = on },
            panel =>
            {
                var start = Input(panel, "起始颜色", color: true);
                var end = Input(panel, "结束颜色", color: true);
                var angle = Input(panel, "渐变角度");
                angle.ToolTip = "0° 从左到右，90° 从上到下";
                var mode = Choice(panel, "着色方式", "覆盖", "叠加");
                var strength = Input(panel, "叠加强度 %");
                mode.SelectionChanged += (_, _) => strength.IsEnabled = _custom || mode.SelectedIndex == 1;
                return (effect =>
                    {
                        SetColor(start, effect.Start);
                        SetColor(end, effect.End);
                        Set(angle, effect.Angle);
                        mode.SelectedIndex = (int)effect.Mode;
                        strength.IsEnabled = _custom || effect.Mode == GradientMode.Blend;
                        Set(strength, effect.Strength);
                    },
                    effect => effect with { Start = ReadColor(start), End = ReadColor(end), Angle = Integer(angle, 0, 359),
                        Mode = (GradientMode)mode.SelectedIndex, Strength = Integer(strength, 0, 100) });
            });
    }

    public void Load(Guid? owner, FontEffects? effects, FontEffects? inherited = null, bool custom = false)
    {
        effects ??= FontEffects.Empty;
        inherited ??= FontEffects.Empty;
        if (_owner == owner && _effects == effects && _parent == inherited && _custom == custom)
            return;
        CancelPending();
        _owner = owner;
        _effects = effects;
        _parent = inherited;
        _custom = custom;
        RefreshControls();
    }

    private void RefreshControls()
    {
        _loading = true;
        try
        {
            if (_styleMode is not null)
                _styleMode.SelectedIndex = _custom ? 1 : 0;
            foreach (var input in _parameters)
                input.IsReadOnly = !CanEdit;
            foreach (var choice in _choices)
                choice.IsEnabled = CanEdit;
            foreach (var load in _loaders)
                load();
        }
        finally { _loading = false; }
    }

    public void CommitPending()
    {
        var pending = _pending;
        CancelPending();
        pending?.Invoke();
    }

    private void CancelPending()
    {
        _timer.Stop();
        _pending = null;
    }

    private void Apply(FontEffects effects, bool custom)
    {
        if (effects == _effects && custom == _custom)
            return;
        _effects = effects;
        _custom = custom;
        Edited?.Invoke(effects == FontEffects.Empty ? null : effects, custom);
    }

    private void Add<T>(string name, T defaults, Func<FontEffects, T?> get, Func<FontEffects, T?, FontEffects> set,
        Func<T, bool> enabled, Func<T, bool, T> withEnabled,
        Func<StackPanel, (Action<T> Show, Func<T, T> Read)> build) where T : class
    {
        var outer = new StackPanel { Margin = new Thickness(0, 0, 0, 6) };
        var header = new DockPanel();
        var label = Label(name);
        DockPanel.SetDock(label, Dock.Left);
        header.Children.Add(label);
        var mode = new ComboBox { Margin = new Thickness(4, 0, 0, 0) };
        AutomationProperties.SetName(mode, name + (_forGlyph ? "开关" : "模式"));
        mode.Items.Add("关闭");
        mode.Items.Add("开启");
        header.Children.Add(mode);
        outer.Children.Add(header);

        var panel = new StackPanel { Margin = new Thickness(0, 6, 0, 2), Visibility = Visibility.Collapsed };
        var (show, read) = build(panel);
        var error = new TextBlock { TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed, Margin = new Thickness(0, 0, 0, 4) };
        error.SetResourceReference(TextBlock.ForegroundProperty, "ErrorBrush");
        AutomationProperties.SetLiveSetting(error, AutomationLiveSetting.Polite);
        panel.Children.Add(error);
        outer.Children.Add(panel);
        Children.Add(outer);

        var updating = false;
        Action edit = () =>
        {
            if (_loading || updating || !CanEdit || (!_forGlyph && mode.SelectedIndex != 1))
                return;
            try
            {
                Apply(set(_effects, read(get(_effects) ?? defaults)), _custom);
                ClearError();
            }
            catch (InvalidDataException exception)
            {
                error.Text = exception.Message;
                error.Visibility = Visibility.Visible;
            }
        };

        mode.SelectionChanged += (_, _) =>
        {
            if (_loading || updating || !CanEdit || mode.SelectedIndex < 0)
                return;
            if (!_forGlyph && _pending == edit)
                CancelPending();
            else
                CommitPending();
            var setting = withEnabled(get(_effects) ?? defaults, mode.SelectedIndex == 1);
            Apply(set(_effects, setting), _custom);
            updating = true;
            try { Show(); }
            finally { updating = false; }
        };
        panel.AddHandler(TextBox.TextChangedEvent, new TextChangedEventHandler((_, _) =>
        {
            if (_loading || updating || !CanEdit)
                return;
            if (_pending is not null && _pending != edit)
                CommitPending();
            _pending = edit;
            _timer.Stop();
            _timer.Start();
        }));
        panel.AddHandler(ComboBox.SelectionChangedEvent, new SelectionChangedEventHandler((_, _) => edit()));
        panel.LostKeyboardFocus += (_, e) =>
        {
            if (e.OldFocus is TextBox && _pending == edit)
                CommitPending();
        };
        panel.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && e.OriginalSource is TextBox)
            {
                if (_pending == edit)
                    CommitPending();
                else
                    edit();
                e.Handled = true;
            }
        };
        _loaders.Add(Show);

        void Show()
        {
            var shown = get(_forGlyph && !_custom ? _parent : _effects) ?? defaults;
            mode.IsEnabled = CanEdit;
            mode.SelectedIndex = enabled(shown) ? 1 : 0;
            panel.Visibility = _custom || enabled(shown) ? Visibility.Visible : Visibility.Collapsed;
            show(shown);
            ClearError();
        }

        void ClearError()
        {
            error.Text = "";
            error.Visibility = Visibility.Collapsed;
        }
    }

    private static TextBlock Label(string title) => new() { Text = title, Width = 76 };

    private static DockPanel Field(StackPanel panel, string name)
    {
        var row = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
        var label = Label(name);
        label.SetResourceReference(StyleProperty, "Caption");
        DockPanel.SetDock(label, Dock.Left);
        row.Children.Add(label);
        panel.Children.Add(row);
        return row;
    }

    private TextBox Input(StackPanel panel, string name, bool color = false, bool alpha = false)
    {
        var row = Field(panel, name);
        var box = new TextBox { MaxLength = color ? 9 : 4, Padding = new Thickness(5, 4, 5, 4) };
        AutomationProperties.SetName(box, name);
        _parameters.Add(box);
        if (color)
        {
            box.ToolTip = alpha ? "例如 #FF000000，前两位为透明度" : "例如 #FFFFFF";
            var swatch = new Border { Width = 16, Height = 16, CornerRadius = new CornerRadius(3), Margin = new Thickness(4, 0, 0, 0) };
            swatch.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
            swatch.BorderThickness = new Thickness(1);
            DockPanel.SetDock(swatch, Dock.Right);
            row.Children.Add(swatch);
            box.TextChanged += (_, _) =>
            {
                if (TryColor(box.Text, alpha, out var value))
                    swatch.Background = new SolidColorBrush(Color.FromArgb((byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value));
            };
        }
        row.Children.Add(box);
        return box;
    }

    private ComboBox Choice(StackPanel panel, string name, params string[] values)
    {
        var box = new ComboBox { ItemsSource = values };
        AutomationProperties.SetName(box, name);
        _choices.Add(box);
        Field(panel, name).Children.Add(box);
        return box;
    }

    private static void Set(TextBox box, int value) => SetText(box, value.ToString(CultureInfo.InvariantCulture));
    private static void SetColor(TextBox box, uint color, bool alpha = false) =>
        SetText(box, "#" + (alpha ? color.ToString("X8") : (color & 0xffffff).ToString("X6")));

    private static void SetText(TextBox box, string value)
    {
        if (box.Text != value)
            box.Text = value;
    }

    private static int Integer(TextBox field, int min, int max)
    {
        if (int.TryParse(field.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) && value >= min && value <= max)
            return value;
        throw new InvalidDataException($"「{AutomationProperties.GetName(field)}」请输入 {min} 到 {max} 的整数。");
    }

    private static uint ReadColor(TextBox field, bool alpha = false)
    {
        if (TryColor(field.Text, alpha, out var value))
            return value;
        throw new InvalidDataException(alpha ? "请输入 #RRGGBB 或 #AARRGGBB 颜色。" : "请输入 #RRGGBB 颜色。");
    }

    private static bool TryColor(string text, bool alpha, out uint value)
    {
        value = 0;
        var hex = text.Trim().TrimStart('#');
        if ((hex.Length != 6 && !(alpha && hex.Length == 8)) ||
            !uint.TryParse(hex, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out value))
            return false;
        if (hex.Length == 6)
            value |= 0xff000000;
        return true;
    }
}
