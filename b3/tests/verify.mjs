import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import { join } from "node:path";
import { pathToFileURL } from "node:url";

const [compiled, output, compiledLearning] = process.argv.slice(2);
const { BehaviorTree, NodeRegistry } = (await import(pathToFileURL(compiled).href)).default;
const read = (name) => readFileSync(join(output, name + ".json"), "utf8");

const validationRegistry = new NodeRegistry();
validationRegistry.register("trainingMove", () => ({ tick: () => "Success" }));
for (const [key, message] of Object.entries(JSON.parse(read("invalid-index")))) {
    assert.throws(() => BehaviorTree.load(read("invalid-" + key), validationRegistry), (error) => error.message.includes(message), key);
}

const scans = read("lesson-02");
const first = BehaviorTree.load(JSON.parse(scans));
const second = BehaviorTree.load(scans);
assert.equal(first.tick(5), "Running");
assert.equal(first.tick(0.25), "Running");
assert.equal(first.tick(0.25), "Success");
assert.equal(first.blackboard.get("result"), "scan-complete");
assert.equal(first.blackboard.get("phase"), "scan-finished");
assert.equal(second.tick(0), "Running");
assert.equal(second.blackboard.get("phase"), undefined);
assert.equal(first.tick(0), "Running");

const actions = [];
const registry = new NodeRegistry();
registry.register("trainingMove", (args) => {
    assert.equal(args.target, "北门");
    assert.equal(args.dash, true);
    assert.ok(args.steps === 2 || args.steps === 3);
    let ticks = 0;
    return {
        tick(context) {
            ticks++;
            context.blackboard.set("movementTicks", ticks);
            actions.push("tick:" + context.nodeId + ":" + ticks);
            return ticks >= args.steps ? "Success" : "Running";
        },
        abort(context) { actions.push("abort:" + context.nodeId); }
    };
});

const patrol = read("lesson-04");
assert.throws(() => BehaviorTree.load(patrol), /Node 'move' \(script:trainingMove\)/);
const runner = BehaviorTree.load(patrol, registry);
const other = BehaviorTree.load(patrol, registry);
assert.equal(runner.tick(0), "Running");
assert.equal(other.tick(0), "Running");
assert.equal(runner.tick(0.25), "Running");
assert.equal(runner.tick(0.25), "Success");
assert.equal(runner.blackboard.get("movementTicks"), 3);
assert.equal(other.blackboard.get("movementTicks"), 1);
other.reset();
other.reset();
assert.equal(other.blackboard.get("movementTicks"), 1);
assert.equal(other.tick(0), "Running");
const cancelled = BehaviorTree.load(patrol, registry);
assert.equal(cancelled.tick(0), "Running");
cancelled.blackboard.set("interrupt", true);
assert.equal(cancelled.tick(0.25), "Success");
assert.equal(cancelled.blackboard.get("result"), "aborted");
assert.deepEqual(actions, ["tick:move:1", "tick:move:1", "tick:move:2", "tick:move:3", "abort:move",
    "tick:move:1", "tick:move:1", "tick:move:2", "abort:move"]);
assert.throws(() => runner.tick(-0.1), /nonnegative/);
assert.equal(BehaviorTree.load(read("zero-wait")).tick(0), "Success");
actions.length = 0;
const slowRunner = BehaviorTree.load(read("parallel-completed-child"), registry);
assert.deepEqual([0, 0.25, 0.25, 0.25].map((delta) => slowRunner.tick(delta)), ["Running", "Running", "Running", "Success"]);
assert.deepEqual(actions, ["tick:move:1", "tick:move:2"]);

const decorators = read("lesson-06");
const guarded = BehaviorTree.load(decorators, registry);
actions.length = 0;
assert.equal(guarded.tick(0), "Success");
assert.equal(guarded.blackboard.get("result"), "fallback");
guarded.blackboard.set("alert", "true");
assert.equal(guarded.tick(0), "Success");
assert.deepEqual(actions, []);
guarded.blackboard.set("alert", true);
assert.equal(guarded.tick(0), "Running");
guarded.blackboard.remove("alert");
assert.equal(guarded.tick(0.125), "Success");
guarded.reset();
assert.deepEqual(actions, ["tick:response-move:1", "abort:response-move"]);

const waiting = BehaviorTree.load(read("guard-running-fallback"), registry);
actions.length = 0;
assert.equal(waiting.tick(0), "Running");
waiting.blackboard.set("alert", true);
assert.equal(waiting.tick(0.25), "Success");
assert.deepEqual(actions, []);
assert.equal(waiting.tick(0), "Running");
assert.deepEqual(actions, ["tick:response-move:1"]);

const retrying = BehaviorTree.load(decorators, registry);
retrying.blackboard.set("alert", true);
actions.length = 0;
assert.deepEqual([10, 0.25, 0.25].map((delta) => retrying.tick(delta)), ["Running", "Running", "Running"]);
assert.deepEqual(actions, ["tick:response-move:1", "tick:response-move:2", "abort:response-move"]);
assert.deepEqual([0, 0.125, 0.125].map((delta) => retrying.tick(delta)), ["Running", "Running", "Success"]);
assert.equal(retrying.blackboard.get("result"), "responded");

const reset = BehaviorTree.load(decorators, registry);
reset.blackboard.set("alert", true);
actions.length = 0;
for (const delta of [0, 0.5, 0, 0.25]) assert.equal(reset.tick(delta), "Running");
reset.reset();
reset.reset();
assert.deepEqual(actions, ["tick:response-move:1", "abort:response-move", "tick:response-move:1", "tick:response-move:2", "abort:response-move"]);
actions.length = 0;
assert.deepEqual([0, 0.25, 0.25, 0, 0.5, 0, 0.5].map((delta) => reset.tick(delta)),
    ["Running", "Running", "Running", "Running", "Running", "Running", "Success"]);
assert.equal(reset.blackboard.get("result"), "fallback");
assert.deepEqual(actions, ["tick:response-move:1", "tick:response-move:2", "abort:response-move", "tick:response-move:1",
    "abort:response-move", "tick:response-move:1", "abort:response-move"]);

for (const { name, deltas, expected } of JSON.parse(read("runtime-cases"))) {
    const runtime = BehaviorTree.load(read("case-" + name));
    assert.deepEqual(deltas.map((delta) => runtime.tick(delta)), expected, name);
}
const { runLearning } = (await import(pathToFileURL(compiledLearning).href)).default;
const learningTrace = [];
runLearning((name) => readFileSync(join(output, name), "utf8"), (message) => learningTrace.push(message));
assert.deepEqual(learningTrace, JSON.parse(read("learning-trace")));
console.log("TypeScript learning demo matched the six C# lesson traces.");
console.log("TypeScript SDK passed the same exported tree, blackboard and cancellation cases.");
