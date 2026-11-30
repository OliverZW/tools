import { BehaviorTree, NodeRegistry } from "../../sdk/behavior-tree";

// readLesson 接收 lesson-01.json 这样的文件名，返回对应 JSON 文本。
export function runLearning(readLesson: (name: string) => string, log: (message: string) => void): void {
    const decision = BehaviorTree.load(readLesson("lesson-01.json"));
    log(`01 无警报 · ${decision.tick(0)} · ${decision.blackboard.get("result")}`);
    decision.blackboard.set("alert", "true");
    log(`01 字符串警报 · ${decision.tick(0)} · ${decision.blackboard.get("result")}`);
    decision.blackboard.set("alert", true);
    log(`01 布尔警报 · ${decision.tick(0)} · ${decision.blackboard.get("result")} · 等级 ${decision.blackboard.get("alertLevel")}`);

    const scans = BehaviorTree.load(readLesson("lesson-02.json"));
    log(`02 两次扫描 · ${steps(scans, 0, 0.25, 0.25)} · ${scans.blackboard.get("result")}`);
    const parallel = BehaviorTree.load(readLesson("lesson-03.json"));
    log(`03 并行与重复 · ${steps(parallel, 0, 0.25, 0.25)} · ${parallel.blackboard.get("result")}`);

    const registry = new NodeRegistry();
    registry.register("trainingMove", ({ target, steps, dash }) => {
        if (typeof target !== "string" || typeof steps !== "number" ||
            !Number.isInteger(steps) || steps < 1 || typeof dash !== "boolean") {
            throw new Error("需要字符串 target、正整数 steps 和布尔值 dash");
        }
        let ticks = 0;
        return {
            tick({ blackboard }) {
                blackboard.set("movingTo", target);
                if (++ticks < steps) return "Running";
                blackboard.remove("movingTo");
                blackboard.set("destination", target);
                blackboard.set("dashed", dash);
                return "Success";
            },
            abort({ blackboard }) {
                blackboard.remove("movingTo");
                blackboard.set("moveCancelled", true);
            },
        };
    });

    const scriptLesson = readLesson("lesson-04.json");
    const patrol = BehaviorTree.load(scriptLesson, registry);
    log(`04 正常移动 · ${steps(patrol, 0, 0.25, 0.25)} · ${patrol.blackboard.get("result")} · ${patrol.blackboard.get("destination")} · ${flag(patrol, "dashed")}`);

    const interrupted = BehaviorTree.load(scriptLesson, registry);
    const first = interrupted.tick(0);
    interrupted.blackboard.set("interrupt", true);
    log(`04 中断移动 · ${first}, ${interrupted.tick(0.25)} · ${interrupted.blackboard.get("result")} · ${flag(interrupted, "moveCancelled")} · ${clean(interrupted)}`);

    const reset = BehaviorTree.load(scriptLesson, registry);
    reset.tick(0);
    reset.reset();
    log(`04 主动重置 · ${flag(reset, "moveCancelled")} · ${clean(reset)} · ${reset.tick(0)}`);

    const standalone = BehaviorTree.load(readLesson("lesson-05.json"));
    log(`05 独立扫描 · ${steps(standalone, 0, 0.25)} · ${standalone.blackboard.get("phase")}`);

    const decoratorLesson = readLesson("lesson-06.json");
    const response = BehaviorTree.load(decoratorLesson, registry);
    response.blackboard.set("alert", true);
    log(`06 可选步骤失败后继续 · ${steps(response, 0, 0.125, 0.125)} · ${response.blackboard.get("result")}`);

    const timedOut = BehaviorTree.load(decoratorLesson, registry);
    timedOut.blackboard.set("alert", true);
    log(`06 超时重试后回退 · ${steps(timedOut, 0, 0.5, 0.5, 0.5, 0.5, 0.5)} · ${timedOut.blackboard.get("result")} · ${clean(timedOut)}`);

    const cleared = BehaviorTree.load(decoratorLesson, registry);
    cleared.blackboard.set("alert", true);
    const moving = cleared.tick(0);
    cleared.blackboard.set("alert", false);
    log(`06 警报解除 · ${moving}, ${cleared.tick(0.125)} · ${cleared.blackboard.get("result")} · ${flag(cleared, "moveCancelled")} · ${clean(cleared)}`);
}

function steps(tree: BehaviorTree, ...deltas: number[]): string {
    return deltas.map((delta) => tree.tick(delta)).join(", ");
}

function flag(tree: BehaviorTree, key: string): boolean {
    return tree.blackboard.get(key) === true;
}

function clean(tree: BehaviorTree): string {
    return tree.blackboard.get("movingTo") === undefined ? "已清理" : "仍在移动";
}
