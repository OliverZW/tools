using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace AtlasEditor;

public partial class MainWindow
{
    private void SetExportDirectoryForVerification(string directory) =>
        CommitLibrary(_library with { ExportDirectory = directory }, "测试导出目录");

    private async Task VerifyExportRulesAsync(string workflow)
    {
        Verify(SettingsMenu.Items.OfType<MenuItem>().Select(item => item.Header)
            .SequenceEqual(new[] { "外观", "默认设置", "导出设置" }), "settings labels are short and include project export settings");

        var sample = _library.Folders.SelectMany(folder => folder.Atlas.Sprites).First() with { Position = null };
        AtlasFolder CreateFolder(string name, AtlasExportOptions? options = null, params Sprite[] sprites) =>
            new(Guid.NewGuid(), new AtlasProject(name, new PackSettings(), sprites, options));
        var inherited = CreateFolder("shared", null, sample with { Name = "body" });
        var customized = CreateFolder("custom", null, sample with { Id = Guid.NewGuid(), Name = "head" });
        var partial = CreateFolder("partial", null,
            sample with { Id = Guid.NewGuid(), Name = "placed", Position = new Placement(1, 3, 3, Locked: true) },
            sample with { Id = Guid.NewGuid(), Name = "pending" });
        var empty = CreateFolder("empty");
        ReplaceProject(new AtlasLibrary([inherited, customized, partial, empty]), null);
        Verify(FindName("ManualPlacement") is null && FindName("PositionX") is null,
            "sprite placement controls were removed");

        var unconfigured = AtlasExports.Prepare(_library, null, inherited.Id, default);
        Verify(unconfigured is { Jobs.Length: 0, Skipped.Length: 1 } &&
            unconfigured.Skipped[0].Message.Contains("导出设置"), "export requires configured output without prompting for a folder");

        const string template = "generated/{publish_file_name}";
        var activate = Dispatcher.InvokeAsync(async () =>
        {
            var settings = OwnedWindows.OfType<ExportSettingsWindow>().Single();
            try
            {
                var input = FindVisual<TextBox>(settings)!;
                input.Text = template;
                await CaptureExportThemesAsync(settings, workflow, "export-settings");
                var confirm = FindVisual<StackPanel>(settings)!.Children.OfType<StackPanel>().Single()
                    .Children.OfType<Button>().Single(button => button.IsDefault);
                confirm.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            finally { if (settings.IsVisible) settings.Close(); }
        }, DispatcherPriority.ApplicationIdle);
        ((MenuItem)SettingsMenu.Items[2]).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        await activate.Task.Unwrap();
        Verify(_library.ExportDirectory == template, "the project export dialog applies the directory template");
        var relative = AtlasExports.Prepare(_library, null, inherited.Id, default);
        Verify(relative is { Jobs.Length: 0, Skipped.Length: 1 } && relative.Skipped[0].Message.Contains("保存工程"),
            "relative output requires a saved project");

        FolderList.SelectedValue = customized.Id;
        AtlasExportModeBox.SelectedIndex = 1;
        AtlasExportPrefixBox.Text = "published";
        Press(AtlasExportPrefixBox, Key.Enter);
        Verify(_project.Export == new AtlasExportOptions(true, null, "published") &&
            AtlasExportFields.Visibility == Visibility.Visible, "custom mode and file prefix apply in the atlas inspector");
        AtlasExportPrefixBox.BringIntoView();
        await CaptureExportThemesAsync(this, workflow, "export-inspector");
        FolderList.SelectedValue = empty.Id;
        Verify(_exportItem.IsEnabled && !PackButton.IsEnabled, "batch export stays enabled when an empty folder is selected");
        var context = FolderList.ContextMenu;
        var export = context.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "导出当前图集"));
        context.RaiseEvent(new RoutedEventArgs(ContextMenu.OpenedEvent));
        Verify(!export.IsEnabled, "the folder export entry is disabled for an empty atlas");
        FolderList.SelectedValue = customized.Id;
        context.RaiseEvent(new RoutedEventArgs(ContextMenu.OpenedEvent));
        Verify(export.IsEnabled, "the folder export entry is enabled for a nonempty atlas");

        var save = Path.Combine(workflow, "export-rules.atlasproj");
        Verify(await SaveAsync(true, save), "saves project export rules");
        var read = ProjectFiles.OpenLibrary(save, default);
        Verify(read.ExportDirectory == template && read.Folders.Single(folder => folder.Id == customized.Id).Atlas.Export == _project.Export,
            "the multi-atlas project round trips both export rule levels");
        var single = Path.Combine(workflow, "single-export-rules.atlasproj");
        ProjectFiles.SaveLibrary(single, read with { Folders = [read.Folders.Single(folder => folder.Id == customized.Id)] }, default);
        var versionOne = ProjectFiles.OpenLibrary(single, default);
        Verify(versionOne.ExportDirectory == template && versionOne.Folders.Single().Atlas.Export == _project.Export,
            "the single-atlas manifest round trips both export rule levels");

