using System.Windows;
using System.Windows.Controls;

namespace ArtFont;

internal sealed class NoticeWindow : Window
{
    public static bool? Ask(Window owner, string title, string message, string confirm,
        string? reject = null, bool confirmByDefault = true)
    {
        var window = new NoticeWindow(owner, title, message);
        var actions = window._actions;
        bool? result = null;
        var cancel = DialogStyle.Button("取消");
        cancel.IsCancel = true;
        cancel.IsDefault = !confirmByDefault;
        actions.Children.Add(cancel);

        if (reject is not null)
            actions.Children.Add(DialogStyle.Button(reject, (_, _) =>
            {
                result = false;
                window.Close();
            }));

        var accept = DialogStyle.Button(confirm, (_, _) =>
        {
            result = true;
            window.Close();
        }, true);
        accept.IsDefault = confirmByDefault;
        actions.Children.Add(accept);
        window.ShowDialog();
        return result;
    }

    public static void Warn(Window owner, string title, string message) => ShowMessage(owner, title, message, warn: true);

    public static void Info(Window owner, string title, string message) => ShowMessage(owner, title, message, warn: false);

    private static void ShowMessage(Window owner, string title, string message, bool warn)
    {
        var window = new NoticeWindow(owner, title, message);
        if (warn)
            window._message.SetResourceReference(TextBlock.ForegroundProperty, "ErrorBrush");
        var close = DialogStyle.Button("确定", primary: true);
        close.IsDefault = true;
        close.IsCancel = true;
        window._actions.Children.Add(close);
        window.ShowDialog();
    }

    private readonly TextBlock _message;
    private readonly StackPanel _actions;

    private NoticeWindow(Window owner, string title, string message)
    {
        Owner = owner;
        Title = title;
        Width = 460;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        DialogStyle.Apply(this);

        var content = new StackPanel();
        var frame = new Border { Child = content, Margin = new Thickness(16), Padding = new Thickness(16) };
        frame.SetResourceReference(StyleProperty, "Surface");
        Content = frame;

        _message = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap };
        var scroll = new ScrollViewer
        {
            Content = _message, MaxHeight = Math.Min(320, SystemParameters.WorkArea.Height / 2),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        content.Children.Add(scroll);
        _actions = new StackPanel
        {
            Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 16, 0, 0)
        };
        content.Children.Add(_actions);
    }
}
