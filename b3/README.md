# 行为树编辑器

中文 Windows x64 应用，基于 C#、WPF 和 .NET 10。工程以 `.btproj` 保存，每棵行为树可导出为独立 JSON。Unity 和 Cocos SDK 各为一个源文件。

## 快速上手

在 Windows x64 上双击 `BehaviorTreeEditor.exe`。从源码目录启动时，EXE 位于 `dist/`。编辑器以单文件 EXE 发布。首次启动默认深色，在标题栏选择「设置 → 外观」可即时切换，重启后恢复上次选择。按 `F1` 可查看快捷键，在「帮助 → 关于」可查看版本。

1. 选择「文件 → 新建工程」。初始行为树带有一个「顺序」根节点。
2. 将节点库中的「成功」拖入画布，或双击节点库中的条目。点击根节点底部端口，再点击「成功」节点或它顶部的端口。
3. 选择「文件 → 保存工程」生成 `.btproj`。左侧「行为树」旁的加号可以在同一工程中添加新树，树列表的右键菜单提供重命名和删除。
4. 选择「导出 → 导出当前树」生成 JSON，或选择「导出 → 导出全部」为每棵树生成独立文件。点击校验问题可定位到相关树和节点。批量文件名包含树名和树 ID。

节点库按组合节点、装饰节点和叶子节点分组。顺序、选择和并行控制一个或多个子节点。取反、有限重复、强制成功、失败重试、超时和黑板守卫各接一个子节点。叶子节点包含条件、赋值、等待、成功、失败、自定义任务和子树引用。画布的连线编号表示组合节点的子节点执行顺序。并行节点按编号在每帧推进各分支。选中父节点后可在右侧调整顺序或断开连线。

「写入黑板」设置一个键的值，画布会显示 `alert ← true`。「比较黑板值」在属性面板选择值类型和运算符，画布会显示 `hpPercent < 30` 这样的条件。数值支持 `==`、`!=`、`>`、`>=`、`<`、`<=`，字符串和布尔值支持 `==`、`!=`。字符串值带引号，例如 `alert == "true"`。

使用画布上方的减号、加号或鼠标滚轮缩放，中键拖动画布，画布获得焦点时按 `F` 适应画布。使用 `Ctrl+Z` 和 `Ctrl+Y` 撤销、重做。属性输入框用回车或移开焦点提交。

从叶子节点库或画布空白处的右键菜单选择「运行子树…」，再选择同一工程里的目标树。选中调用节点后，可以在属性面板打开目标树，或为当前节点更换目标。一棵树可以在多处调用。删除目标树前，先处理所有调用它的节点。

在节点库的「叶子节点」分组中，点击「自定义节点… → 新建节点」设置显示名称、类型标识和参数默认值。点击「应用」后，从节点库将自定义节点拖入画布，再为每个实例设置参数。在 Unity 或 Cocos 游戏代码中实现节点逻辑，并用 `NodeRegistry` 注册同一类型标识。

## Unity 2022.3 LTS

将 [BehaviorTree.cs](sdk/BehaviorTree.cs) 和从编辑器导出的行为树 JSON 放进 Unity 的 `Assets`。把 JSON 资源挂到使用下面脚本的对象上，脚本文件名使用 `GuardBehaviour.cs`。

```csharp
using BehaviorTrees;
using UnityEngine;

public sealed class GuardBehaviour : MonoBehaviour
{
    [SerializeField] private TextAsset treeAsset;
    private BehaviorTree tree;

    private void Awake()
    {
        tree = BehaviorTree.Load(treeAsset.text);
        tree.Blackboard.Set("alert", true);
    }

    private void Update() => tree.Tick(Time.deltaTime);
    private void OnDisable() => tree?.Reset();
}
```

加载包含自定义任务的运行树时，把注册表作为第二个参数传入 `BehaviorTree.Load(treeAsset.text, registry)`。下方以类型标识为 `trainingMove` 的任务为例。运行中的任务被取消时会调用清理回调。

