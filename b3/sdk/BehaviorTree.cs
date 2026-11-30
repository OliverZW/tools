#nullable enable
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.RegularExpressions;
using UnityEngine;

namespace BehaviorTrees
{
    public enum Status { Success, Failure, Running }

    public sealed class Blackboard
    {
        private readonly Dictionary<string, object> values = new Dictionary<string, object>(StringComparer.Ordinal);

        public object? Get(string key) => values.TryGetValue(key, out var value) ? value : null;
        public bool Remove(string key) => values.Remove(key);
        public void Set(string key, string value) => SetValue(key, value);
        public void Set(string key, bool value) => SetValue(key, value);
        public void Set(string key, double value) => SetValue(key, value);

        internal void SetValue(string key, object value)
        {
            if (string.IsNullOrWhiteSpace(key))
                throw new ArgumentException("Blackboard keys must be nonempty.", nameof(key));
            if (!(value is string || value is bool || (value is double number && BehaviorTree.IsFinite(number))))
                throw new ArgumentException("Blackboard values must be strings, booleans or finite numbers.", nameof(value));
            values[key] = value;
        }
    }

    public sealed class TickContext
    {
        public Blackboard Blackboard { get; }
        public string NodeId { get; }
        public double DeltaSeconds { get; }

        internal TickContext(Blackboard blackboard, string nodeId, double deltaSeconds)
        {
            Blackboard = blackboard;
            NodeId = nodeId;
            DeltaSeconds = deltaSeconds;
        }
    }

    public sealed class ScriptNode
    {
        internal Func<TickContext, Status> Tick { get; }
        internal Action<TickContext>? Abort { get; }

        public ScriptNode(Func<TickContext, Status> tick, Action<TickContext>? abort = null)
        {
            Tick = tick ?? throw new ArgumentNullException(nameof(tick));
            Abort = abort;
        }
    }

    public sealed class NodeRegistry
    {
        private readonly Dictionary<string, Func<IReadOnlyDictionary<string, object>, ScriptNode>> factories =
            new Dictionary<string, Func<IReadOnlyDictionary<string, object>, ScriptNode>>(StringComparer.Ordinal);

        public void Register(string typeId, Func<IReadOnlyDictionary<string, object>, ScriptNode> factory)
        {
            if (!BehaviorTree.ValidScriptId(typeId))
                throw new ArgumentException("Use the custom type ID shown by the editor, without the script: prefix.", nameof(typeId));
            if (factory is null)
                throw new ArgumentNullException(nameof(factory));
            if (factories.ContainsKey(typeId))
                throw new ArgumentException($"Node type '{typeId}' is already registered.", nameof(typeId));
            factories.Add(typeId, factory);
        }

        internal Func<IReadOnlyDictionary<string, object>, ScriptNode>? Find(string id) =>
            factories.TryGetValue(id, out var factory) ? factory : null;
    }

    public sealed class BehaviorTree
    {
        private const int MaxDepth = 256;
        private const int MaxNodes = 10000;
        private const string ScriptPrefix = "script:";
        private static readonly Regex ScriptId = new Regex(@"\A[A-Za-z][A-Za-z0-9_.-]*\z", RegexOptions.CultureInvariant);
        private static readonly Regex NumberText = new Regex(@"\A[+-]?(?:[0-9]+(?:\.[0-9]*)?|\.[0-9]+)(?:[eE][+-]?[0-9]+)?\z",
            RegexOptions.CultureInvariant);

        [Serializable]
        private sealed class TreeData
        {
            public int formatVersion = 0;
            public string treeId = null!;
            public string name = null!;
            public string rootId = null!;
            public NodeData[] nodes = null!;
        }

        [Serializable]
        private sealed class NodeData
        {
            public string id = null!;
            public string type = null!;
            public string[] children = null!;
            public ArgData[] args = null!;
        }

        [Serializable]
        private sealed class ArgData
        {
            public string key = null!;
            public string kind = null!;
            public string value = null!;
        }

        private readonly Node root;
        private bool busy;
        public string Id { get; }
        public string Name { get; }
        public Blackboard Blackboard { get; } = new Blackboard();

        private BehaviorTree(TreeData data, Node rootNode)
        {
            Id = data.treeId;
            Name = data.name;
            root = rootNode;
        }

