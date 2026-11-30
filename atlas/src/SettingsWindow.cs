using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace AtlasEditor;

internal sealed class SettingsWindow : Window
{
    public SettingsWindow(Window owner, Appearance appearance)
    {
        Owner = owner;
        Title = "设置";
        Width = 380;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        DialogStyle.Apply(this);

        var content = new StackPanel();
        var frame = new Border { Child = content, Padding = new Thickness(16) };
        frame.SetResourceReference(StyleProperty, "Surface");
        var shell = new Border { Child = frame, Padding = new Thickness(16) };
        shell.SetResourceReference(Border.BackgroundProperty, "BackgroundBrush");
        Content = shell;

        var label = new TextBlock { Text = "外观" };
        label.SetResourceReference(StyleProperty, "SectionLabel");
        content.Children.Add(label);

        var themes = new ComboBox();
        AutomationProperties.SetLabeledBy(themes, label);
        themes.Items.Add("深色");
        themes.Items.Add("浅色");
        themes.SelectedIndex = appearance.Current == Theme.Dark ? 0 : 1;
        content.Children.Add(themes);

        var status = new TextBlock
        {
            Text = "无法保存外观设置，本次打开仍使用所选主题。",
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 8, 0, 0),
            Visibility = Visibility.Collapsed
        };
        status.SetResourceReference(TextBlock.ForegroundProperty, "ErrorBrush");
        content.Children.Add(status);
        themes.SelectionChanged += (_, _) =>
        {
            if (themes.SelectedIndex >= 0)
                status.Visibility = appearance.Select(themes.SelectedIndex == 0 ? Theme.Dark : Theme.Light)
                    ? Visibility.Collapsed : Visibility.Visible;
        };

        var close = DialogStyle.Button("关闭");
        close.HorizontalAlignment = HorizontalAlignment.Right;
        close.Margin = new Thickness(0, 12, 0, 0);
        close.IsCancel = true;
        content.Children.Add(close);
        Loaded += (_, _) => themes.Focus();
    }
}
