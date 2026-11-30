using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace BehaviorTreeEditor;

internal sealed class ProjectDocument
{
    public int FormatVersion { get; set; } = ProjectFormat.Version;
    public string Name { get; set; } = "未命名工程";
    public List<TreeDocument> Trees { get; set; } = [];
    [JsonRequired]
    public List<TaskDefinition> Tasks { get; set; } = [];
}

internal sealed class TreeDocument
{
    public string Id { get; set; } = ProjectFormat.NewId();
    public string Name { get; set; } = "行为树";
    public string? RootId { get; set; }
    public List<GraphNode> Nodes { get; set; } = [];
}

internal sealed class GraphNode
{
    public string Id { get; set; } = ProjectFormat.NewId();
    public string Type { get; set; } = "";
    public string Label { get; set; } = "";
    public double X { get; set; }
    public double Y { get; set; }
    public List<string> Children { get; set; } = [];
    public List<NodeArg> Args { get; set; } = [];
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TargetTreeId { get; set; }
}

internal sealed class TaskDefinition
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public List<NodeArg> Parameters { get; set; } = [];
    public string Type => "script:" + Id;
}

internal sealed record NodeArg(string Key, string Kind, string Value);
internal sealed record BuiltIn(string Type, string Name, int Min, int Max, NodeArg[] Defaults);
internal sealed record Diagnostic(string TreeId, string? NodeId, string Message);
internal sealed record TreeExport(int FormatVersion, string TreeId, string Name, string RootId, List<ExportNode> Nodes);
internal sealed record ExportNode(string Id, string Type, List<string> Children, List<NodeArg> Args);
internal sealed record ExportResult(TreeExport? Tree, Diagnostic? Error);

