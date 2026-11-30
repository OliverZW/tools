# 美术字体编辑器

Windows x64 桌面工具，使用 C#、WPF 和 .NET 10。发布版位于 `dist/ArtFont.exe`。

## 编辑和导出

1. 用左侧「导入」菜单添加图片或素材目录，按 `Ctrl+I` 可直接选图。也可拖入图片、目录或 `.artfont` 工程。导入时按原图尺寸和像素查重。
2. 在左侧「字体」列表新建或切换字体。工程可以只保存原图。新建空白字体后，可以从原图切分并生成字形。工程内共用原图，每个字体各自管理字形。通过「文件 → 保存工程」写入多字体 `.artfont`。单字体版工程需用保存它的版本打开。
3. 在「设置 → 导出设置」指定工程默认目录，也可在字体属性中启用自定义目录和文件前缀。相对目录从已保存工程所在目录解析，`{publish_file_name}` 替换为实际前缀。
4. 选择「导出 → 导出全部 Cocos 字体」或按 `Ctrl+E` 批量导出，也可右键字体选择「导出当前字体」。每个字体输出同名的 `.fnt` 和透明 `.png`。覆盖前统一确认。在 Cocos Creator 3.8 的 `assets/` 中将同一字体的两个文件放在一起。

首次启动使用深色主题。在顶部菜单选择「设置 → 外观」即可切换主题，下次启动会恢复上次选择。选择「帮助」中的「快捷键」「快速上手」或「关于」可打开对应页面，按 `F1` 直达快捷键。

## 字体和字形样式

在「字体属性」启用渐变、加粗、斜体、描边或阴影。渐变可覆盖原色或按强度叠加。颜色使用 `#RRGGBB`，描边和阴影也支持 `#AARRGGBB`。

字形默认继承字体样式，属性栏只读显示当前字体已开启效果的参数。在「字形属性」选「自定义」可调整整套样式的开关和参数。切回继承时会保留该字形的自定义值。预览和导出的 PNG 使用相同的样式像素，自动字距、行高和基线会给效果留出空间。手动填写的排版参数按原字形定位。

## 从字体生成

选择「字体 → 新建 → 从字体生成」。可使用内置字库、打开本地 TTF/OTF/TTC 文件，或从下拉框选择 Windows 已安装字体和字样。选择字号后，可手动输入、使用预设或点击「导入文字库」读取 TXT。支持 UTF‑8、带 BOM 的 UTF‑16 和手动选择 GB18030，重复字符按首次出现的顺序保留。

生成的字体包含已绑定的字形、透明原图和初始排版指标。保存工程后，即使移除源字体也能继续编辑、应用样式和导出。

- Noto Sans SC Regular 使用 Noto CJK `Sans2.004` 的简体中文静态 OTF。 [字体文件](https://github.com/notofonts/noto-cjk/blob/Sans2.004/Sans/SubsetOTF/SC/NotoSansSC-Regular.otf) [许可](https://raw.githubusercontent.com/notofonts/noto-cjk/Sans2.004/LICENSE)
- Bungee Regular 使用 Google Fonts `6bc4f73e2` 的静态 TTF。 [字体文件](https://github.com/google/fonts/blob/6bc4f73e2/ofl/bungee/Bungee-Regular.ttf) [许可](https://github.com/google/fonts/blob/6bc4f73e2/ofl/bungee/OFL.txt)
- Noto Serif SC Regular 使用 Noto CJK `Serif2.003` 的简体中文静态 OTF。 [字体文件](https://github.com/notofonts/noto-cjk/blob/Serif2.003/Serif/SubsetOTF/SC/NotoSerifSC-Regular.otf) [许可](https://github.com/notofonts/noto-cjk/blob/Serif2.003/Serif/LICENSE)
- Press Start 2P、Barlow Condensed Bold 和 Rajdhani SemiBold 使用 Google Fonts `6bc4f73e2` 的静态 TTF。 [Press Start 2P 字体及许可](https://github.com/google/fonts/tree/6bc4f73e2/ofl/pressstart2p) [Barlow Condensed 字体及许可](https://github.com/google/fonts/tree/6bc4f73e2/ofl/barlowcondensed) [Rajdhani 字体及许可](https://github.com/google/fonts/tree/6bc4f73e2/ofl/rajdhani)

六款内置字体均使用 SIL OFL 1.1，可免费商用。字体和原始许可内置在程序中，可在「帮助 → 内置字体许可」查看。

## 图片切分

选中原图后，右侧默认使用「不切分」。直接点击底部「生成字形」可使用整张图。起点 X、起点 Y、横间距、纵间距分别裁去原图左、上、右、下的像素，画布会随输入更新。

选择「智能切分」可查看选框列表、调整坐标和尺寸，或导出选中及全部 PNG。原图右键菜单的「导出分片…」也会定位到这里。再次点击「智能切图」会在识别成功后重置选框。

在主画布内拖框可移动，选中后拖边或角可调整大小，空白处或按住 `Shift` 拖动可补框，右键可移除。用滚轮缩放，用中键或空格加左键平移，按 `F` 适应画布，点击缩放百分比可查看实际像素。

首次进入「网格切分」时，工具会根据透明区估算行列、起点和间距。找不到规则网格时使用整图 1 行 × 1 列。可手动调整行列数，也可使用「固定格宽高」按完整格子切分。三种模式均使用底部「生成字形」。批量绑字时，输入几个有效字符就按顺序绑定前几个符合条件的字形。

原图和字形列表支持右键菜单，空格可从字形列表的右键菜单添加。按 `F2` 重命名原图或绑定字形字符，按 `Delete` 删除所选项。可按字符、Unicode 编码或「未绑定」搜索字形。属性编辑通过校验后自动应用，工程修改可用 `Ctrl+Z` 撤销，用 `Ctrl+Y` 或 `Ctrl+Shift+Z` 重做。

## 构建和发布

在 Windows x64 上双击工程根目录的 `build.bat`，按 `1` 发布自包含版，按 `2` 发布依赖运行时版。两种模式都生成 `dist\ArtFont.exe`。构建需要 .NET 10 SDK。自包含版随包带运行时，依赖运行时版需要目标电脑安装 [.NET 10 Windows Desktop Runtime x64](https://dotnet.microsoft.com/download/dotnet/10.0)。

```powershell
.\build.bat -Mode SelfContained
.\build.bat -Mode FrameworkDependent
```

PowerShell 也可用 `.\scripts\publish.ps1 -Mode FrameworkDependent` 指定模式，省略 `-Mode` 时发布自包含版。脚本先在 `.build/` 跑测试并启动暂存包验证，再整体更新 `dist/`。发布失败时保留现有可用版本。

测试源码在 `tests/`。使用主工程的验证模式运行回归测试，结果和主题预览会保存在输出目录。

```powershell
$output = Join-Path (Get-Location) ('.build\verify-' + [guid]::NewGuid().ToString('N'))
dotnet run --project .\ArtFont.csproj -c Release --artifacts-path "$output\artifacts" -p:IncludeVerification=true -- $output
```