        public static BehaviorTree Load(string json, NodeRegistry? registry = null)
        {
            if (string.IsNullOrWhiteSpace(json))
                throw new FormatException("The behavior tree JSON is empty.");
            var data = JsonUtility.FromJson<TreeData>(json);
            if (data is null || data.formatVersion != 1)
                throw new FormatException("Unsupported behavior tree formatVersion. Expected 1.");
            if (string.IsNullOrWhiteSpace(data.treeId) || data.name is null || string.IsNullOrWhiteSpace(data.rootId) ||
                data.nodes is null || data.nodes.Length == 0 || data.nodes.Length > MaxNodes)
                throw new FormatException("Invalid tree header or node count.");

            var index = new Dictionary<string, Node>(StringComparer.Ordinal);
            var parents = new HashSet<string>(StringComparer.Ordinal);
            foreach (var entry in data.nodes)
            {
                if (entry is null || string.IsNullOrWhiteSpace(entry.id) || string.IsNullOrWhiteSpace(entry.type) ||
                    entry.children is null || entry.args is null)
                    throw new FormatException("Incomplete node record.");
                if (index.ContainsKey(entry.id))
                    throw Invalid(entry, "Duplicate node ID.");
                var args = ParseArgs(entry);
                var factory = ValidateNode(entry, args, registry);
                index.Add(entry.id, new Node(entry, args, factory));
            }
            if (!index.TryGetValue(data.rootId, out var rootNode))
                throw new FormatException($"Root node '{data.rootId}' was not found.");
            foreach (var node in index.Values)
            {
                foreach (var id in node.Data.children)
                {
                    if (string.IsNullOrWhiteSpace(id) || !index.TryGetValue(id, out var child))
                        throw Invalid(node.Data, $"Unknown child '{id}'.");
                    if (id == data.rootId || !parents.Add(id))
                        throw Invalid(child.Data, id == data.rootId ? "The root cannot have a parent." : "Nodes must have one parent.");
                    node.Children.Add(child);
                }
            }

            var seen = new HashSet<string>(StringComparer.Ordinal);
            Visit(rootNode, seen, 1);
            if (seen.Count != index.Count)
                throw new FormatException("The tree contains disconnected nodes or a disconnected cycle.");
            return new BehaviorTree(data, rootNode);
        }

        private static void Visit(Node node, HashSet<string> seen, int depth)
        {
            if (depth > MaxDepth || !seen.Add(node.Data.id))
                throw Invalid(node.Data, "Cycle detected or maximum tree depth exceeded.");
            foreach (var child in node.Children)
                Visit(child, seen, depth + 1);
        }

