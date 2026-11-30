using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace AtlasEditor;

public partial class MainWindow
{
    private void ExportSettings_Click(object sender, RoutedEventArgs e)
    {
        ApplyPendingInspectorEdits();
        var window = new ExportSettingsWindow(this, _library.ExportDirectory);
        if (window.ShowDialog() == true && window.Directory != _library.ExportDirectory)
            CommitLibrary(_library with { ExportDirectory = window.Directory }, "已更新工程导出设置");
    }

    private async void Export_Click(object sender, RoutedEventArgs e) => await ExportAsync();

    private async Task ExportAsync(Guid? target = null)
    {
        if (_operation is not null)
            return;
        ApplyPendingInspectorEdits();
        var library = _library;
        var path = _path;
        await WorkAsync(async token =>
        {
            var plan = await RunWorkerAsync("正在检查图集导出规则…",
                (workerToken, _) => AtlasExports.Prepare(library, path, target, workerToken), token);
            token.ThrowIfCancellationRequested();
            if (plan.Jobs.Length == 0)
            {
                if (plan.Skipped.Length > 0)
                    ShowExportResult(library, plan, new AtlasExports.Result([], [], false));
                return;
            }

            var overwrites = plan.Jobs.Where(job => job.ExistingTargets > 0).ToArray();
            if (overwrites.Length > 0)
            {
                var details = string.Join("\n", overwrites.Select(job => $"「{job.Folder.Atlas.Name}」  {job.ExistingTargets} 个文件"));
                if (NoticeWindow.Ask(this, "覆盖导出文件", $"以下图集将替换同名 PNG 或 PLIST。\n\n{details}",
                        "替换并导出", cancelIsDefault: true) != true)
                {
                    StatusLine.Text = "已取消导出";
                    return;
                }
            }

            var result = await RunWorkerAsync("正在导出 Cocos 图集…",
                (workerToken, progress) => AtlasExports.Write(plan.Jobs, progress, workerToken), token);
            ShowExportResult(library, plan, result);
        });
    }

    private void ShowExportResult(AtlasLibrary library, AtlasExports.Plan plan, AtlasExports.Result result)
    {
        var pageCount = result.Completed.Sum(job => job.Targets.Length / 2);
        var summary = $"已导出 {result.Completed.Length} 个图集、{pageCount} 对 PNG／PLIST";
        if (plan.Skipped.Length > 0)
            summary += $" · 跳过 {plan.Skipped.Length} 个";
        if (result.Failed.Length > 0)
            summary += $" · 失败 {result.Failed.Length} 个";
        if (result.Canceled)
            summary += " · 已取消剩余导出";
        if (result.StalePages > 0)
            summary += $" · 另有 {result.StalePages} 个旧页面";
        if (result.Completed is [var only])
            summary += $" · {only.Directory}";

        var layouts = result.Completed.Where(job => job.AutoPacked).ToDictionary(job => job.Folder.Id, job => job.Layout);
        if (layouts.Count > 0)
            CommitLibrary(library with
            {
                Folders = library.Folders.Select(folder => layouts.TryGetValue(folder.Id, out var layout)
                    ? folder with { Atlas = layout } : folder).ToArray()
            }, summary);
        else
            StatusLine.Text = summary;

        if (plan.Skipped.Length == 0 && result.Failed.Length == 0)
            return;
        var issues = plan.Skipped.Select(issue => $"跳过「{issue.Name}」\n{issue.Message}")
            .Concat(result.Failed.Select(issue => $"「{issue.Name}」导出失败\n{issue.Message}"));
        NoticeWindow.Warn(this, "图集导出结果", summary + "\n\n" + string.Join("\n\n", issues));
    }
}

internal sealed class ExportSettingsWindow : Window
{
    private readonly TextBox _directory;
    internal string? Directory => AtlasExports.OptionalText(_directory.Text);

    internal ExportSettingsWindow(Window owner, string? directory)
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
        Content = new Grid { Children = { frame } };

        var title = new TextBlock { Text = "工程默认导出目录" };
        title.SetResourceReference(StyleProperty, "SectionLabel");
        content.Children.Add(title);
        _directory = DialogStyle.Input(directory ?? "");
        var pathRow = new DockPanel();
        var browse = DialogStyle.Button("浏览…", (_, _) =>
        {
            var picker = new Microsoft.Win32.OpenFolderDialog { Title = "选择工程默认导出目录" };
            if (System.IO.Directory.Exists(Directory))
                picker.InitialDirectory = Directory!;
            if (picker.ShowDialog(this) == true)
                _directory.Text = picker.FolderName;
        });
        browse.Margin = new Thickness(8, 0, 0, 0);
        DockPanel.SetDock(browse, Dock.Right);
        pathRow.Children.Add(browse);
        AutomationProperties.SetName(_directory, "工程默认导出目录");
        pathRow.Children.Add(_directory);
        content.Children.Add(pathRow);

        var hint = new TextBlock
        {
            Text = AtlasExports.DirectoryHelp, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0)
        };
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
