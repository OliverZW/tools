using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shell;

namespace ArtFont;

internal sealed record Shortcut(string Label, string Keys, string? Hint = null);

internal sealed class EditorChrome(Window owner, string name, string[] steps, Shortcut[] file, Shortcut[] editing, Shortcut[] canvas)
{
    internal static readonly Shortcut New = new("新建工程", "Ctrl+N");
    private static readonly Shortcut FileMenu = new("打开文件菜单", "Alt+F");
    internal static readonly Shortcut Open = new("打开工程…", "Ctrl+O");
    internal static readonly Shortcut Save = new("保存工程", "Ctrl+S");
    internal static readonly Shortcut SaveAs = new("另存为…", "Ctrl+Shift+S");
    internal static readonly Shortcut Export = new("导出", "Ctrl+E");
    internal static readonly Shortcut Fit = new("适应画布", "F", "画布获得焦点时");
    internal static readonly Shortcut Help = new("帮助", "F1");
    internal static readonly Shortcut Undo = new("撤销", "Ctrl+Z", "编辑文本时使用文本框的撤销");
    internal static readonly Shortcut Redo = new("重做", "Ctrl+Y", "编辑文本时使用文本框的重做");
    private static readonly (RoutedUICommand Command, Shortcut Shortcut)[] TextCommands =
    [
        (ApplicationCommands.Cut, new("剪切", "Ctrl+X", "文本框")),
        (ApplicationCommands.Copy, new("复制", "Ctrl+C", "文本框")),
        (ApplicationCommands.Paste, new("粘贴", "Ctrl+V", "文本框")),
        (ApplicationCommands.SelectAll, new("全选", "Ctrl+A", "文本框"))
    ];
    private static readonly string[] HelpSections = ["快捷键", "快速上手", "关于"];

    private (Window Window, ListBox Navigation)? _helpWindow;

    public static void AttachTitleBar(Window window)
    {
        DialogStyle.AttachCompositionBackground(window);
        window.CommandBindings.Add(new CommandBinding(SystemCommands.MinimizeWindowCommand, (_, _) => SystemCommands.MinimizeWindow(window)));
        window.CommandBindings.Add(new CommandBinding(SystemCommands.MaximizeWindowCommand, (_, _) => SystemCommands.MaximizeWindow(window)));
        window.CommandBindings.Add(new CommandBinding(SystemCommands.RestoreWindowCommand, (_, _) => SystemCommands.RestoreWindow(window)));
        window.CommandBindings.Add(new CommandBinding(SystemCommands.CloseWindowCommand, (_, _) => SystemCommands.CloseWindow(window)));
        CommandManager.InvalidateRequerySuggested();

        var chrome = WindowChrome.GetWindowChrome(window);
        var captionHeight = chrome.CaptionHeight;
        var content = (FrameworkElement)window.Content;
        window.StateChanged += (_, _) => UpdateWindowInsets(VisualTreeHelper.GetDpi(window));
        window.DpiChanged += (_, e) => UpdateWindowInsets(e.NewDpi);

        void UpdateWindowInsets(DpiScale dpi)
        {
            // Windows retains its invisible sizing border in the maximized client area.
            var inset = window.WindowState == WindowState.Maximized ? GetSizingBorder(dpi) : default;
            content.Margin = inset;
            chrome.CaptionHeight = captionHeight + inset.Top;
        }
    }

    private static Thickness GetSizingBorder(DpiScale dpi)
    {
        const int sizeFrameWidth = 32;
        const int sizeFrameHeight = 33;
        const int paddedBorder = 92;
        var windowDpi = (uint)Math.Round(dpi.PixelsPerInchX);
        var padding = GetSystemMetricsForDpi(paddedBorder, windowDpi);
        var horizontal = (GetSystemMetricsForDpi(sizeFrameWidth, windowDpi) + padding) / dpi.DpiScaleX;
        var vertical = (GetSystemMetricsForDpi(sizeFrameHeight, windowDpi) + padding) / dpi.DpiScaleY;
        return new Thickness(horizontal, vertical, horizontal, vertical);
    }

    [DllImport("user32.dll")]
    private static extern int GetSystemMetricsForDpi(int index, uint dpi);

