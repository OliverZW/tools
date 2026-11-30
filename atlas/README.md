# Cocos 图集编辑器

Windows x64 桌面工具，使用 C#、WPF 和 .NET 10。发布版位于 `dist\AtlasEditor.exe`，可独立复制运行。

首次启动使用深色主题。在顶部菜单选择「设置 → 外观」可即时切换到浅色，设置在下次启动时自动恢复。选择「帮助」中的「快捷键」「快速上手」或「关于」可打开对应页面，按 `F1` 直达快捷键。

在「设置 → 默认设置」中可设置普通图片的导入裁剪模式和新建图集的参数。导入初始选项为「保留原图尺寸」。新建图集默认允许旋转，关闭二次幂尺寸和正方形。

## 编辑和导出

1. 新工程从空列表开始。点击「+ 新建」可手动创建图集，首次成功导入也会创建一个图集。可把图片、目录或 PLIST 拖到目标文件夹，也可用「精灵图」区的「导入」菜单。素材在当前文件夹内按原图尺寸和像素查重。导入已有图集时，将 Cocos2d-x 格式 3 XML PLIST 和它引用的 PNG 放在同一目录。
2. 左侧分隔条可调整文件夹和精灵图区域的高度。右侧图集属性与精灵属性上下排列，编辑通过校验后自动应用。待排版图集会生成预览，点击「自动打包」或按 `F5` 重新计算布局。画布中滚轮缩放，中键或空格加左键平移。
3. 通过「文件 → 保存工程」将文件夹、原图、布局和导出设置写入 `.atlasproj`。在「设置 → 导出设置」填写工程默认目录，也可以在图集属性里自定义目录或文件前缀。相对目录以已保存工程所在目录为起点，目录中的 `{publish_file_name}` 会替换为实际使用的文件前缀。
4. 用「导出 → 导出 Cocos 图集」或 `Ctrl+E` 批量导出，也可右键文件夹选择「导出当前图集」。每页生成同名的 PNG 和 PLIST，覆盖前会统一确认。页数减少后，工具会提示仍在目录中的旧页面。 [Cocos 图集导入文档](https://docs.cocos.com/creator/3.8/manual/en/asset/atlas.html)
5. 右键精灵或图集文件夹可查看操作，也可按 `F2` 重命名或按 `Delete` 请求删除。文件夹的 `F2` 会选中「图集名称」供直接编辑。用裁边帧制作需要保持原始偏移的序列动画时，在 Cocos 的 Sprite 组件里关闭 Trim，并把 Size Mode 设为 RAW。 [Cocos 裁剪和偏移说明](https://docs.cocos.com/creator/3.8/manual/en/ui-system/components/engine/trim.html)

从「精灵图 → 导入 → 切分大图」打开图片后会自动从透明背景中识别切片，右侧同步显示缩略图、名称和尺寸。拖动框内可移动切片，选中后拖动边或角可调整大小。在空白处拖动可补框，按住 `Shift` 可在已有切片上补框。右键单击可移除切片。调整后可点「加入工程」，也可用「导出全部」或「导出所选」将切片直接保存为带透明度的 PNG。按住 `Ctrl` 或 `Shift` 可在预览列表多选，文件名沿用窗口中的前缀和切片编号。

预览和导出共用紧凑布局，按二次幂和正方形勾选补齐页面。自动打包按图集的「允许旋转」决定是否旋转精灵。排版裁掉原图的全透明外边，保留手动裁剪及 PLIST 里的原图尺寸和偏移。打开旧工程时显示保存的布局，自动打包时重新计算所有精灵的位置。

## 编译和验证

在 Windows x64 上双击工程根目录的 `build.bat`，按 `1` 发布自包含版，按 `2` 发布依赖运行时版。两种模式都生成 `dist\AtlasEditor.exe`。构建需要 .NET 10 SDK。自包含版随包带运行时，依赖运行时版需要目标电脑安装 [.NET 10 Windows Desktop Runtime x64](https://dotnet.microsoft.com/download/dotnet/10.0)。

```powershell
.\build.bat -Mode SelfContained
.\build.bat -Mode FrameworkDependent
```

PowerShell 也可用 `.\scripts\publish.ps1 -Mode FrameworkDependent` 指定模式，省略 `-Mode` 时发布自包含版。发布脚本先在 `.build/` 中生成单文件 EXE 并运行回归检查，成功后整体更新 `dist/`。发布失败时保留上一份可用版本。

也可用已发布的 EXE 手动运行回归检查。测试会在输出目录保存结果和两套主题的预览图。

```powershell
$output = Join-Path (Get-Location) ('.build\verify-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $output -Force | Out-Null
$run = Start-Process -FilePath .\dist\AtlasEditor.exe -ArgumentList '--verify', ('"{0}"' -f $output) -WindowStyle Hidden -Wait -PassThru
$run.ExitCode
Get-ChildItem -LiteralPath $output -Filter 'verification*.txt' | Get-Content
```