internal static class ProjectFormat
{
    public const int Version = 2;
    public const string RunSubtree = "runSubtree";
    public const string BlackboardComparison = "blackboardEquals";
    public const string ComparisonOperatorKey = "operator";
    public const string DefaultComparisonOperator = "==";
    public const int MaxDepth = 256;
    public const int MaxNodes = 10000;
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        IgnoreReadOnlyProperties = true,
        PropertyNameCaseInsensitive = false
    };
    private static readonly JsonSerializerOptions HistoryJson = new(Json) { WriteIndented = false };
    private static readonly string[] EqualityOperators = [DefaultComparisonOperator, "!="];
    private static readonly string[] NumericOperators = [DefaultComparisonOperator, "!=", ">", ">=", "<", "<="];

    public static readonly BuiltIn[] BuiltIns =
    [
        new("sequence", "顺序", 1, int.MaxValue, []),
        new("selector", "选择", 1, int.MaxValue, []),
        new("parallel", "并行", 1, int.MaxValue, []),
        new("invert", "取反", 1, 1, []),
        new("repeat", "有限重复", 1, 1, [new("count", "number", "2")]),
        new("forceSuccess", "强制成功", 1, 1, []),
        new("retry", "失败重试", 1, 1, [new("attempts", "number", "3")]),
        new("timeout", "超时", 1, 1, [new("seconds", "number", "1")]),
        new("blackboardGuard", "黑板守卫", 1, 1, [new("key", "string", "flag"), new("value", "boolean", "true")]),
        new("wait", "等待", 0, 0, [new("seconds", "number", "1")]),
        new("success", "成功", 0, 0, []),
        new("failure", "失败", 0, 0, []),
        new("blackboardSet", "写入黑板", 0, 0, [new("key", "string", "flag"), new("value", "boolean", "true")]),
        new(BlackboardComparison, "比较黑板值", 0, 0, [new("key", "string", "flag"), new("value", "boolean", "true")]),
        new(RunSubtree, "运行子树", 0, 0, [])
    ];

    public static string NewId() => Guid.NewGuid().ToString("N");
    public static bool Identifier(string value) => Regex.IsMatch(value, @"\A[A-Za-z][A-Za-z0-9_.-]*\z", RegexOptions.CultureInvariant);
    private static bool DocumentId(string? value) => !string.IsNullOrEmpty(value) &&
        Regex.IsMatch(value, @"\A[A-Za-z0-9_.-]+\z", RegexOptions.CultureInvariant);
    public static BuiltIn? BuiltInFor(string type) => BuiltIns.FirstOrDefault(item => item.Type == type);
    public static TaskDefinition? TaskFor(ProjectDocument project, string type) => project.Tasks.FirstOrDefault(item => item.Type == type);
    public static string TypeName(ProjectDocument project, string type) =>
        BuiltInFor(type)?.Name ?? TaskFor(project, type)?.Name ?? type;
    public static string NodeName(ProjectDocument project, GraphNode node) =>
        string.IsNullOrWhiteSpace(node.Label) ? TypeName(project, node.Type) : node.Label;

    public static string Encode(ProjectDocument project) => JsonSerializer.Serialize(project, Json);
    public static byte[] EncodeHistory(ProjectDocument project) => JsonSerializer.SerializeToUtf8Bytes(project, HistoryJson);

    public static ProjectDocument Decode(string json)
    {
        using var header = JsonDocument.Parse(json);
        return Decode(header.RootElement);
    }

    public static ProjectDocument Decode(ReadOnlyMemory<byte> json)
    {
        using var header = JsonDocument.Parse(json);
        return Decode(header.RootElement);
    }

    private static ProjectDocument Decode(JsonElement document)
    {
        if (document.ValueKind != JsonValueKind.Object ||
            !document.TryGetProperty("formatVersion", out var version) ||
            version.ValueKind != JsonValueKind.Number || !version.TryGetInt32(out var numericVersion))
            throw new InvalidDataException("工程文件缺少有效的版本号。");
        if (numericVersion != Version)
            throw new InvalidDataException($"不支持工程格式 v{numericVersion}。当前编辑器使用 v{Version} 工程。");
        var project = document.Deserialize<ProjectDocument>(Json);
        if (project is null || project.Trees is null || project.Tasks is null || project.Name is null)
            throw new InvalidDataException("工程数据不完整。");
        if (project.Trees.Any(tree => tree is null || !DocumentId(tree.Id) || tree.Name is null || tree.Nodes is null) ||
            project.Trees.Select(tree => tree.Id).Distinct(StringComparer.Ordinal).Count() != project.Trees.Count)
            throw new InvalidDataException("工程中的树数据无效或标识重复。");
        foreach (var tree in project.Trees)
        {
            if (tree.Nodes.Any(node => node is null || !DocumentId(node.Id) || string.IsNullOrWhiteSpace(node.Type) ||
                node.Label is null || node.Children is null || node.Children.Any(id => !DocumentId(id)) ||
                !double.IsFinite(node.X) || !double.IsFinite(node.Y) || !ValidArgRecords(node.Args)) ||
                tree.Nodes.Select(node => node.Id).Distinct(StringComparer.Ordinal).Count() != tree.Nodes.Count)
                throw new InvalidDataException($"树「{tree.Name}」中的节点数据无效或标识重复。");
            if (tree.Nodes.Any(node => node.Type == RunSubtree ? !DocumentId(node.TargetTreeId) : node.TargetTreeId is not null))
                throw new InvalidDataException($"树「{tree.Name}」中的子树目标标识无效。");
        }
        if (project.Tasks.Any(node => node is null || string.IsNullOrEmpty(node.Id) || !Identifier(node.Id) ||
             string.IsNullOrWhiteSpace(node.Name) || !ValidArgRecords(node.Parameters) ||
             node.Parameters.Any(arg => !Identifier(arg.Key) || !ValidValue(arg))) ||
            project.Tasks.Select(node => node.Id).Distinct(StringComparer.Ordinal).Count() != project.Tasks.Count)
            throw new InvalidDataException("任务定义无效或类型标识重复。");
        return project;
    }

    public static TreeDocument[] SubtreeTargets(ProjectDocument project, TreeDocument source)
    {
        var callers = (from tree in project.Trees
                       from node in tree.Nodes
                       where node.Type == RunSubtree && node.TargetTreeId is not null
                       select (Target: node.TargetTreeId!, Caller: tree.Id))
            .ToLookup(edge => edge.Target, edge => edge.Caller, StringComparer.Ordinal);
        var excluded = new HashSet<string>(StringComparer.Ordinal) { source.Id };
        var pending = new Stack<string>();
        pending.Push(source.Id);
        while (pending.TryPop(out var id))
            foreach (var caller in callers[id])
                if (excluded.Add(caller)) pending.Push(caller);
        return project.Trees.Where(tree => !excluded.Contains(tree.Id)).ToArray();
    }

    private static bool ValidArgRecords(List<NodeArg>? args) => args is not null &&
        args.All(arg => arg is not null && arg.Key is not null && arg.Kind is not null && arg.Value is not null) &&
        args.Select(arg => arg.Key).Distinct(StringComparer.Ordinal).Count() == args.Count;

    public static bool TryNumber(string text, out double number)
    {
        number = 0;
        return Regex.IsMatch(text, @"\A[+-]?(?:[0-9]+(?:\.[0-9]*)?|\.[0-9]+)(?:[eE][+-]?[0-9]+)?\z", RegexOptions.CultureInvariant)
            && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out number) && double.IsFinite(number);
    }

    public static bool ValidValue(NodeArg arg) => arg.Kind switch
    {
        "string" => true,
        "boolean" => arg.Value is "true" or "false",
        "number" => TryNumber(arg.Value, out _),
        _ => false
    };

    public static bool UsesBlackboardValue(string type) => type is "blackboardSet" or BlackboardComparison or "blackboardGuard";

    public static string[] ComparisonOperators(string kind) => kind == "number" ? NumericOperators : EqualityOperators;

    public static string ComparisonOperator(GraphNode node) => node.Type == BlackboardComparison
        ? node.Args.Find(arg => arg.Key == ComparisonOperatorKey)?.Value ?? DefaultComparisonOperator
        : DefaultComparisonOperator;

    public static string ParameterName(string type, string key) => key switch
    {
        "seconds" when type == "timeout" => "超时秒数",
        "seconds" => "等待秒数",
        "count" => "重复次数",
        "attempts" => "最多尝试次数",
        "key" => "黑板键",
        "value" => "值",
        _ => key
    };

    public static void WriteFile(string path, string contents)
    {
        var fullPath = Path.GetFullPath(path);
        var temporary = Path.Combine(Path.GetDirectoryName(fullPath)!, $".{NewId()}.tmp");
        try
        {
            File.WriteAllText(temporary, contents, new UTF8Encoding(false, true));
            File.Move(temporary, fullPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary))
                File.Delete(temporary);
        }
    }

    public static string ExportFileName(TreeDocument tree)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var safe = new string(tree.Name.Select(ch => invalid.Contains(ch) ? '_' : ch).ToArray()).Trim().TrimEnd('.');
        if (safe.Length == 0) safe = "行为树";
        if (safe.Length > 72)
            safe = safe[..(char.IsHighSurrogate(safe[71]) ? 71 : 72)];
        if (Regex.IsMatch(safe, @"\A(?:CON|PRN|AUX|NUL|COM[1-9¹²³]|LPT[1-9¹²³])\s*\.",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            safe = "_" + safe;
        return $"{safe}-{tree.Id}.json";
    }

    public static ProjectDocument NewProject()
    {
        var root = new GraphNode { Type = "sequence", X = 320, Y = 90 };
        return new ProjectDocument
        {
            Trees = [new TreeDocument { Name = "主行为树", RootId = root.Id, Nodes = [root] }]
        };
    }
}