    public static string Version
    {
        get
        {
            var assembly = typeof(EditorChrome).Assembly;
            return assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0]
                ?? assembly.GetName().Version?.ToString(3) ?? "—";
        }
    }

    public static MenuItem Item(Shortcut shortcut, RoutedEventHandler click, Geometry? icon = null)
    {
        var item = Item(shortcut.Label, click, shortcut.Keys);
        if (icon is not null)
        {
            var shape = new System.Windows.Shapes.Path { Data = icon, Width = 14, Height = 14, Stretch = Stretch.Uniform, StrokeThickness = 1.4 };
            shape.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "MutedTextBrush");
            item.Icon = shape;
        }
        return item;
    }

    public static MenuItem Item(string label, RoutedEventHandler click, string? keys = null)
    {
        var item = new MenuItem { Header = label, InputGestureText = keys ?? "" };
        item.Click += click;
        return item;
    }

    public static void AttachFileMenu(MenuItem menu, RoutedEventHandler create, RoutedEventHandler open,
        RoutedEventHandler save, RoutedEventHandler saveAs)
    {
        menu.ToolTip = FileMenu.Keys;
        menu.Items.Add(Item(New, create));
        menu.Items.Add(Item(Open, open));
        menu.Items.Add(Item(Save, save));
        menu.Items.Add(Item(SaveAs, saveAs));
    }

    public static void AttachEditMenu(MenuItem menu, params MenuItem[] history)
    {
        foreach (var item in history)
            menu.Items.Add(item);
        foreach (var (command, shortcut) in TextCommands)
            menu.Items.Add(new MenuItem { Header = shortcut.Label, InputGestureText = shortcut.Keys, Command = command });
    }

    public void AttachHelpMenu(MenuItem menu)
    {
        menu.Items.Add(Item(Help with { Label = HelpSections[0] }, (_, _) => ShowHelp()));
        menu.Items.Add(Item(HelpSections[1], (_, _) => ShowHelp(1)));
        menu.Items.Add(Item(HelpSections[2], (_, _) => ShowHelp(2)));
    }

    public static void AttachMenu(Button button, params MenuItem[] items)
    {
        var menu = new ContextMenu { Placement = PlacementMode.Bottom, PlacementTarget = button };
        foreach (var item in items)
            menu.Items.Add(item);
        button.ContextMenu = menu;
        button.Click += (_, _) => OpenMenu(button);
    }

    public static void OpenMenu(Button button)
    {
        if (!button.IsEnabled || button.ContextMenu is not { } menu)
            return;
        menu.Placement = PlacementMode.Bottom;
        menu.PlacementTarget = button;
        menu.IsOpen = true;
        var first = menu.Items.OfType<MenuItem>().FirstOrDefault(item => item.IsEnabled);
        first?.Focus();
    }

    public bool HandleGlobalKey(KeyEventArgs e, MenuItem fileMenu)
    {
        if (e.Key == Key.F1 && Keyboard.Modifiers == ModifierKeys.None)
            ShowHelp();
        else if (e.Key == Key.System && e.SystemKey == Key.F && Keyboard.Modifiers == ModifierKeys.Alt && fileMenu.IsEnabled)
        {
            fileMenu.Focus();
            fileMenu.IsSubmenuOpen = true;
            fileMenu.Items.OfType<MenuItem>().FirstOrDefault(item => item.IsEnabled)?.Focus();
        }
        else
            return false;
        e.Handled = true;
        return true;
    }

    public static bool KeyOriginatesIn(KeyEventArgs e, Visual region) =>
        e.OriginalSource is Visual source && (source == region || source.IsDescendantOf(region));

    private void ShowHelp(int section = 0)
    {
        if (_helpWindow is { } help)
        {
            help.Navigation.SelectedIndex = section;
            if (help.Window.WindowState == WindowState.Minimized)
                help.Window.WindowState = WindowState.Normal;
            help.Window.Activate();
            help.Navigation.Focus();
            return;
        }

        var window = new Window
        {
            Owner = owner, Title = "帮助", Icon = owner.Icon, ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, Width = 610, Height = 490,
            MinWidth = 420, MinHeight = 335, FontFamily = owner.FontFamily, FontSize = 13,
            UseLayoutRounding = true, SnapsToDevicePixels = true
        };
        window.SetResourceReference(Control.ForegroundProperty, "TextBrush");
        window.SetResourceReference(Control.BackgroundProperty, "BackgroundBrush");
        DialogStyle.AttachCompositionBackground(window);
        var shell = new Grid();
        shell.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(104) });
        shell.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var navigation = new ListBox { ItemsSource = HelpSections, Margin = new Thickness(0, 0, 12, 0) };
        System.Windows.Automation.AutomationProperties.SetName(navigation, "帮助章节");
        shell.Children.Add(navigation);
        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var content = new Border { Child = scroll, CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1), Padding = new Thickness(16) };
        content.SetResourceReference(Border.BackgroundProperty, "PanelBrush");
        content.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        Grid.SetColumn(content, 1);
        shell.Children.Add(content);
        navigation.SelectionChanged += (_, _) =>
        {
            scroll.Content = navigation.SelectedIndex switch { 1 => QuickStart(), 2 => About(), _ => Shortcuts() };
            scroll.ScrollToTop();
        };
        navigation.SelectedIndex = section;
        var frame = new Border { Child = shell, Padding = new Thickness(16) };
        frame.SetResourceReference(Border.BackgroundProperty, "BackgroundBrush");
        window.Content = frame;
        _helpWindow = (window, navigation);
        window.Closed += (_, _) => _helpWindow = null;
        window.Loaded += (_, _) => navigation.Focus();
        window.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && Keyboard.Modifiers == ModifierKeys.None)
            {
                e.Handled = true;
                window.Close();
            }
        };
        window.Show();
    }

    private StackPanel Shortcuts()
    {
        var panel = new StackPanel();
        AddGroup("文件", [FileMenu, New, Open, Save, SaveAs, .. file]);
        AddGroup("编辑", [.. editing, .. TextCommands.Select(command => command.Shortcut), Help]);
        AddGroup("画布", [Fit, .. canvas]);
        return panel;

        void AddGroup(string title, Shortcut[] items)
        {
            panel.Children.Add(Heading(title));
            foreach (var item in items)
            {
                var row = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
                var keys = new TextBlock { Text = item.Keys, TextWrapping = TextWrapping.Wrap, FontWeight = FontWeights.SemiBold, Width = 115 };
                keys.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
                DockPanel.SetDock(keys, Dock.Right);
                row.Children.Add(keys);
                var caption = new StackPanel { Margin = new Thickness(0, 0, 12, 0) };
                caption.Children.Add(new TextBlock { Text = item.Label, TextWrapping = TextWrapping.Wrap });
                if (item.Hint is { } hint)
                {
                    var note = new TextBlock { Text = hint, TextWrapping = TextWrapping.Wrap, FontSize = 12 };
                    note.SetResourceReference(TextBlock.ForegroundProperty, "MutedTextBrush");
                    caption.Children.Add(note);
                }
                row.Children.Add(caption);
                panel.Children.Add(row);
            }
        }
    }

    private StackPanel QuickStart()
    {
        var panel = new StackPanel();
        panel.Children.Add(Heading("快速上手"));
        for (var index = 0; index < steps.Length; index++)
            panel.Children.Add(new TextBlock { Text = $"{index + 1}. {steps[index]}", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12) });
        return panel;
    }

    private StackPanel About()
    {
        var panel = new StackPanel { HorizontalAlignment = HorizontalAlignment.Left };
        var icon = owner.Icon is BitmapFrame { Decoder: { } decoder }
            ? decoder.Frames.OrderByDescending(frame => frame.PixelWidth).FirstOrDefault() ?? owner.Icon
            : owner.Icon;
        panel.Children.Add(new Image { Source = icon, Width = 48, Height = 48, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 12) });
        panel.Children.Add(Heading(name));
        panel.Children.Add(new TextBlock { Text = $"版本 {Version}" });
        return panel;
    }

    private static TextBlock Heading(string text) =>
        new() { Text = text, FontWeight = FontWeights.SemiBold, FontSize = 16, Margin = new Thickness(0, 0, 0, 8) };
}