        private static Dictionary<string, object> ParseArgs(NodeData node)
        {
            var args = new Dictionary<string, object>(StringComparer.Ordinal);
            foreach (var arg in node.args)
            {
                if (arg is null || string.IsNullOrWhiteSpace(arg.key) || arg.value is null || args.ContainsKey(arg.key))
                    throw Invalid(node, "Invalid or duplicate argument.");
                switch (arg.kind)
                {
                    case "string":
                        args.Add(arg.key, arg.value);
                        break;
                    case "boolean" when arg.value == "true" || arg.value == "false":
                        args.Add(arg.key, arg.value == "true");
                        break;
                    case "number" when NumberText.IsMatch(arg.value) &&
                        double.TryParse(arg.value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && IsFinite(number):
                        args.Add(arg.key, number);
                        break;
                    default:
                        throw Invalid(node, $"Invalid value or type for argument '{arg.key}'.");
                }
            }
            return args;
        }

        private static Func<IReadOnlyDictionary<string, object>, ScriptNode>? ValidateNode(NodeData node,
            Dictionary<string, object> args, NodeRegistry? registry)
        {
            int count = node.children.Length;
            bool valid;
            switch (node.type)
            {
                case "sequence":
                case "selector":
                case "parallel":
                    valid = count > 0 && args.Count == 0;
                    break;
                case "invert":
                case "forceSuccess":
                    valid = count == 1 && args.Count == 0;
                    break;
                case "repeat":
                case "retry":
                    valid = count == 1 && args.Count == 1 && args.TryGetValue(node.type == "retry" ? "attempts" : "count", out var limit) &&
                        limit is double times && times >= 1 && times <= int.MaxValue && times == Math.Truncate(times);
                    break;
                case "wait":
                case "timeout":
                    bool timeout = node.type == "timeout";
                    valid = count == (timeout ? 1 : 0) && args.Count == 1 && args.TryGetValue("seconds", out var duration) &&
                        duration is double seconds && (timeout ? seconds > 0 : seconds >= 0);
                    break;
                case "success":
                case "failure":
                    valid = count == 0 && args.Count == 0;
                    break;
                case "blackboardSet":
                case "blackboardEquals":
                case "blackboardGuard":
                    valid = count == (node.type == "blackboardGuard" ? 1 : 0) && args.TryGetValue("key", out var key) &&
                        key is string text && !string.IsNullOrWhiteSpace(text) && args.TryGetValue("value", out var expected) &&
                        (args.Count == 2 || (node.type == "blackboardEquals" && args.Count == 3 &&
                            args.TryGetValue("operator", out var operation) && ValidComparisonOperator(operation, expected)));
                    break;
                default:
                    if (!node.type.StartsWith(ScriptPrefix, StringComparison.Ordinal) ||
                        !ValidScriptId(node.type.Substring(ScriptPrefix.Length)))
                        throw Invalid(node, "Unknown node type.");
                    if (count != 0)
                        throw Invalid(node, "Script nodes cannot have children.");
                    return registry?.Find(node.type.Substring(ScriptPrefix.Length)) ??
                        throw Invalid(node, "The script node type is not registered.");
            }
            if (!valid)
                throw Invalid(node, "Invalid child count or arguments.");
            return null;
        }

        private static bool ValidComparisonOperator(object operation, object expected) => operation switch
        {
            "==" => true,
            "!=" => true,
            ">" => expected is double,
            ">=" => expected is double,
            "<" => expected is double,
            "<=" => expected is double,
            _ => false
        };

        private static bool CompareBlackboardValues(object? actual, object expected, string operation)
        {
            if (actual is null || actual.GetType() != expected.GetType()) return false;
            return operation switch
            {
                "==" => Equals(actual, expected),
                "!=" => !Equals(actual, expected),
                ">" => (double)actual > (double)expected,
                ">=" => (double)actual >= (double)expected,
                "<" => (double)actual < (double)expected,
                "<=" => (double)actual <= (double)expected,
                _ => false
            };
        }

        private static FormatException Invalid(NodeData node, string detail) =>
            new FormatException($"Node '{node.id}' ({node.type}): {detail}");

        internal static bool IsFinite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);
        internal static bool ValidScriptId(string? value) => value != null && ScriptId.IsMatch(value);

        public Status Tick(double deltaSeconds)
        {
            if (!IsFinite(deltaSeconds) || deltaSeconds < 0)
                throw new ArgumentOutOfRangeException(nameof(deltaSeconds), "Delta time must be finite and nonnegative.");
            Enter();
            try
            {
                return root.Step(Blackboard, deltaSeconds);
            }
            catch (Exception failure)
            {
                try { root.Cancel(Blackboard); }
                catch (Exception cleanup) { throw new AggregateException(failure, cleanup); }
                throw;
            }
            finally { busy = false; }
        }

        public void Reset()
        {
            Enter();
            try { root.Cancel(Blackboard); }
            finally { busy = false; }
        }

        private void Enter()
        {
            if (busy)
                throw new InvalidOperationException("Tick and Reset cannot run recursively on the same tree.");
            busy = true;
        }

        private sealed class Node
        {
            public NodeData Data { get; }
            public List<Node> Children { get; } = new List<Node>();
            private readonly IReadOnlyDictionary<string, object> args;
            private readonly Func<IReadOnlyDictionary<string, object>, ScriptNode>? factory;
            private ScriptNode? script;
            private bool active;
            private int cursor;
            private double elapsed;
            private bool[]? completed;

            public Node(NodeData data, Dictionary<string, object> arguments,
                Func<IReadOnlyDictionary<string, object>, ScriptNode>? factory)
            {
                Data = data;
                args = new ReadOnlyDictionary<string, object>(arguments);
                this.factory = factory;
            }

