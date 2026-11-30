using System.IO;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;

namespace AtlasEditor;

internal partial class DefaultsWindow : Window
{
    private readonly AtlasPreferences _preferences;

    public DefaultsWindow(Window owner, AtlasPreferences preferences)
    {
        _preferences = preferences;
        InitializeComponent();
        Owner = owner;
        DialogStyle.Apply(this);
        MaxHeight = SystemParameters.WorkArea.Height;
        ShowDefaults(preferences.Current);
    }

    private void ShowDefaults(AtlasDefaults defaults)
    {
        var settings = defaults.NewAtlas;
        ImportTrimBox.SelectedIndex = defaults.ImportTrim == TrimMode.Auto ? 0 : 1;
        (MaxWidthBox.Text, MaxHeightBox.Text) = (settings.MaxWidth.ToString(), settings.MaxHeight.ToString());
        (GapBox.Text, MarginBox.Text, ExtrudeBox.Text) = (settings.Gap.ToString(), settings.Margin.ToString(), settings.Extrude.ToString());
        (PotBox.IsChecked, SquareBox.IsChecked, PagesBox.IsChecked, RotateBox.IsChecked) =
            (settings.PowerOfTwo, settings.Square, settings.Multiple, settings.Rotate);
        SaveError.Visibility = Visibility.Collapsed;
    }

    private void Restore_Click(object sender, RoutedEventArgs e) => ShowDefaults(AtlasDefaults.Initial);

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        SaveError.Visibility = Visibility.Collapsed;
        try
        {
            var trim = ImportTrimBox.SelectedIndex == 1 ? TrimMode.None : TrimMode.Auto;
            var settings = new PackSettings(ReadInteger(MaxWidthBox, "最大页宽"), ReadInteger(MaxHeightBox, "最大页高"),
                ReadInteger(GapBox, "间距"), ReadInteger(MarginBox, "页边距"), ReadInteger(ExtrudeBox, "外扩"),
                PotBox.IsChecked == true, SquareBox.IsChecked == true, PagesBox.IsChecked == true, RotateBox.IsChecked == true);
            _preferences.Save(new AtlasDefaults(trim, settings));
            DialogResult = true;
        }
        catch (InvalidDataException error)
        {
            ShowError(error.Message);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ShowError("无法写入 Atlas 设置，请检查配置目录是否可写后重试。");
        }
    }

    private void ShowError(string message)
    {
        SaveError.Text = message;
        SaveError.Visibility = Visibility.Visible;
        UIElementAutomationPeer.CreatePeerForElement(SaveError)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    private static int ReadInteger(TextBox field, string label)
    {
        if (int.TryParse(field.Text, out var value))
            return value;
        field.Focus();
        field.SelectAll();
        throw new InvalidDataException($"{label}必须是整数。");
    }
}
