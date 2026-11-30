using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;

namespace ArtFont;

internal static class DialogStyle
{
    public static void Apply(Window window)
    {
        window.SetResourceReference(Control.BackgroundProperty, "BackgroundBrush");
        window.SetResourceReference(Control.ForegroundProperty, "TextBrush");
        window.FontFamily = new FontFamily("Microsoft YaHei UI, Segoe UI");
        window.FontSize = 13;
        window.UseLayoutRounding = true;
        window.SnapsToDevicePixels = true;
        window.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        window.ShowInTaskbar = false;
        window.Icon = window.Owner?.Icon;
        AttachCompositionBackground(window);
    }

    public static void AttachCompositionBackground(Window window)
    {
        var background = DependencyPropertyDescriptor.FromProperty(Control.BackgroundProperty, typeof(Window));
        background.AddValueChanged(window, SetColor);
        window.SourceInitialized += SetColor;
        window.StateChanged += SetColor;
        window.DpiChanged += (_, _) => SetColor(null, EventArgs.Empty);
        window.Closed += (_, _) => background.RemoveValueChanged(window, SetColor);

        void SetColor(object? sender, EventArgs args)
        {
            var handle = new WindowInteropHelper(window).Handle;
            if (handle != IntPtr.Zero && HwndSource.FromHwnd(handle)?.CompositionTarget is { } target &&
                window.Background is SolidColorBrush brush)
                target.BackgroundColor = brush.Color;
        }
    }

    public static Button Button(string content, RoutedEventHandler? click = null, bool primary = false)
    {
        var button = new Button { Content = content, Margin = new Thickness(0, 0, 8, 0) };
        if (primary)
            button.SetResourceReference(FrameworkElement.StyleProperty, "Primary");
        if (click is not null)
            button.Click += click;
        return button;
    }
}