internal sealed class TreeExporter(ProjectDocument project)
{
    private sealed class InvalidTree(Diagnostic diagnostic) : Exception(diagnostic.Message)
    {
        public Diagnostic Diagnostic { get; } = diagnostic;
    }

    private readonly Dictionary<string, Dictionary<string, GraphNode>> validated = new(StringComparer.Ordinal);

    public ExportResult Export(TreeDocument tree)
    {
        try
        {
            var nodes = new List<ExportNode>();
            var root = Expand(tree, tree.RootId, "", new HashSet<string>(StringComparer.Ordinal) { tree.Id }, nodes, 1);
            return new(new TreeExport(1, tree.Id, tree.Name, root, nodes), null);
        }
        catch (InvalidTree error)
        {
            return new(null, error.Diagnostic);
        }
    }

    private static InvalidTree Fault(TreeDocument tree, GraphNode? node, string message) =>
        new(new Diagnostic(tree.Id, node?.Id, $"{tree.Name} · {(node is null ? "" : $"{(node.Label.Length > 0 ? node.Label : node.Type)} [{node.Id}] · ")}{message}"));

    private Dictionary<string, GraphNode> Validate(TreeDocument tree)
    {
        if (validated.TryGetValue(tree.Id, out var graph))
            return graph;
        if (tree.Nodes.Count > ProjectFormat.MaxNodes)
            throw Fault(tree, null, $"单棵运行树最多包含 {ProjectFormat.MaxNodes} 个节点。");
        graph = tree.Nodes.ToDictionary(node => node.Id, StringComparer.Ordinal);
        if (tree.RootId is null || !graph.TryGetValue(tree.RootId, out var root))
            throw Fault(tree, null, "请设置根节点。");

        var parent = new HashSet<string>(StringComparer.Ordinal);
        foreach (var node in tree.Nodes)
        {
            var builtin = ProjectFormat.BuiltInFor(node.Type);
            var task = ProjectFormat.TaskFor(project, node.Type);
            if (builtin is null && task is null)
                throw Fault(tree, node, "节点类型未定义。");
            var min = builtin?.Min ?? 0;
            var max = builtin?.Max ?? 0;
            if (node.Children.Count < min || node.Children.Count > max)
                throw Fault(tree, node, min == max ? $"需要 {min} 个子节点。" : $"至少需要 {min} 个子节点。");
            foreach (var child in node.Children)
            {
                if (!graph.ContainsKey(child))
                    throw Fault(tree, node, $"找不到子节点 {child}。");
                if (child == root.Id || !parent.Add(child))
                    throw Fault(tree, graph[child], child == root.Id ? "根节点不能有父节点。" : "节点只能有一个父节点。");
            }
            ValidateArgs(tree, node, builtin?.Defaults ?? task!.Parameters.ToArray());
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Stack<GraphNode>();
        pending.Push(root);
        while (pending.TryPop(out var node))
        {
            if (!seen.Add(node.Id))
                throw Fault(tree, node, "节点连线包含循环。");
            foreach (var child in node.Children)
                pending.Push(graph[child]);
        }
        if (seen.Count != graph.Count)
            throw Fault(tree, tree.Nodes.First(node => !seen.Contains(node.Id)), "节点未连接到根节点，或位于断开的循环中。");
        validated.Add(tree.Id, graph);
        return graph;
    }

    private static void ValidateArgs(TreeDocument tree, GraphNode node, IReadOnlyList<NodeArg> schema)
    {
        var comparison = node.Type == ProjectFormat.BlackboardComparison
            ? node.Args.Find(arg => arg.Key == ProjectFormat.ComparisonOperatorKey)
            : null;
        if (node.Args.Count != schema.Count + (comparison is null ? 0 : 1))
            throw Fault(tree, node, "节点参数与定义不匹配。");
        foreach (var expected in schema)
        {
            var actual = node.Args.Find(arg => arg.Key == expected.Key);
            var flexible = ProjectFormat.UsesBlackboardValue(node.Type) && expected.Key == "value";
            if (actual is null || (!flexible && actual.Kind != expected.Kind) || !ProjectFormat.ValidValue(actual))
                throw Fault(tree, node, $"参数「{expected.Key}」的值或类型无效。");
        }
        if (ProjectFormat.UsesBlackboardValue(node.Type))
        {
            if (string.IsNullOrWhiteSpace(node.Args.First(arg => arg.Key == "key").Value))
                throw Fault(tree, node, "黑板键不能为空。");
        }
        if (comparison is not null && (comparison.Kind != "string" ||
            !ProjectFormat.ComparisonOperators(node.Args.First(arg => arg.Key == "value").Kind).Contains(comparison.Value)))
            throw Fault(tree, node, "比较运算符与值类型不匹配。");
        if (node.Type is "repeat" or "wait" or "retry" or "timeout")
        {
            ProjectFormat.TryNumber(node.Args[0].Value, out var number);
            if (node.Type == "wait" && number < 0)
                throw Fault(tree, node, "等待秒数应为非负数。");
            if (node.Type == "timeout" && number <= 0)
                throw Fault(tree, node, "超时秒数应大于零。");
            if ((node.Type is "repeat" or "retry") && (number < 1 || number > int.MaxValue || number != Math.Truncate(number)))
                throw Fault(tree, node, $"{ProjectFormat.ParameterName(node.Type, node.Args[0].Key)}应为 1 到 {int.MaxValue} 的整数。");
        }
    }

    private string Expand(TreeDocument tree, string? nodeId, string prefix, HashSet<string> dependencies,
        List<ExportNode> output, int depth)
    {
        var node = Validate(tree)[nodeId!];
        if (depth > ProjectFormat.MaxDepth)
            throw Fault(tree, node, $"展开后的节点深度超过 {ProjectFormat.MaxDepth}。");

        List<string>? entered = null;
        StringBuilder? expandedPrefix = null;
        try
        {
            // A call contributes to the exported ID and dependency scope. Its target occupies the same level.
            while (node.Type == ProjectFormat.RunSubtree)
            {
                var target = project.Trees.Find(item => item.Id == node.TargetTreeId);
                if (target is null)
                    throw Fault(tree, node, "找不到引用的子树。");
                if (!dependencies.Add(target.Id))
                    throw Fault(tree, node, $"子树引用形成循环，目标为「{target.Name}」。");
                (entered ??= []).Add(target.Id);
                (expandedPrefix ??= new StringBuilder(prefix)).Append(node.Id).Append('/');
                tree = target;
                node = Validate(tree)[tree.RootId!];
            }

            if (output.Count == ProjectFormat.MaxNodes)
                throw Fault(tree, node, $"展开后的节点数量超过 {ProjectFormat.MaxNodes}。");
            prefix = expandedPrefix?.ToString() ?? prefix;
            var id = prefix + node.Id;
            var children = new List<string>();
            var args = node.Args;
            if (node.Type == ProjectFormat.BlackboardComparison && args.Any(arg =>
                arg.Key == ProjectFormat.ComparisonOperatorKey && arg.Value == ProjectFormat.DefaultComparisonOperator))
                args = args.Where(arg => arg.Key != ProjectFormat.ComparisonOperatorKey).ToList();
            output.Add(new ExportNode(id, node.Type, children, args));
            foreach (var child in node.Children)
                children.Add(Expand(tree, child, prefix, dependencies, output, depth + 1));
            return id;
        }
        finally
        {
            if (entered is not null)
                foreach (var targetId in entered)
                    dependencies.Remove(targetId);
        }
    }
}