            public Status Step(Blackboard board, double delta)
            {
                bool entering = !active;
                active = true;
                Status result;
                switch (Data.type)
                {
                    case "sequence":
                        result = Ordered(board, delta, Status.Failure, Status.Success);
                        break;
                    case "selector":
                        result = Ordered(board, delta, Status.Success, Status.Failure);
                        break;
                    case "parallel":
                        result = Parallel(board, delta);
                        break;
                    case "invert":
                        var child = Children[0].Step(board, delta);
                        result = child == Status.Success ? Status.Failure : child == Status.Failure ? Status.Success : Status.Running;
                        break;
                    case "repeat":
                        result = Children[0].Step(board, delta);
                        if (result == Status.Success && ++cursor < (double)args["count"])
                            result = Status.Running;
                        break;
                    case "forceSuccess":
                        result = Children[0].Step(board, delta) == Status.Running ? Status.Running : Status.Success;
                        break;
                    case "retry":
                        result = Children[0].Step(board, delta);
                        if (result == Status.Failure && ++cursor < (double)args["attempts"])
                            result = Status.Running;
                        break;
                    case "timeout":
                        if (!entering) elapsed += delta;
                        if (elapsed >= (double)args["seconds"])
                        {
                            Children[0].Cancel(board);
                            result = Status.Failure;
                        }
                        else
                            result = Children[0].Step(board, delta);
                        break;
                    case "blackboardGuard":
                        if (Equals(board.Get((string)args["key"]), args["value"]))
                            result = Children[0].Step(board, delta);
                        else
                        {
                            Children[0].Cancel(board);
                            result = Status.Failure;
                        }
                        break;
                    case "wait":
                        if (!entering) elapsed += delta;
                        result = elapsed >= (double)args["seconds"] ? Status.Success : Status.Running;
                        break;
                    case "success":
                        result = Status.Success;
                        break;
                    case "failure":
                        result = Status.Failure;
                        break;
                    case "blackboardSet":
                        board.SetValue((string)args["key"], args["value"]);
                        result = Status.Success;
                        break;
                    case "blackboardEquals":
                        var operation = args.TryGetValue("operator", out var configured) ? (string)configured : "==";
                        result = CompareBlackboardValues(board.Get((string)args["key"]), args["value"], operation)
                            ? Status.Success : Status.Failure;
                        break;
                    default:
                        result = StepScript(board, delta);
                        break;
                }
                if (result != Status.Running)
                    Clear();
                return result;
            }

            private Status StepScript(Blackboard board, double delta)
            {
                try
                {
                    script ??= factory!(args) ?? throw new InvalidOperationException("Factory returned null.");
                    var status = script.Tick(new TickContext(board, Data.id, delta));
                    if (status != Status.Success && status != Status.Failure && status != Status.Running)
                        throw new InvalidOperationException("Script returned an invalid status.");
                    return status;
                }
                catch (Exception error)
                {
                    throw new InvalidOperationException($"Node '{Data.id}' ({Data.type}) failed during Tick.", error);
                }
            }

            private Status Ordered(Blackboard board, double delta, Status stop, Status exhausted)
            {
                while (cursor < Children.Count)
                {
                    var status = Children[cursor].Step(board, delta);
                    if (status == stop || status == Status.Running)
                        return status;
                    cursor++;
                }
                return exhausted;
            }

            private Status Parallel(Blackboard board, double delta)
            {
                completed ??= new bool[Children.Count];
                bool waiting = false;
                for (int i = 0; i < Children.Count; i++)
                {
                    if (completed[i]) continue;
                    var status = Children[i].Step(board, delta);
                    if (status == Status.Failure)
                    {
                        CancelChildren(board);
                        return Status.Failure;
                    }
                    completed[i] = status == Status.Success;
                    waiting |= status == Status.Running;
                }
                return waiting ? Status.Running : Status.Success;
            }

            public void Cancel(Blackboard board)
            {
                if (!active) return;
                var abort = script?.Abort;
                Clear();
                CancelChildren(board);
                if (abort is null) return;
                try { abort(new TickContext(board, Data.id, 0)); }
                catch (Exception error)
                {
                    throw new InvalidOperationException($"Node '{Data.id}' ({Data.type}) failed during Abort.", error);
                }
            }

            private void CancelChildren(Blackboard board)
            {
                List<Exception>? errors = null;
                foreach (var child in Children)
                {
                    try { child.Cancel(board); }
                    catch (Exception error) { (errors ??= new List<Exception>()).Add(error); }
                }
                if (errors != null)
                    throw new AggregateException("Failed to abort behavior tree nodes.", errors);
            }

            private void Clear()
            {
                active = false;
                cursor = 0;
                elapsed = 0;
                script = null;
                completed = null;
            }
        }
    }
}