```csharp
var registry = new NodeRegistry();
registry.Register("trainingMove", args =>
{
    var target = (string)args["target"];
    var steps = (double)args["steps"];
    var dash = (bool)args["dash"];
    var frames = 0;
    return new ScriptNode(
        context =>
        {
            context.Blackboard.Set("movingTo", target);
            if (++frames < steps) return Status.Running;
            context.Blackboard.Remove("movingTo");
            context.Blackboard.Set("destination", target);
            context.Blackboard.Set("dashed", dash);
            return Status.Success;
        },
        context =>
        {
            context.Blackboard.Remove("movingTo");
            context.Blackboard.Set("moveCancelled", true);
        });
});
```

## Cocos Creator 3.8

将 [behavior-tree.ts](sdk/behavior-tree.ts) 和从编辑器导出的行为树 JSON 放进 Cocos 工程的 `assets`。在同目录添加组件脚本，并把 JSON 资源挂到组件的 `treeAsset` 属性上。

```typescript
import { _decorator, Component, JsonAsset } from 'cc';
import { BehaviorTree } from './behavior-tree';

const { ccclass, property } = _decorator;

@ccclass('GuardBehaviour')
export class GuardBehaviour extends Component {
    @property(JsonAsset)
    treeAsset: JsonAsset | null = null;

    private tree?: BehaviorTree;

    onLoad(): void {
        if (!this.treeAsset) throw new Error('缺少行为树 JSON 资源');
        this.tree = BehaviorTree.load(this.treeAsset.json);
        this.tree.blackboard.set('alert', true);
    }

    update(deltaTime: number): void { this.tree?.tick(deltaTime); }
    onDisable(): void { this.tree?.reset(); }
}
```

加载包含自定义任务的运行树时，从 SDK 引入 `NodeRegistry`，注册对应任务，再把注册表作为第二个参数传给 `BehaviorTree.load(this.treeAsset.json, registry)`。

```typescript
const registry = new NodeRegistry();
registry.register('trainingMove', (args) => {
    const { target, steps, dash } = args;
    let frames = 0;
    return {
        tick({ blackboard }) {
            if (typeof target !== 'string' || typeof steps !== 'number' || typeof dash !== 'boolean') return 'Failure';
            blackboard.set('movingTo', target);
            if (++frames < steps) return 'Running';
            blackboard.remove('movingTo');
            blackboard.set('destination', target);
            blackboard.set('dashed', dash);
            return 'Success';
        },
        abort({ blackboard }) {
            blackboard.remove('movingTo');
            blackboard.set('moveCancelled', true);
        },
    };
});
```

## 格式与运行语义

- 编辑器打开 `formatVersion` 为 2 的 `.btproj`。工程保存 `name`、`trees` 和 `tasks`，每棵树包含 `id`、`name`、`rootId` 和 `nodes`。`runSubtree` 节点用 `targetTreeId` 指向本工程中的目标树。项目可以保存待连接的节点。
- 运行树 JSON 使用 `formatVersion = 1`，其余顶层字段为 `treeId`、`name`、`rootId` 和 `nodes`。每个节点有 `id`、`type`、`children`、`args`。参数记录为 `{ "key": "seconds", "kind": "number", "value": "0.25" }`，`kind` 支持 `string`、`boolean`、`number`。布尔值文本为 `true` 或 `false`，数值使用小数点且必须有限。运行树上限为 10,000 个节点和 256 层。
- 子树在导出时展开，展开节点的 ID 以调用节点的 ID 为前缀。同一运行实例的各处调用共享黑板。任务节点导出为 `script:<类型标识>`，注册时使用编辑器中的类型标识。每次开始执行一个任务节点都会调用其工厂，工厂的闭包可跨帧保存该次执行的状态。
- `tick` 每帧接收非负秒数，返回 `Success`、`Failure` 或 `Running`。顺序和选择节点记住正在运行的子节点。并行节点按子节点顺序推进，任一失败即取消运行中的分支。等待在进入后的下一帧开始计时，零秒立即成功。有限重复每帧最多完成一次迭代，第一次失败即结束。
- 根节点返回终态后，下次 `tick` 从根重新开始。调用 `reset` 会清理节点运行状态并触发正在运行的脚本节点的取消回调，黑板值保留。每个加载实例各有自己的黑板，黑板值支持字符串、布尔和有限数值。
- 「比较黑板值」使用 `blackboardEquals` 节点类型。默认 `==` 沿用 `key` 和 `value` 两个参数。导出其他运算符时会附加 `operator` 字符串参数，需搭配新版 SDK。黑板缺键或值类型不匹配时，比较返回失败。
- 强制成功（`forceSuccess`）等待子节点结束，再返回成功。失败重试（`retry`）在子节点返回失败后的下一帧重新尝试，`attempts` 包含首次尝试且默认为 3。
- 超时（`timeout`）的 `seconds` 默认为 1，须为有限正数。从进入后的下一帧开始计时，到达时限时先取消子节点，再返回失败。黑板守卫（`blackboardGuard`）每次推进前比较 `key` 对应的黑板值与 `value` 的类型和值。缺键或不匹配时取消在运行的子节点并返回失败。父节点照常决定后续分支。
- 使用这四种装饰节点的导出 JSON 需搭配本次发布的 SDK。

