using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Microsoft.Win32;

namespace ArtFont;

public partial class MainWindow
{
    private void ProjectOutput_Click(object sender, RoutedEventArgs e)
    {
        CommitFocusedField();
        var dialog = new FontExportSettingsWindow(this, _project.ExportDirectory);
        if (dialog.ShowDialog() == true && _project.ExportDirectory != dialog.OutputDirectory)
        {
            _project.ExportDirectory = dialog.OutputDirectory;
            Changed("已更新工程导出设置。");
        }
    }

    private async void Export_Click(object sender, RoutedEventArgs e) => await ExportFontsAsync();

    internal async Task ExportFontsAsync(Guid? target = null)
    {
        if (_exporting || _project.Fonts.Count == 0)
            return;
        CommitFocusedField();
        var project = _project;
        var path = _projectPath;
        var directory = project.ExportDirectory;
        var states = project.Fonts.Select(font => font.Snapshot()).ToArray();
        var images = project.Images.ToDictionary(image => image.Entry.Id);
        _exporting = true;
        _exportItem.IsEnabled = false;
        SetStatus("正在检查字体导出设置…");
        try
        {
            var plan = await Task.Run(() => FontExports.Prepare(states, images, directory, path, target));
            var overwrites = plan.Jobs.Where(job => job.Existing.Count > 0).ToArray();
            if (overwrites.Length > 0)
            {
                var details = string.Join("\n", overwrites.Select(job =>
                    $"「{job.Font.Font.Settings.Name}」\n" + string.Join("\n", job.Existing.Order(StringComparer.OrdinalIgnoreCase))));
                if (NoticeWindow.Ask(this, "覆盖导出文件", "以下同名文件将被替换。\n\n" + details,
                        "替换并导出", confirmByDefault: false) != true)
                {
                    SetStatus("已取消导出。");
                    return;
                }
            }

            var progress = new Progress<string>(SetStatus);
            var result = plan.Jobs.Length == 0 ? new FontExports.Result([], []) :
                await Task.Run(() => FontExports.Write(plan.Jobs, progress));
            var summary = $"已导出 {result.Completed.Length} 个字体";
            if (plan.Skipped.Length > 0)
                summary += $" · 跳过 {plan.Skipped.Length} 个";
            if (result.Failed.Length > 0)
                summary += $" · 失败 {result.Failed.Length} 个";
            if (result.Completed is [var only])
                summary += $" · {only.Directory}";
            SetStatus(summary);

            if (target is not null && target == ActiveFont?.Id && ReferenceEquals(project, _project) &&
                plan.Skipped is [{ GlyphId: Guid glyph }])
                SelectGlyph(glyph);
            if (plan.Skipped.Length > 0 || result.Failed.Length > 0)
            {
                var issues = plan.Skipped.Select(issue => $"跳过「{issue.Name}」\n{issue.Message}")
                    .Concat(result.Failed.Select(issue => $"「{issue.Name}」导出失败\n{issue.Message}"));
                NoticeWindow.Warn(this, "字体导出结果", summary + "\n\n" + string.Join("\n\n", issues));
            }
        }
        catch (Exception error) when (FontExports.IsExportError(error))
        {
            ShowError("导出失败", error.Message);
        }
        finally
        {
            _exporting = false;
            _exportItem.IsEnabled = _project.Fonts.Any(font => font.Glyphs.Any(glyph => !glyph.IsSpace));
        }
    }
}

internal sealed class FontExportSettingsWindow : Window
{
    private readonly TextBox _directory;
    internal string? OutputDirectory => FontExports.OptionalText(_directory.Text);

    public FontExportSettingsWindow(Window owner, string? directory)
    {
        Owner = owner;
        Title = "导出设置";
        Width = 520;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        DialogStyle.Apply(this);

        var content = new StackPanel();
        var frame = new Border { Child = content, Margin = new Thickness(16), Padding = new Thickness(16) };
        frame.SetResourceReference(StyleProperty, "Surface");
        Content = frame;
        var title = new TextBlock { Text = "工程默认导出目录", Margin = new Thickness(0, 0, 0, 8) };
        title.SetResourceReference(StyleProperty, "SectionLabel");
        content.Children.Add(title);

        _directory = new TextBox { Text = directory ?? "", MaxLength = 2048 };
        AutomationProperties.SetLabeledBy(_directory, title);
        var row = new DockPanel();
        var browse = DialogStyle.Button("浏览…", (_, _) =>
        {
            var picker = new OpenFolderDialog { Title = "选择工程默认导出目录" };
            if (Directory.Exists(OutputDirectory))
                picker.InitialDirectory = OutputDirectory!;
            if (picker.ShowDialog(this) == true)
                _directory.Text = picker.FolderName;
        });
        browse.Margin = new Thickness(8, 0, 0, 0);
        DockPanel.SetDock(browse, Dock.Right);
        row.Children.Add(browse);
        row.Children.Add(_directory);
        content.Children.Add(row);
        var hint = new TextBlock { Text = FontExports.DirectoryHelp, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
        hint.SetResourceReference(StyleProperty, "Caption");
        content.Children.Add(hint);

        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0)
        };
        var cancel = DialogStyle.Button("取消");
        cancel.IsCancel = true;
        var confirm = DialogStyle.Button("确定", (_, _) => DialogResult = true, primary: true);
        confirm.IsDefault = true;
        actions.Children.Add(cancel);
        actions.Children.Add(confirm);
        content.Children.Add(actions);
        Loaded += (_, _) => { _directory.Focus(); _directory.SelectAll(); };
    }
}
