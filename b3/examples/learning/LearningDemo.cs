#nullable enable
using System;
using System.Linq;
using BehaviorTrees;

namespace BehaviorTrees.Examples
{
    public static class LearningDemo
    {
        // readLesson 接收 lesson-01.json 这样的文件名，返回对应 JSON 文本。
        public static void Run(Func<string, string> readLesson, Action<string> log)
        {
            var decision = BehaviorTree.Load(readLesson("lesson-01.json"));
            log($"01 无警报 · {decision.Tick(0)} · {decision.Blackboard.Get("result")}");
            decision.Blackboard.Set("alert", "true");
            log($"01 字符串警报 · {decision.Tick(0)} · {decision.Blackboard.Get("result")}");
            decision.Blackboard.Set("alert", true);
            log($"01 布尔警报 · {decision.Tick(0)} · {decision.Blackboard.Get("result")} · 等级 {decision.Blackboard.Get("alertLevel")}");

            var scans = BehaviorTree.Load(readLesson("lesson-02.json"));
            log($"02 两次扫描 · {Steps(scans, 0, 0.25, 0.25)} · {scans.Blackboard.Get("result")}");
            var parallel = BehaviorTree.Load(readLesson("lesson-03.json"));
            log($"03 并行与重复 · {Steps(parallel, 0, 0.25, 0.25)} · {parallel.Blackboard.Get("result")}");

            var registry = new NodeRegistry();
            registry.Register("trainingMove", args =>
            {
                var target = (string)args["target"];
                var steps = (double)args["steps"];
                var dash = (bool)args["dash"];
                if (steps < 1 || steps != Math.Floor(steps))
                    throw new ArgumentException("steps 必须是正整数");
                var ticks = 0;
                return new ScriptNode(context =>
                {
                    context.Blackboard.Set("movingTo", target);
                    if (++ticks < steps) return Status.Running;
                    context.Blackboard.Remove("movingTo");
                    context.Blackboard.Set("destination", target);
                    context.Blackboard.Set("dashed", dash);
                    return Status.Success;
                }, context =>
                {
                    context.Blackboard.Remove("movingTo");
                    context.Blackboard.Set("moveCancelled", true);
                });
            });

            var scriptLesson = readLesson("lesson-04.json");
            var patrol = BehaviorTree.Load(scriptLesson, registry);
            log($"04 正常移动 · {Steps(patrol, 0, 0.25, 0.25)} · {patrol.Blackboard.Get("result")} · {patrol.Blackboard.Get("destination")} · {Flag(patrol, "dashed")}");

            var interrupted = BehaviorTree.Load(scriptLesson, registry);
            var first = interrupted.Tick(0);
            interrupted.Blackboard.Set("interrupt", true);
            log($"04 中断移动 · {first}, {interrupted.Tick(0.25)} · {interrupted.Blackboard.Get("result")} · {Flag(interrupted, "moveCancelled")} · {Clean(interrupted)}");

            var reset = BehaviorTree.Load(scriptLesson, registry);
            reset.Tick(0);
            reset.Reset();
            log($"04 主动重置 · {Flag(reset, "moveCancelled")} · {Clean(reset)} · {reset.Tick(0)}");

            var standalone = BehaviorTree.Load(readLesson("lesson-05.json"));
            log($"05 独立扫描 · {Steps(standalone, 0, 0.25)} · {standalone.Blackboard.Get("phase")}");

            var decoratorLesson = readLesson("lesson-06.json");
            var response = BehaviorTree.Load(decoratorLesson, registry);
            response.Blackboard.Set("alert", true);
            log($"06 可选步骤失败后继续 · {Steps(response, 0, 0.125, 0.125)} · {response.Blackboard.Get("result")}");

            var timedOut = BehaviorTree.Load(decoratorLesson, registry);
            timedOut.Blackboard.Set("alert", true);
            log($"06 超时重试后回退 · {Steps(timedOut, 0, 0.5, 0.5, 0.5, 0.5, 0.5)} · {timedOut.Blackboard.Get("result")} · {Clean(timedOut)}");

            var cleared = BehaviorTree.Load(decoratorLesson, registry);
            cleared.Blackboard.Set("alert", true);
            var moving = cleared.Tick(0);
            cleared.Blackboard.Set("alert", false);
            log($"06 警报解除 · {moving}, {cleared.Tick(0.125)} · {cleared.Blackboard.Get("result")} · {Flag(cleared, "moveCancelled")} · {Clean(cleared)}");
        }

        private static string Steps(BehaviorTree tree, params double[] deltas) =>
            string.Join(", ", deltas.Select(tree.Tick));

        private static string Flag(BehaviorTree tree, string key) =>
            Equals(tree.Blackboard.Get(key), true) ? "true" : "false";

        private static string Clean(BehaviorTree tree) =>
            tree.Blackboard.Get("movingTo") is null ? "已清理" : "仍在移动";
    }
}