## 源码构建和发布

在 Windows x64 上使用 .NET 10 SDK，从源码目录构建或启动。

```powershell
dotnet build .\BehaviorTreeEditor.csproj -c Release
dotnet run --project .\BehaviorTreeEditor.csproj
```

- `src/` 存放 WPF 编辑器源码，`src/themes/` 存放两套配色和控件样式。
- `sdk/` 存放 Unity C# 和 Cocos TypeScript SDK 源码。
- `tests/` 存放编辑器与两套 SDK 的验证源码，以及 Unity JSON 测试替身。
- `examples/learning/` 存放学习示例工程、导出 JSON 和两套 SDK 的示例代码。
- `scripts/` 存放验证和发布入口，`.build/` 存放临时校验文件。
- `dist/` 存放最新成功发布的 EXE、README 和随包 SDK。可以删除整个目录，下次发布会重新生成。

在 Windows x64 上双击工程根目录的 `build.bat`，按 `1` 发布自包含版，按 `2` 发布依赖运行时版。两种模式都生成 `dist\BehaviorTreeEditor.exe` 和随包文件。构建需要 .NET 10 SDK、Node.js 和本地 TypeScript 编译器。自包含版随包带运行时，依赖运行时版需要目标电脑安装 [.NET 10 Windows Desktop Runtime x64](https://dotnet.microsoft.com/download/dotnet/10.0)。

发布脚本将根目录的 SDK 复制到暂存包，并用内部测试数据验证编辑器和两套 SDK。全部通过后整体更新 `dist/`，失败时保留现有版本。可通过 `-Version` 指定 EXE 的版本号。

```powershell
.\build.bat -Mode SelfContained
.\build.bat -Mode FrameworkDependent
```

PowerShell 也可用 `.\scripts\publish.ps1 -Mode FrameworkDependent` 指定模式，省略 `-Mode` 时发布自包含版。

## 本地验证

```powershell
.\scripts\verify.ps1
.\scripts\verify.ps1 -TypeScriptCompiler 'D:\本地工具\typescript\lib\tsc.js'
```

验证脚本使用主工程的验证模式，并调用 .NET 10 SDK、Node.js 和本地 TypeScript 编译器。WPF 测试打开示例工程的副本，检查节点分类、分支编号、连线重排、历史记录、保存、双主题和导出错误定位。结果及 96、120 DPI 的离屏预览保存在 `.build/verify-*/`。两套 SDK 使用同一批导出 JSON，核对运行状态、取消回调、黑板、子树复用、实例隔离和格式错误。验证构建以 C# 8 检查 Unity SDK 源码，`JsonUtility` 由 `System.Text.Json` 替身提供。

修改 `examples/learning/` 中的示例工程后，运行 `.\scripts\verify.ps1 -RefreshFixtures` 更新用于比对的导出 JSON。