        var planned = AtlasExports.Prepare(_library, save, null, default);
        Verify(planned is { Jobs.Length: 2, Skipped.Length: 1 } && planned.Skipped[0].Message.Contains("F5") &&
            planned.Jobs.Select(job => job.Directory).SequenceEqual(new[]
            {
                Path.Combine(workflow, "generated", "shared"), Path.Combine(workflow, "generated", "published")
            }), "the batch resolves a relative template with both prefixes and skips partially placed atlases");
        var overrideDirectory = Path.Combine(workflow, "absolute", "{publish_file_name}");
        var absolute = customized with { Atlas = _project with { Export = new AtlasExportOptions(true, overrideDirectory) } };
        var badVariable = partial with { Atlas = partial.Atlas with { Export = new AtlasExportOptions(true, "{branch_name}") } };
        var alternate = AtlasExports.Prepare(new AtlasLibrary([absolute, badVariable]), null, null, default);
        Verify(alternate is { Jobs.Length: 1, Skipped.Length: 1 } && alternate.Jobs[0].Prefix == "custom" &&
            alternate.Jobs[0].Directory == Path.Combine(workflow, "absolute", "custom") &&
            alternate.Skipped[0].Message.Contains("{publish_file_name}"), "absolute override, atlas-name fallback and unsupported variables");
        var collision = customized with { Atlas = customized.Atlas with { Export = new AtlasExportOptions(true, Prefix: "SHARED") } };
        var conflicts = AtlasExports.Prepare(new AtlasLibrary([inherited, collision], template), save, null, default);
        Verify(conflicts is { Jobs.Length: 0, Skipped.Length: 2 } && conflicts.Skipped.All(issue => issue.Message.Contains("冲突")),
            "duplicate targets are detected case-insensitively before publishing");

        var acknowledge = AnswerNoticeAsync("图集导出结果", "确定");
        await ExportAsync();
        await acknowledge;
        var shared = planned.Jobs[0];
        var custom = planned.Jobs[1];
        Verify(shared.Targets.Concat(custom.Targets).All(File.Exists) &&
            CocosAtlas.Read(custom.Targets.Single(file => Path.GetExtension(file) == ".plist"), default).Sprites.Single().Name == "head" &&
            _library.Folders.Single(folder => folder.Id == partial.Id).Atlas == partial.Atlas &&
            _library.Folders.Single(folder => folder.Id == inherited.Id).Atlas.Sprites.Single().Position is not null &&
            _library.Folders.Single(folder => folder.Id == customized.Id).Atlas.Sprites.Single().Position is not null,
            "batch export writes valid atlases and commits only successful automatic layouts");

        var existing = File.ReadAllBytes(shared.Targets[0]);
        File.Delete(custom.Targets[0]);
        var cancel = AnswerNoticeAsync("覆盖导出文件", "取消");
        await ExportAsync();
        await cancel;
        Verify(File.ReadAllBytes(shared.Targets[0]).SequenceEqual(existing) && !File.Exists(custom.Targets[0]),
            "declining the single grouped overwrite prompt cancels all writes");
        var accept = AnswerNoticeAsync("覆盖导出文件", "替换并导出");
        acknowledge = AnswerNoticeAsync("图集导出结果", "确定");
        await ExportAsync();
        await Task.WhenAll(accept, acknowledge);
        Verify(custom.Targets.All(File.Exists), "accepting the single overwrite prompt completes the valid exports");

        var failedPath = Path.Combine(workflow, "write-failure", "not-a-folder");
        var failingFolder = customized with { Atlas = customized.Atlas with { Export = new AtlasExportOptions(true, failedPath) } };
        var writablePath = Path.Combine(workflow, "write-success");
        var writes = AtlasExports.Prepare(new AtlasLibrary([failingFolder, inherited], writablePath), null, null, default);
        Directory.CreateDirectory(Path.GetDirectoryName(failedPath)!);
        File.WriteAllText(failedPath, "keep");
        var writeResult = AtlasExports.Write(writes.Jobs, null, default);
        Verify(writeResult is { Completed.Length: 1, Failed.Length: 1 } && File.ReadAllText(failedPath) == "keep" &&
            File.Exists(Path.Combine(writablePath, "shared_001.plist")),
            "a write failure preserves the conflicting file and allows the next atlas to export");
    }

    private static async Task CaptureExportThemesAsync(Window window, string workflow, string name)
    {
        var appearance = ((App)Application.Current).Appearance;
        var previous = appearance.Current;
        try
        {
            foreach (var theme in new[] { Theme.Dark, Theme.Light })
            {
                Verify(appearance.Select(theme), "export verification switches themes");
                foreach (var dpi in new[] { 96, 120 })
                    await CapturePreviewAsync(window, Path.Combine(workflow, $"{name}-{theme}-{dpi}.png"), dpi);
            }
        }
        finally { appearance.Select(previous); }
    }
}
