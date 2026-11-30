using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;

namespace ArtFont;

internal sealed class BuiltinFontWindow : Window
{
    private readonly ComboBox _typeface;
    private readonly ComboBox _source;
    private readonly ComboBox _localFaces;
    private readonly ComboBox _family;
    private readonly ComboBox _systemFaces;
    private readonly StackPanel _builtinPanel;
    private readonly StackPanel _filePanel;
    private readonly StackPanel _systemPanel;
    private readonly TextBox _size;
    private readonly TextBox _characters;
    private readonly Image _sample;
    private readonly TextBlock _feedback;
    private readonly StackPanel _options;
    private readonly Button _generate;
    private GlyphTypeface? _face;
    private FontSource? _selected;
    private CancellationTokenSource? _loading;
    private CancellationTokenSource? _importing;
    private CancellationTokenSource? _generation;

    public BuiltinFontGenerator.Generated? Result { get; private set; }

    public BuiltinFontWindow(Window owner)
    {
        Owner = owner;
        Title = "从字体生成";
        Width = 540;
        SizeToContent = SizeToContent.Height;
        MaxHeight = SystemParameters.WorkArea.Height * 0.92;
        ResizeMode = ResizeMode.NoResize;
        DialogStyle.Apply(this);

        var content = new StackPanel();
        var frame = new Border { Child = new ScrollViewer { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }, Padding = new Thickness(16) };
        frame.SetResourceReference(StyleProperty, "Surface");
        var shell = new Border { Child = frame, Padding = new Thickness(16) };
        shell.SetResourceReference(Border.BackgroundProperty, "BackgroundBrush");
        Content = shell;

        _source = new ComboBox { ItemsSource = new[] { "内置字库", "本地字体文件", "系统字体" } };
        _typeface = new ComboBox { ItemsSource = BuiltinTypeface.All, DisplayMemberPath = nameof(BuiltinTypeface.Name) };
        _localFaces = FacePicker();
        _systemFaces = FacePicker();
        _family = new ComboBox { DisplayMemberPath = nameof(FontFamily.Source) };
        _builtinPanel = Field("内置字库（可免费商用）", _typeface);
        _filePanel = new StackPanel
        {
            Children =
            {
                DialogStyle.Button("选择字体文件…", async (_, _) => await BrowseFontAsync()),
                Field("字样", _localFaces)
            }
        };
        _systemPanel = new StackPanel { Children = { Field("字体族", _family), Field("字重与样式", _systemFaces) } };
        _size = new TextBox { Text = BuiltinFontGenerator.DefaultSize.ToString(CultureInfo.InvariantCulture), MaxLength = 3 };
        _characters = new TextBox
        {
            Height = 78, AcceptsReturn = true, VerticalContentAlignment = VerticalAlignment.Top,
            TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        _sample = new Image { Height = 48, Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly, HorizontalAlignment = HorizontalAlignment.Left };
        var sampleFrame = new Border { Child = _sample, Padding = new Thickness(10, 4, 10, 4), CornerRadius = new CornerRadius(5) };
        sampleFrame.SetResourceReference(Border.BackgroundProperty, "InputBrush");
        var presets = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
        presets.Children.Add(DialogStyle.Button("数字", (_, _) => _characters.Text = "0123456789"));
        presets.Children.Add(DialogStyle.Button("数字与大写英文字母", (_, _) => _characters.Text = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ"));
        presets.Children.Add(DialogStyle.Button("导入文字库…", async (_, _) => await ImportCharactersAsync()));

        _options = new StackPanel();
        _options.Children.Add(Field("字体来源", _source));
        _options.Children.Add(_builtinPanel);
        _options.Children.Add(_filePanel);
        _options.Children.Add(_systemPanel);
        _options.Children.Add(Field("字号 (px)", _size));
        _options.Children.Add(presets);
        _options.Children.Add(Field("生成字符", _characters));
        _options.Children.Add(Field("样字预览", sampleFrame));
        content.Children.Add(_options);

        _feedback = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 12) };
        AutomationProperties.SetLiveSetting(_feedback, AutomationLiveSetting.Polite);
        content.Children.Add(_feedback);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var cancel = DialogStyle.Button("取消");
        cancel.IsCancel = true;
        _generate = DialogStyle.Button("生成字体", async (_, _) => await GenerateAsync(), primary: true);
        _generate.IsDefault = true;
        actions.Children.Add(cancel);
        actions.Children.Add(_generate);
        content.Children.Add(actions);

        _source.SelectionChanged += async (_, _) => await SelectSourceAsync();
        _typeface.SelectionChanged += async (_, _) =>
        {
            if (_source.SelectedIndex == 0)
                await LoadTypefaceAsync();
        };
        _localFaces.SelectionChanged += async (_, _) =>
        {
            if (_source.SelectedIndex == 1)
                await LoadTypefaceAsync();
        };
        _systemFaces.SelectionChanged += async (_, _) =>
        {
            if (_source.SelectedIndex == 2)
                await LoadTypefaceAsync();
        };
        _family.SelectionChanged += async (_, _) => await SelectFamilyAsync();
        _size.TextChanged += (_, _) => Refresh();
        _characters.TextChanged += (_, _) => Refresh();
        Closing += (_, _) =>
        {
            _generation?.Cancel();
            _loading?.Cancel();
            _importing?.Cancel();
        };
        Loaded += (_, _) => _characters.Focus();
        _typeface.SelectedIndex = 0;
        _source.SelectedIndex = 0;
    }

    private static ComboBox FacePicker() => new() { DisplayMemberPath = nameof(FontSource.Name) };

    private async Task SelectSourceAsync()
    {
        _builtinPanel.Visibility = _source.SelectedIndex == 0 ? Visibility.Visible : Visibility.Collapsed;
        _filePanel.Visibility = _source.SelectedIndex == 1 ? Visibility.Visible : Visibility.Collapsed;
        _systemPanel.Visibility = _source.SelectedIndex == 2 ? Visibility.Visible : Visibility.Collapsed;
        if (_source.SelectedIndex == 2 && _family.ItemsSource is null)
        {
            await LoadAsync(token => FontSource.OnFontThread(() =>
            {
                token.ThrowIfCancellationRequested();
                return Fonts.SystemFontFamilies.OrderBy(family => family.Source, StringComparer.CurrentCultureIgnoreCase).ToArray();
            }, token), families =>
            {
                _family.ItemsSource = families;
                _family.SelectedItem = families.FirstOrDefault(family => family.Source == "Segoe UI") ?? families.FirstOrDefault();
            });
        }
        else if (_source.SelectedIndex == 2 && _systemFaces.ItemsSource is null && _family.SelectedItem is not null)
            await SelectFamilyAsync();
        else
            await LoadTypefaceAsync();
    }

    private async Task SelectFamilyAsync()
    {
        if (_source.SelectedIndex != 2)
            return;
        _systemFaces.ItemsSource = null;
        if (_family.SelectedItem is FontFamily family)
        {
            await LoadAsync(token => FontSource.OnFontThread(() => FontSource.FromFamily(family, token), token), faces =>
            {
                _systemFaces.ItemsSource = faces;
                _systemFaces.SelectedIndex = faces.Length == 0 ? -1 : 0;
                if (faces.Length == 0)
                    Feedback("该字体族没有可用字样。", true);
            });
        }
        else
            await LoadTypefaceAsync();
    }

    private async Task BrowseFontAsync()
    {
        var picker = new OpenFileDialog { Title = "选择字体文件", Filter = "字体文件 (*.ttf;*.otf;*.ttc)|*.ttf;*.otf;*.ttc" };
        if (picker.ShowDialog(this) == true)
        {
            _localFaces.ItemsSource = null;
            await LoadAsync(token => FontSource.OnFontThread(() => FontSource.FromFile(picker.FileName, token), token), faces =>
            {
                _localFaces.ItemsSource = faces;
                _localFaces.SelectedIndex = 0;
            });
        }
    }

    private async Task LoadTypefaceAsync()
    {
        var selected = _source.SelectedIndex switch
        {
            0 => (_typeface.SelectedItem as BuiltinTypeface)?.Source,
            1 => _localFaces.SelectedItem as FontSource,
            _ => _systemFaces.SelectedItem as FontSource
        };
        if (selected is null)
        {
            _loading?.Cancel();
            _loading = null;
            _face = null;
            _selected = null;
            _sample.Source = null;
            _generate.IsEnabled = false;
            Feedback(_source.SelectedIndex == 1 ? "请选择字体文件。" : "请选择字体字样。");
            return;
        }
        await LoadAsync(token => FontSource.OnFontThread(selected.Load, token), face =>
        {
            _face = face;
            _selected = selected;
            Refresh();
        });
    }

    private async Task LoadAsync<T>(Func<CancellationToken, Task<T>> load, Action<T> apply)
    {
        _loading?.Cancel();
        using var request = new CancellationTokenSource();
        _loading = request;
        _face = null;
        _selected = null;
        _generate.IsEnabled = false;
        _sample.Source = null;
        Feedback("正在加载字体…");
        try
        {
            var value = await load(request.Token).ConfigureAwait(false);
            await OnUiAsync(() =>
            {
                if (_loading == request && !request.IsCancellationRequested)
                    apply(value);
            });
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception error) when (IsFontError(error))
        {
            await OnUiAsync(() =>
            {
                if (_loading == request && !request.IsCancellationRequested)
                    Feedback($"无法加载字体，请重选。{error.Message}", error: true);
            });
        }
        finally
        {
            await OnUiAsync(() =>
            {
                if (_loading == request)
                    _loading = null;
            });
        }
    }

    private async Task OnUiAsync(Action action)
    {
        if (Dispatcher.HasShutdownStarted)
            return;
        try { await Dispatcher.InvokeAsync(action); }
        catch (TaskCanceledException) when (Dispatcher.HasShutdownStarted) { }
    }

    private async Task ImportCharactersAsync()
    {
        if (_importing is not null)
            return;
        var picker = new OpenFileDialog { Title = "导入文字库", Filter = "纯文本 (*.txt)|*.txt" };
        if (picker.ShowDialog(this) != true)
            return;

        using var request = new CancellationTokenSource();
        _importing = request;
        _options.IsEnabled = _generate.IsEnabled = false;
        try
        {
            string characters;
            try { characters = await ReadAsync(false); }
            catch (DecoderFallbackException) when (!request.IsCancellationRequested)
            {
                if (NoticeWindow.Ask(this, "无法按 UTF-8 读取", "可以尝试用 GB18030 重新读取文字库。", "以 GB18030 读取") != true)
                    return;
                characters = await ReadAsync(true);
            }
            request.Token.ThrowIfCancellationRequested();
            _characters.Text = characters;
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception error) when (IsFontError(error))
        {
            if (!request.IsCancellationRequested)
                NoticeWindow.Warn(this, "导入文字库失败", error.Message);
        }
        finally
        {
            _importing = null;
            if (!request.IsCancellationRequested)
            {
                _options.IsEnabled = true;
                Refresh();
            }
        }

        Task<string> ReadAsync(bool gb18030) => Task.Run(() => CharacterFile.Read(picker.FileName, gb18030, request.Token), request.Token);
    }

    private static bool IsFontError(Exception error) => FontExports.IsExportError(error) ||
        error is InvalidOperationException or System.Runtime.InteropServices.COMException;

    private void Refresh()
    {
        if (_generation is not null || _importing is not null)
            return;
        if (_face is not { } face || _selected is not { } selected)
        {
            _generate.IsEnabled = false;
            return;
        }
        var selection = BuiltinFontGenerator.ReadCharacters(face, _characters.Text);
        var validSize = ReadSize(out var size);
        var error = !validSize ? $"字号应在 {BuiltinFontGenerator.MinSize}–{BuiltinFontGenerator.MaxSize} px 之间。" : selection.Error;
        _generate.IsEnabled = error is null;
        Feedback(error is null ? $"{selection.Characters.Length} 个字形" : $"{selection.Characters.Length} 个可生成字形\n{error}",
            error is not null && (!validSize || _characters.Text.Length > 0));
        var sample = selection.Characters.Take(12).ToArray();
        if (!sample.Any(character => character != ' '))
            sample = BuiltinFontGenerator.ReadCharacters(face, selected.Example).Characters;
        _sample.Source = BuiltinFontGenerator.Preview(face, sample, validSize ? Math.Min(size, 48) : 32,
            (Brush)FindResource("TextBrush"));
    }

    private async Task GenerateAsync()
    {
        if (!_generate.IsEnabled || _generation is not null || _selected is not { } selected || !ReadSize(out var size))
            return;
        using var request = new CancellationTokenSource();
        _generation = request;
        _options.IsEnabled = _generate.IsEnabled = false;
        Feedback("正在生成字形…");
        try
        {
            var result = await BuiltinFontGenerator.GenerateAsync(selected, size, _characters.Text, request.Token);
            request.Token.ThrowIfCancellationRequested();
            Result = result;
            _generation = null;
            DialogResult = true;
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception error) when (IsFontError(error))
        {
            if (IsVisible)
            {
                Feedback(error.Message, error: true);
                _generate.IsEnabled = true;
            }
        }
        finally
        {
            _generation = null;
            if (IsVisible)
                _options.IsEnabled = true;
        }
    }

    private bool ReadSize(out int size) =>
        int.TryParse(_size.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out size) &&
        size is >= BuiltinFontGenerator.MinSize and <= BuiltinFontGenerator.MaxSize;

    private void Feedback(string text, bool error = false)
    {
        _feedback.Text = text;
        _feedback.SetResourceReference(TextBlock.ForegroundProperty, error ? "ErrorBrush" : "MutedTextBrush");
    }

    private static StackPanel Field(string name, FrameworkElement field)
    {
        var label = new TextBlock { Text = name };
        label.SetResourceReference(StyleProperty, "FieldLabel");
        AutomationProperties.SetName(field, name);
        return new StackPanel { Margin = new Thickness(0, 0, 0, 10), Children = { label, field } };
    }
}
