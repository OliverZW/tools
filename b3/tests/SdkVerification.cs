using System.IO;
using System.Text.Json;
using BehaviorTreeEditor;
using BehaviorTrees;
using BehaviorTrees.Examples;

internal static class SdkVerification
{
    public static void Run(string[] args)
    {
        if (args.Length is < 2 or > 3)
            throw new ArgumentException("Expected the learning project path, fixture directory and optional lesson export directory.");

        var learningPath = args[0];
        var output = args[1];
        var exampleJsonDirectory = args.Length == 3 ? args[2] : null;
        Directory.CreateDirectory(output);
        if (exampleJsonDirectory is not null) Directory.CreateDirectory(exampleJsonDirectory);

        var project = ProjectFormat.Decode(File.ReadAllText(learningPath));
        Check(project.FormatVersion == 2, "The learning project uses project format v2");
        Reject(() => ProjectFormat.Decode("""{"formatVersion":1,"name":"旧工程","trees":[],"customNodes":[]}"""), "不支持工程格式 v1");
        var original = ProjectFormat.Encode(project);
        Check(ProjectFormat.Encode(ProjectFormat.Decode(original)) == original, "Project round trip");
        var roundTripPath = Path.Combine(output, "round-trip.btproj");
        ProjectFormat.WriteFile(roundTripPath, original);
        Check(ProjectFormat.Encode(ProjectFormat.Decode(File.ReadAllText(roundTripPath))) == original, "Save and reopen");
        var draftPath = Path.Combine(output, "draft.btproj");
        ProjectFormat.WriteFile(draftPath, ProjectFormat.Encode(ProjectFormat.NewProject()));
        var draft = ProjectFormat.Decode(File.ReadAllText(draftPath));
        Check(draft.Trees.Count == 1 && new TreeExporter(draft).Export(draft.Trees[0]).Error?.NodeId == draft.Trees[0].RootId,
            "Save and reopen an unfinished project, then diagnose its incomplete root");

        var exporter = new TreeExporter(project);
        var exported = new Dictionary<string, TreeExport>();
        var nodeTypes = project.Trees.SelectMany(tree => tree.Nodes).Select(node => node.Type).ToHashSet(StringComparer.Ordinal);
        Check(ProjectFormat.BuiltIns.All(type => nodeTypes.Contains(type.Type)) &&
            project.Tasks.Count == 1 && project.Tasks.All(task => nodeTypes.Contains(task.Type)),
            "The learning project uses every built-in node and its custom task");
        var savedLessonDirectory = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(learningPath))!, "json");
        foreach (var tree in project.Trees)
        {
            var result = exporter.Export(tree);
            var definition = result.Tree ?? throw new Exception(result.Error?.Message);
            exported.Add(tree.Id, definition);
            var text = Encode(definition);
            var fileName = tree.Id + ".json";
            ProjectFormat.WriteFile(Path.Combine(output, fileName), text);
            if (exampleJsonDirectory is not null)
                ProjectFormat.WriteFile(Path.Combine(exampleJsonDirectory, fileName), text);
            else
                Check(File.ReadAllText(Path.Combine(savedLessonDirectory, fileName)) == text, $"Checked-in lesson export {fileName}");
        }
        Check(exported.Count == 6, "Batch export");
        var scans = exported["lesson-02"];
        Check(scans.Nodes.Where(node => node.Type == "wait").Select(node => node.Id)
            .SequenceEqual(["scan-a/wait", "scan-b/wait"]), "Stable and distinct subtree node IDs");
        var reopened = ProjectFormat.Decode(File.ReadAllText(roundTripPath));
        var reopenedExporter = new TreeExporter(reopened);
        foreach (var tree in reopened.Trees)
        {
            var single = reopenedExporter.Export(tree);
            Check(single.Tree is not null && Encode(single.Tree) == Encode(exported[tree.Id]), $"Single and batch agree after save: {tree.Id}");
        }

        VerifyExportError(tree => tree.Nodes.Find(node => node.Id == "done")!.Children.Add("check-alert"), "done");
        VerifyExportError(tree => tree.Nodes.Find(node => node.Id == "alert")!.Children.Remove("check-alert"), "check-alert");
        VerifyExportError(tree => tree.Nodes.Find(node => node.Id == "alert")!.Children.Add("idle"), "idle");
        VerifyExportError(tree => tree.Nodes.Find(node => node.Id == "alert")!.Children.Add("missing"), "alert");
        VerifyExportError(tree => tree.Nodes.Find(node => node.Id == "check-alert")!.Args[1] = new("value", "boolean", "n/a"), "check-alert");
        VerifyExportError(tree => tree.Nodes.Find(node => node.Id == "check-alert")!.Args[0] = new("key", "string", "\u0085"), "check-alert");
        VerifyExportError(tree => tree.Nodes.Find(node => node.Id == "check-alert")!.Args.Add(new("operator", "string", ">")), "check-alert");
        VerifyExportError(tree => tree.Nodes.Find(node => node.Id == "check-alert")!.Args.Add(new("operator", "string", "=")), "check-alert");
        VerifyExportError(tree => tree.RootId = null, null);
        VerifyExportError(tree => tree.Nodes.Find(node => node.Id == "optional")!.Children.Clear(), "optional", "lesson-06");
        VerifyExportError(tree => tree.Nodes.Find(node => node.Id == "retry-move")!.Args[0] = new("attempts", "number", "1.5"), "retry-move", "lesson-06");
        VerifyExportError(tree => tree.Nodes.Find(node => node.Id == "move-timeout")!.Args[0] = new("seconds", "number", "0"), "move-timeout", "lesson-06");
        VerifyExportError(tree => tree.Nodes.Find(node => node.Id == "alert-guard")!.Args[0] = new("key", "string", "\u0085"), "alert-guard", "lesson-06");
        VerifyExportError(tree => tree.Nodes.Find(node => node.Id == "scan-a")!.TargetTreeId = "missing", "scan-a", "lesson-02");
        var cycleProject = ProjectFormat.Decode(original);
        var scanCaller = cycleProject.Trees.Single(tree => tree.Id == "lesson-02");
        var scanTarget = cycleProject.Trees.Single(tree => tree.Id == "lesson-05");
        var intermediary = new TreeDocument
        {
            Id = "intermediary", RootId = "invoke", Nodes = [new GraphNode { Id = "invoke", Type = ProjectFormat.RunSubtree, TargetTreeId = scanCaller.Id }]
        };
        cycleProject.Trees.Add(intermediary);
        Check(ProjectFormat.SubtreeTargets(cycleProject, scanTarget).Select(tree => tree.Id)
            .SequenceEqual(["lesson-01", "lesson-03", "lesson-04", "lesson-06"]), "Exclude direct and indirect callers from the subtree picker");
        scanTarget.RootId = "back-edge";
        scanTarget.Nodes = [new GraphNode { Id = "back-edge", Type = ProjectFormat.RunSubtree, TargetTreeId = intermediary.Id }];
        var cycle = new TreeExporter(cycleProject).Export(scanCaller);
        Check(cycle.Error is { TreeId: "intermediary", NodeId: "invoke" } && cycle.Error.Message.Contains("循环"), "Indirect subtree cycle location");

        var decision = exported["lesson-01"];
        var decorators = exported["lesson-06"];
        var invalid = new Dictionary<string, (TreeExport Tree, string Message)>
        {
            ["version"] = (decision with { FormatVersion = 2 }, "formatVersion"),
            ["root"] = (decision with { RootId = "missing" }, "Root node"),
            ["duplicate"] = (decision with { Nodes = [.. decision.Nodes, decision.Nodes[0]] }, "Duplicate node ID"),
            ["orphan"] = (decision with { Nodes = [.. decision.Nodes, new("orphan", "success", [], [])] }, "disconnected"),
            ["multiple-parents"] = (Replace(decision, "choose", node => node with { Children = ["alert", "idle", "check-alert"] }), "one parent"),
            ["unknown-child"] = (Replace(decision, "choose", node => node with { Children = ["missing"] }), "Unknown child"),
            ["bad-arg"] = (Replace(scans, "scan-a/wait", node => node with { Args = [new("seconds", "number", "1e999")] }), "Invalid value"),
            ["whitespace-key"] = (Replace(decision, "check-alert", node => node with
                { Args = [new("key", "string", "\u0085"), new("value", "boolean", "true")] }), "Invalid child count"),
            ["unknown-operator"] = (Replace(decision, "check-alert", node => node with
                { Args = [.. node.Args, new("operator", "string", "=")] }), "Invalid child count"),
            ["non-string-operator"] = (Replace(decision, "check-alert", node => node with
                { Args = [.. node.Args, new("operator", "boolean", "true")] }), "Invalid child count"),
            ["ordered-boolean"] = (Replace(decision, "check-alert", node => node with
                { Args = [.. node.Args, new("operator", "string", ">=")] }), "Invalid child count"),
            ["wrong-arity"] = (Replace(decision, "alert", node => node with { Children = [] }), "Invalid child count"),
            ["cycle"] = (Replace(decision, "alert", node => node with { Children = ["choose"] }), "root cannot have a parent"),
            ["force-success-arity"] = (Replace(decorators, "optional", node => node with { Children = ["cache-miss", "fallback"] }), "Invalid child count"),
            ["retry-zero"] = (WithArgument(decorators, "retry-move", "attempts", "0"), "Invalid child count"),
            ["retry-fraction"] = (WithArgument(decorators, "retry-move", "attempts", "1.5"), "Invalid child count"),
            ["retry-overflow"] = (WithArgument(decorators, "retry-move", "attempts", "2147483648"), "Invalid child count"),
            ["timeout-zero"] = (WithArgument(decorators, "move-timeout", "seconds", "0"), "Invalid child count"),
            ["timeout-negative"] = (WithArgument(decorators, "move-timeout", "seconds", "-1"), "Invalid child count"),
            ["timeout-infinite"] = (WithArgument(decorators, "move-timeout", "seconds", "1e999"), "Invalid value"),
            ["guard-blank-key"] = (WithArgument(decorators, "alert-guard", "key", "\u0085"), "Invalid child count")
        };
        var validationRegistry = new NodeRegistry();
        validationRegistry.Register("trainingMove", _ => new ScriptNode(context => Status.Success));
        foreach (var (key, fixture) in invalid)
        {
            var json = Encode(fixture.Tree);
            ProjectFormat.WriteFile(Path.Combine(output, $"invalid-{key}.json"), json);
            Reject(() => BehaviorTree.Load(json, validationRegistry), fixture.Message);
        }
        ProjectFormat.WriteFile(Path.Combine(output, "invalid-index.json"),
            JsonSerializer.Serialize(invalid.ToDictionary(item => item.Key, item => item.Value.Message)));

        var patrol = exported["lesson-04"];
        var patrolJson = Encode(patrol);

        var actions = new List<string>();
        var registry = new NodeRegistry();
        registry.Register("trainingMove", values =>
        {
            var steps = (double)values["steps"];
            Check(Equals(values["target"], "北门") && steps is 2 or 3 && Equals(values["dash"], true), "Typed script parameters");
            int ticks = 0;
            return new ScriptNode(context =>
            {
                ticks++;
                context.Blackboard.Set("movementTicks", ticks);
                actions.Add($"tick:{context.NodeId}:{ticks}");
                return ticks >= steps ? Status.Success : Status.Running;
            }, context => actions.Add($"abort:{context.NodeId}"));
        });

        var first = BehaviorTree.Load(Encode(scans));
        var second = BehaviorTree.Load(Encode(scans));
        Check(first.Tick(5) == Status.Running, "Wait ignores delta on entry");
        Check(first.Tick(0.25) == Status.Running, "Sequence resumes and the second subtree has independent state");
        Check(first.Tick(0.25) == Status.Success && Equals(first.Blackboard.Get("result"), "scan-complete") &&
            Equals(first.Blackboard.Get("phase"), "scan-finished"), "Shared blackboard and ordered ticks");
        Check(second.Tick(0) == Status.Running && second.Blackboard.Get("phase") is null, "Independent blackboards");
        Check(first.Tick(0) == Status.Running, "Restart next tick");

        Reject(() => BehaviorTree.Load(patrolJson), "Node 'move' (script:trainingMove)");
        var runner = BehaviorTree.Load(patrolJson, registry);
        var other = BehaviorTree.Load(patrolJson, registry);
        Check(runner.Tick(0) == Status.Running && other.Tick(0) == Status.Running, "Separate script instances");
        Check(runner.Tick(0.25) == Status.Running && runner.Tick(0.25) == Status.Success &&
            Equals(runner.Blackboard.Get("movementTicks"), 3d), "Parallel completes in order");
        Check(Equals(other.Blackboard.Get("movementTicks"), 1d), "Separate running state");
        other.Reset();
        other.Reset();
        Check(Equals(other.Blackboard.Get("movementTicks"), 1d), "Reset preserves blackboard");
        Check(other.Tick(0) == Status.Running, "Reset restarts script factory");
        var cancellation = BehaviorTree.Load(patrolJson, registry);
        Check(cancellation.Tick(0) == Status.Running, "Start moving before cancellation");
        cancellation.Blackboard.Set("interrupt", true);
        Check(cancellation.Tick(0.25) == Status.Success && Equals(cancellation.Blackboard.Get("result"), "aborted"),
            "Parallel failure cancels the moving sibling and selects the fallback in the same frame");
        Check(actions.SequenceEqual(["tick:move:1", "tick:move:1", "tick:move:2", "tick:move:3", "abort:move",
            "tick:move:1", "tick:move:1", "tick:move:2", "abort:move"]), "Tick and abort trace");
        Reject(() => runner.Tick(-0.1), "nonnegative");

        var slowMonitor = Replace(patrol, "check-wait", node => node with { Args = [new("seconds", "number", "0.75")] });
        var slowParallel = Encode(Replace(slowMonitor, "move", node => node with
        {
            Args = node.Args.Select(arg => arg.Key == "steps" ? arg with { Value = "2" } : arg).ToList()
        }));
        ProjectFormat.WriteFile(Path.Combine(output, "parallel-completed-child.json"), slowParallel);
        actions.Clear();
        var slowRunner = BehaviorTree.Load(slowParallel, registry);
        Check(new[] { 0, 0.25, 0.25, 0.25 }.Select(slowRunner.Tick)
            .SequenceEqual([Status.Running, Status.Running, Status.Running, Status.Success]), "Parallel waits for every child");
        Check(actions.SequenceEqual(["tick:move:1", "tick:move:2"]), "Parallel does not retick a child that already succeeded");

        var immediate = Replace(exported["lesson-05"], "wait", node => node with { Args = [new("seconds", "number", "0")] });
        ProjectFormat.WriteFile(Path.Combine(output, "zero-wait.json"), Encode(immediate));
        Check(BehaviorTree.Load(Encode(immediate)).Tick(0) == Status.Success, "Zero-second wait");

        VerifyDecoratorLifecycle();

        var depthTree = new TreeDocument
        {
            Id = "depth", RootId = "level-1",
            Nodes = Enumerable.Range(1, ProjectFormat.MaxDepth - 1)
                .Select(level => new GraphNode
                {
                    Id = $"level-{level}", Type = "invert",
                    Children = [level < ProjectFormat.MaxDepth - 1 ? $"level-{level + 1}" : "call"]
                })
                .Append(new GraphNode { Id = "call", Type = ProjectFormat.RunSubtree, TargetTreeId = "leaf-tree" }).ToList()
        };
        var leafTree = new TreeDocument
        {
            Id = "leaf-tree", RootId = "leaf", Nodes = [new GraphNode { Id = "leaf", Type = "success" }]
        };
        var depthProject = new ProjectDocument { Trees = [depthTree, leafTree] };
        var limit = new TreeExporter(depthProject).Export(depthTree);
        Check(limit.Tree?.Nodes.Count == ProjectFormat.MaxDepth && limit.Tree.Nodes[^1].Id == "call/leaf",
            "Resolve a subtree call at the maximum runtime depth");
        leafTree.Nodes[0].Type = "invert";
        leafTree.Nodes[0].Children.Add("extra");
        leafTree.Nodes.Add(new GraphNode { Id = "extra", Type = "success" });
        Check(new TreeExporter(depthProject).Export(depthTree).Error is { TreeId: "leaf-tree", NodeId: "extra" },
            "Reject and locate a real node past the runtime depth limit");

        var unicodeTree = new TreeDocument
        {
            Id = "unicode", RootId = "root", Nodes =
            [
                new GraphNode { Id = "root", Type = "sequence", Children = ["set", "equals", "different"] },
                new GraphNode { Id = "set", Type = "blackboardSet", Args = [new("key", "string", "\uFEFF"), new("value", "number", "1.25")] },
                new GraphNode { Id = "equals", Type = "blackboardEquals", Args = [new("key", "string", "\uFEFF"), new("value", "number", "1.25")] },
                new GraphNode { Id = "different", Type = "invert", Children = ["string-value"] },
                new GraphNode { Id = "string-value", Type = "blackboardEquals", Args = [new("key", "string", "\uFEFF"), new("value", "string", "1.25")] }
            ]
        };
        var unicode = new TreeExporter(new ProjectDocument { Trees = [unicodeTree] }).Export(unicodeTree);
        Check(unicode.Tree is not null, "Export numeric blackboard with a non-whitespace Unicode key");

        var cases = new (string Name, TreeExport Tree, double[] Deltas, Status[] Expected)[]
        {
            ("success-leaf", RuntimeTree("success", new ExportNode("root", "success", [], [])),
                [0, 0], [Status.Success, Status.Success]),
            ("failure-leaf", RuntimeTree("failure", new ExportNode("root", "failure", [], [])),
                [0, 0], [Status.Failure, Status.Failure]),
            ("repeat-failure", RuntimeTree("repeat-failure",
                new ExportNode("root", "repeat", ["child"], [new("count", "number", "3")]), new ExportNode("child", "failure", [], [])),
                [0], [Status.Failure]),
            ("invert-wait", RuntimeTree("invert-wait",
                new ExportNode("root", "invert", ["child"], []), new ExportNode("child", "wait", [], [new("seconds", "number", "0.25")])),
                [1, 0.25], [Status.Running, Status.Failure]),
            ("force-success", RuntimeTree("force-success", new ExportNode("root", "forceSuccess", ["invert"], []),
                new ExportNode("invert", "invert", ["wait"], []), new ExportNode("wait", "wait", [], [new("seconds", "number", "0.25")])),
                [0, 0.25], [Status.Running, Status.Success]),
            ("retry-once", RuntimeTree("retry-once", new ExportNode("root", "retry", ["child"], [new("attempts", "number", "1")]),
                new ExportNode("child", "failure", [], [])), [0], [Status.Failure]),
            ("retry-max-attempts", RuntimeTree("retry-max-attempts", new ExportNode("root", "retry", ["child"], [new("attempts", "number", "2147483647")]),
                new ExportNode("child", "failure", [], [])), [0, 1], [Status.Running, Status.Running]),
            ("timeout-passes-failure", RuntimeTree("timeout-passes-failure", new ExportNode("root", "timeout", ["child"], [new("seconds", "number", "1")]),
                new ExportNode("child", "failure", [], [])), [5], [Status.Failure]),
            ("guard-number", GuardMatchCase("number", "3"), [0], [Status.Success]),
            ("guard-string", GuardMatchCase("string", "true"), [0], [Status.Success]),
            ComparisonCase("compare-equal", "==", ("number", "30"), ("number", "30"), Status.Success),
            ComparisonCase("compare-number-not-equal", "!=", ("number", "30"), ("number", "29"), Status.Success),
            ComparisonCase("compare-greater", ">", ("number", "30"), ("number", "31"), Status.Success),
            ComparisonCase("compare-greater-boundary", ">", ("number", "30"), ("number", "30"), Status.Failure),
            ComparisonCase("compare-greater-or-equal", ">=", ("number", "30"), ("number", "30"), Status.Success),
            ComparisonCase("compare-less", "<", ("number", "30"), ("number", "29.5"), Status.Success),
            ComparisonCase("compare-less-boundary", "<", ("number", "30"), ("number", "30"), Status.Failure),
            ComparisonCase("compare-less-or-equal", "<=", ("number", "30"), ("number", "30"), Status.Success),
            ComparisonCase("compare-string-not-equal", "!=", ("string", "alert"), ("string", "ALERT"), Status.Success),
            ComparisonCase("compare-boolean-not-equal", "!=", ("boolean", "true"), ("boolean", "false"), Status.Success),
            ComparisonCase("compare-boolean-equal", "!=", ("boolean", "true"), ("boolean", "true"), Status.Failure),
            ComparisonCase("compare-missing-key", "!=", ("string", "guard"), null, Status.Failure),
            ComparisonCase("compare-wrong-type", "!=", ("number", "30"), ("string", "30"), Status.Failure),
            ComparisonCase("compare-no-numeric-conversion", "<", ("number", "30"), ("string", "29"), Status.Failure),
            ("maximum-depth", limit.Tree!, [0], [Status.Failure]),
            ("unicode-blackboard", unicode.Tree!, [0], [Status.Success])
        };
        foreach (var item in cases)
        {
            var json = Encode(item.Tree);
            ProjectFormat.WriteFile(Path.Combine(output, $"case-{item.Name}.json"), json);
            var runtime = BehaviorTree.Load(json);
            Check(item.Deltas.Select(runtime.Tick).SequenceEqual(item.Expected), $"C# runtime case: {item.Name}");
        }
        ProjectFormat.WriteFile(Path.Combine(output, "runtime-cases.json"), JsonSerializer.Serialize(
            cases.Select(item => new { name = item.Name, deltas = item.Deltas, expected = item.Expected.Select(status => status.ToString()) })));
        VerifyLearningTrace();
        Console.WriteLine("C# SDK and project export passed. Unity JSON API supplied by the local test shim.");

        void VerifyLearningTrace()
        {
            var trace = new List<string>();
            LearningDemo.Run(name => File.ReadAllText(Path.Combine(output, name)), trace.Add);
            Check(trace.SequenceEqual([
                "01 无警报 · Success · idle",
                "01 字符串警报 · Success · idle",
                "01 布尔警报 · Success · alert · 等级 2",
                "02 两次扫描 · Running, Running, Success · scan-complete",
                "03 并行与重复 · Running, Running, Success · timer-done",
                "04 正常移动 · Running, Running, Success · arrived · 北门 · true",
                "04 中断移动 · Running, Success · aborted · true · 已清理",
                "04 主动重置 · true · 已清理 · Running",
                "05 独立扫描 · Running, Success · scan-finished",
                "06 可选步骤失败后继续 · Running, Running, Success · responded",
                "06 超时重试后回退 · Running, Running, Running, Running, Running, Success · fallback · 已清理",
                "06 警报解除 · Running, Success · fallback · true · 已清理"
            ]), "C# learning demo outcomes");
            ProjectFormat.WriteFile(Path.Combine(output, "learning-trace.json"), JsonSerializer.Serialize(trace, ProjectFormat.Json));
            Console.WriteLine("C# learning demo passed all six lessons.");
        }

        void VerifyDecoratorLifecycle()
        {
            var json = Encode(decorators);
            var guarded = BehaviorTree.Load(json, registry);
            actions.Clear();
            Check(guarded.Tick(0) == Status.Success && Equals(guarded.Blackboard.Get("result"), "fallback"), "Missing guard key skips the child");
            guarded.Blackboard.Set("alert", "true");
            Check(guarded.Tick(0) == Status.Success && actions.Count == 0, "A string does not match a boolean guard");
            guarded.Blackboard.Set("alert", true);
            Check(guarded.Tick(0) == Status.Running, "Matching guard enters the child");
            guarded.Blackboard.Remove("alert");
            Check(guarded.Tick(0.125) == Status.Success, "Losing the key cancels the running child and selects fallback");
            guarded.Reset();
            Check(actions.SequenceEqual(["tick:response-move:1", "abort:response-move"]), "Guard cancels once before the next child tick");

            var waitingFallback = Encode(Replace(decorators, "fallback", node => node with
            {
                Type = "wait", Args = [new("seconds", "number", "0.25")]
            }));
            ProjectFormat.WriteFile(Path.Combine(output, "guard-running-fallback.json"), waitingFallback);
            var waiting = BehaviorTree.Load(waitingFallback, registry);
            actions.Clear();
            Check(waiting.Tick(0) == Status.Running, "Start the fallback while the guard is closed");
            waiting.Blackboard.Set("alert", true);
            Check(waiting.Tick(0.25) == Status.Success && actions.Count == 0, "The selector lets the running fallback finish");
            Check(waiting.Tick(0) == Status.Running && actions.SequenceEqual(["tick:response-move:1"]), "The next selection can enter the guard");

            var retrying = BehaviorTree.Load(json, registry);
            retrying.Blackboard.Set("alert", true);
            actions.Clear();
            Check(new[] { 10, 0.25, 0.25 }.Select(retrying.Tick).SequenceEqual([Status.Running, Status.Running, Status.Running]),
                "Timeout ignores the entry delta and cancels before ticking at the deadline");
            Check(actions.SequenceEqual(["tick:response-move:1", "tick:response-move:2", "abort:response-move"]), "Retry waits until the next tick");
            Check(new[] { 0, 0.125, 0.125 }.Select(retrying.Tick).SequenceEqual([Status.Running, Status.Running, Status.Success]) &&
                Equals(retrying.Blackboard.Get("result"), "responded"), "Retry starts a fresh attempt and stops when it succeeds");

            var reset = BehaviorTree.Load(json, registry);
            reset.Blackboard.Set("alert", true);
            actions.Clear();
            foreach (var delta in new[] { 0, 0.5, 0, 0.25 }) Check(reset.Tick(delta) == Status.Running, "Prepare a pending retry");
            reset.Reset();
            reset.Reset();
            Check(actions.SequenceEqual(["tick:response-move:1", "abort:response-move", "tick:response-move:1", "tick:response-move:2", "abort:response-move"]),
                "Reset cancels the active child once");
            actions.Clear();
            Check(new[] { 0, 0.25, 0.25, 0, 0.5, 0, 0.5 }.Select(reset.Tick)
                .SequenceEqual([Status.Running, Status.Running, Status.Running, Status.Running, Status.Running, Status.Running, Status.Success]) &&
                Equals(reset.Blackboard.Get("result"), "fallback"), "Reset clears both elapsed time and the retry count");
            Check(actions.SequenceEqual(["tick:response-move:1", "tick:response-move:2", "abort:response-move", "tick:response-move:1",
                "abort:response-move", "tick:response-move:1", "abort:response-move"]), "Exactly three attempts cancel once each");
        }

        void VerifyExportError(Action<TreeDocument> edit, string? expectedNode, string treeId = "lesson-01")
        {
            var invalidProject = ProjectFormat.Decode(original);
            var tree = invalidProject.Trees.Single(candidate => candidate.Id == treeId);
            edit(tree);
            var failure = new TreeExporter(invalidProject).Export(tree).Error;
            Check(failure?.TreeId == treeId && failure.NodeId == expectedNode, "Editor diagnostic location: " + expectedNode);
        }

        static TreeExport Replace(TreeExport tree, string id, Func<ExportNode, ExportNode> update) =>
            tree with { Nodes = tree.Nodes.Select(node => node.Id == id ? update(node) : node).ToList() };

        static TreeExport WithArgument(TreeExport tree, string id, string key, string value) => Replace(tree, id, node => node with
        {
            Args = node.Args.Select(arg => arg.Key == key ? arg with { Value = value } : arg).ToList()
        });

        static TreeExport GuardMatchCase(string kind, string value)
        {
            List<NodeArg> args = [new("key", "string", "flag"), new("value", kind, value)];
            return RuntimeTree("guard-" + kind, new ExportNode("root", "sequence", ["set", "guard"], []),
                new ExportNode("set", "blackboardSet", [], args), new ExportNode("guard", "blackboardGuard", ["child"], args),
                new ExportNode("child", "success", [], []));
        }

        static (string, TreeExport, double[], Status[]) ComparisonCase(string name, string operation,
            (string Kind, string Value) expected, (string Kind, string Value)? actual, Status status)
        {
            var tree = new TreeDocument { Id = name, RootId = "compare" };
            tree.Nodes.Add(new GraphNode
            {
                Id = "compare", Type = "blackboardEquals", Args =
                    [new("key", "string", "flag"), new("value", expected.Kind, expected.Value), new("operator", "string", operation)]
            });
            if (actual is { } value)
            {
                tree.RootId = "sequence";
                tree.Nodes.Add(new GraphNode { Id = "sequence", Type = "sequence", Children = ["set", "compare"] });
                tree.Nodes.Add(new GraphNode { Id = "set", Type = "blackboardSet", Args =
                    [new("key", "string", "flag"), new("value", value.Kind, value.Value)] });
            }

            var result = new TreeExporter(new ProjectDocument { Trees = [tree] }).Export(tree);
            var exported = result.Tree ?? throw new Exception(result.Error?.Message);
            var exportedOperator = exported.Nodes.Single(node => node.Id == "compare").Args.Find(arg => arg.Key == "operator")?.Value;
            Check(exportedOperator == (operation == "==" ? null : operation), "Export comparison operator: " + name);
            return (name, exported, [0], [status]);
        }

        static TreeExport RuntimeTree(string name, params ExportNode[] nodes) => new(1, name, name, nodes[0].Id, nodes.ToList());

        static string Encode(TreeExport data) => JsonSerializer.Serialize(data, ProjectFormat.Json);

        static void Check(bool condition, string message)
        {
            if (!condition) throw new Exception("Check failed: " + message);
        }

        static void Reject(Action action, string expected)
        {
            try { action(); }
            catch (Exception error) when (error.Message.Contains(expected, StringComparison.Ordinal)) { return; }
            throw new Exception("Expected rejection: " + expected);
        }
    }
}
