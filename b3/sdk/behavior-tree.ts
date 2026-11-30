export type Status = "Success" | "Failure" | "Running";
export type Value = string | boolean | number;
export type NodeArguments = Readonly<Partial<Record<string, Value>>>;

export class Blackboard {
    private readonly values = new Map<string, Value>();

    get(key: string): Value | undefined { return this.values.get(key); }
    remove(key: string): boolean { return this.values.delete(key); }

    set(key: string, value: Value): void {
        if (!nonempty(key)) throw new Error("Blackboard keys must be nonempty.");
        if (typeof value !== "string" && typeof value !== "boolean" && !finite(value)) {
            throw new Error("Blackboard values must be strings, booleans or finite numbers.");
        }
        this.values.set(key, value);
    }
}

export interface TickContext {
    readonly blackboard: Blackboard;
    readonly nodeId: string;
    readonly deltaSeconds: number;
}

export interface ScriptNode {
    tick(context: TickContext): Status;
    abort?(context: TickContext): void;
}

export type NodeFactory = (args: NodeArguments) => ScriptNode;

const scriptId = /^[A-Za-z][A-Za-z0-9_.-]*(?![\s\S])/;
const numberText = /^[+-]?(?:[0-9]+(?:\.[0-9]*)?|\.[0-9]+)(?:[eE][+-]?[0-9]+)?(?![\s\S])/;
// Match the editor and C# SDK's string.IsNullOrWhiteSpace.
const onlyWhitespace = /^[\u0009-\u000D\u0020\u0085\u00A0\u1680\u2000-\u200A\u2028\u2029\u202F\u205F\u3000]*$/;
const scriptPrefix = "script:";
const maxNodes = 10000;
const maxDepth = 256;

export class NodeRegistry {
    private readonly factories = new Map<string, NodeFactory>();

    register(typeId: string, factory: NodeFactory): void {
        if (typeof typeId !== "string" || !scriptId.test(typeId)) {
            throw new Error("Use the custom type ID shown by the editor, without the script: prefix.");
        }
        if (typeof factory !== "function") throw new Error("A node factory is required.");
        if (this.factories.has(typeId)) throw new Error("Node type '" + typeId + "' is already registered.");
        this.factories.set(typeId, factory);
    }

    find(typeId: string): NodeFactory | undefined { return this.factories.get(typeId); }
}

function nonempty(value: unknown): value is string {
    return typeof value === "string" && !onlyWhitespace.test(value);
}

function finite(value: unknown): value is number {
    return typeof value === "number" && Number.isFinite(value);
}

function record(value: unknown): value is Record<string, unknown> {
    return typeof value === "object" && value !== null && !Array.isArray(value);
}

function nodeError(id: string, type: string, reason: string): Error {
    return new Error("Node '" + id + "' (" + type + "): " + reason);
}

function parseArgs(id: string, type: string, entries: unknown[]): Map<string, Value> {
    const args = new Map<string, Value>();
    for (const entry of entries) {
        if (!record(entry) || !nonempty(entry.key) || typeof entry.value !== "string" || args.has(entry.key)) {
            throw nodeError(id, type, "Invalid or duplicate argument.");
        }
        const { key, kind, value } = entry;
        if (kind === "string") args.set(key, value);
        else if (kind === "boolean" && (value === "true" || value === "false")) args.set(key, value === "true");
        else if (kind === "number" && numberText.test(value) && Number.isFinite(Number(value))) args.set(key, Number(value));
        else throw nodeError(id, type, "Invalid value or type for argument '" + key + "'.");
    }
    return args;
}

function validateNode(id: string, type: string, count: number, args: Map<string, Value>,
    registry?: NodeRegistry): NodeFactory | undefined {
    let valid: boolean;
    switch (type) {
        case "sequence":
        case "selector":
        case "parallel":
            valid = count > 0 && args.size === 0;
            break;
        case "invert":
        case "forceSuccess":
            valid = count === 1 && args.size === 0;
            break;
        case "repeat":
        case "retry": {
            const times = args.get(type === "retry" ? "attempts" : "count");
            valid = count === 1 && args.size === 1 && typeof times === "number" &&
                Number.isInteger(times) && times >= 1 && times <= 2147483647;
            break;
        }
        case "wait":
        case "timeout": {
            const timeout = type === "timeout";
            const seconds = args.get("seconds");
            valid = count === (timeout ? 1 : 0) && args.size === 1 && typeof seconds === "number" &&
                (timeout ? seconds > 0 : seconds >= 0);
            break;
        }
        case "success":
        case "failure":
            valid = count === 0 && args.size === 0;
            break;
        case "blackboardSet":
        case "blackboardEquals":
        case "blackboardGuard":
            valid = count === (type === "blackboardGuard" ? 1 : 0) && nonempty(args.get("key")) && args.has("value") &&
                (args.size === 2 || (type === "blackboardEquals" && args.size === 3 &&
                    validComparisonOperator(args.get("operator"), args.get("value"))));
            break;
        default: {
            const typeId = type.slice(scriptPrefix.length);
            if (!type.startsWith(scriptPrefix) || !scriptId.test(typeId)) throw nodeError(id, type, "Unknown node type.");
            if (count !== 0) throw nodeError(id, type, "Script nodes cannot have children.");
            const factory = registry?.find(typeId);
            if (!factory) throw nodeError(id, type, "The script node type is not registered.");
            return factory;
        }
    }
    if (!valid) throw nodeError(id, type, "Invalid child count or arguments.");
    return undefined;
}

function validComparisonOperator(operation: Value | undefined, expected: Value | undefined): boolean {
    switch (operation) {
        case "==":
        case "!=": return true;
        case ">":
        case ">=":
        case "<":
        case "<=": return typeof expected === "number";
        default: return false;
    }
}

function compareBlackboardValues(actual: Value | undefined, expected: Value, operation: string): boolean {
    if (actual === undefined || typeof actual !== typeof expected) return false;
    switch (operation) {
        case "==": return actual === expected;
        case "!=": return actual !== expected;
        case ">": return (actual as number) > (expected as number);
        case ">=": return (actual as number) >= (expected as number);
        case "<": return (actual as number) < (expected as number);
        case "<=": return (actual as number) <= (expected as number);
        default: return false;
    }
}

export class BehaviorTree {
    readonly blackboard = new Blackboard();
    private busy = false;

    private constructor(readonly id: string, readonly name: string, private readonly root: RuntimeNode) {}

    static load(json: unknown, registry?: NodeRegistry): BehaviorTree {
        const data: unknown = typeof json === "string" ? JSON.parse(json) : json;
        if (!record(data) || data.formatVersion !== 1) {
            throw new Error("Unsupported behavior tree formatVersion. Expected 1.");
        }
        if (!nonempty(data.treeId) || typeof data.name !== "string" || !nonempty(data.rootId) ||
            !Array.isArray(data.nodes) || data.nodes.length === 0 || data.nodes.length > maxNodes) {
            throw new Error("Invalid tree header or node count.");
        }

        const records = new Map<string, { node: RuntimeNode; childIds: unknown[] }>();
        for (const entry of data.nodes) {
            if (!record(entry) || !nonempty(entry.id) || !nonempty(entry.type) ||
                !Array.isArray(entry.children) || !Array.isArray(entry.args)) {
                throw new Error("Incomplete node record.");
            }
            const { id, type, children } = entry;
            if (records.has(id)) throw nodeError(id, type, "Duplicate node ID.");
            const args = parseArgs(id, type, entry.args);
            const factory = validateNode(id, type, children.length, args, registry);
            records.set(id, { node: new RuntimeNode(id, type, args, factory), childIds: children });
        }

        const root = records.get(data.rootId)?.node;
        if (!root) throw new Error("Root node '" + data.rootId + "' was not found.");
        const parents = new Set<string>();
        for (const { node, childIds } of records.values()) {
            for (const id of childIds) {
                const child = nonempty(id) ? records.get(id)?.node : undefined;
                if (!child) throw nodeError(node.id, node.type, "Unknown child '" + String(id) + "'.");
                if (child === root || parents.has(child.id)) {
                    throw nodeError(child.id, child.type, child === root ? "The root cannot have a parent." : "Nodes must have one parent.");
                }
                parents.add(child.id);
                node.children.push(child);
            }
        }
        const seen = new Set<string>();
        visit(root, seen, 1);
        if (seen.size !== records.size) throw new Error("The tree contains disconnected nodes or a disconnected cycle.");
        return new BehaviorTree(data.treeId, data.name, root);
    }

    tick(deltaSeconds: number): Status {
        if (!finite(deltaSeconds) || deltaSeconds < 0) throw new RangeError("Delta time must be finite and nonnegative.");
        this.enter();
        try {
            return this.root.step(this.blackboard, deltaSeconds);
        } catch (failure) {
            try { this.root.cancel(this.blackboard); }
            catch (cleanup) { throw new Error(String(failure) + "; cleanup: " + String(cleanup)); }
            throw failure;
        } finally {
            this.busy = false;
        }
    }

    reset(): void {
        this.enter();
        try { this.root.cancel(this.blackboard); }
        finally { this.busy = false; }
    }

    private enter(): void {
        if (this.busy) throw new Error("Tick and Reset cannot run recursively on the same tree.");
        this.busy = true;
    }
}

function visit(node: RuntimeNode, seen: Set<string>, depth: number): void {
    if (depth > maxDepth || seen.has(node.id)) throw nodeError(node.id, node.type, "Cycle detected or maximum tree depth exceeded.");
    seen.add(node.id);
    for (const child of node.children) visit(child, seen, depth + 1);
}

class RuntimeNode {
    readonly children: RuntimeNode[] = [];
    private readonly scriptArgs: NodeArguments;
    private script?: ScriptNode;
    private active = false;
    private cursor = 0;
    private elapsed = 0;
    private completed?: boolean[];

    constructor(readonly id: string, readonly type: string,
        private readonly args: Map<string, Value>, private readonly factory?: NodeFactory) {
        const params: Record<string, Value> = Object.create(null);
        if (factory) for (const [key, value] of args) params[key] = value;
        this.scriptArgs = Object.freeze(params);
    }

    step(blackboard: Blackboard, delta: number): Status {
        const entering = !this.active;
        this.active = true;
        let result: Status;
        switch (this.type) {
            case "sequence": result = this.ordered(blackboard, delta, "Failure", "Success"); break;
            case "selector": result = this.ordered(blackboard, delta, "Success", "Failure"); break;
            case "parallel": result = this.parallel(blackboard, delta); break;
            case "invert": {
                const child = this.children[0].step(blackboard, delta);
                result = child === "Success" ? "Failure" : child === "Failure" ? "Success" : "Running";
                break;
            }
            case "repeat":
                result = this.children[0].step(blackboard, delta);
                if (result === "Success" && ++this.cursor < (this.args.get("count") as number)) result = "Running";
                break;
            case "forceSuccess":
                result = this.children[0].step(blackboard, delta) === "Running" ? "Running" : "Success";
                break;
            case "retry":
                result = this.children[0].step(blackboard, delta);
                if (result === "Failure" && ++this.cursor < (this.args.get("attempts") as number)) result = "Running";
                break;
            case "timeout":
                if (!entering) this.elapsed += delta;
                if (this.elapsed >= (this.args.get("seconds") as number)) {
                    this.children[0].cancel(blackboard);
                    result = "Failure";
                } else {
                    result = this.children[0].step(blackboard, delta);
                }
                break;
            case "blackboardGuard":
                if (blackboard.get(this.args.get("key") as string) === this.args.get("value")) {
                    result = this.children[0].step(blackboard, delta);
                } else {
                    this.children[0].cancel(blackboard);
                    result = "Failure";
                }
                break;
            case "wait":
                if (!entering) this.elapsed += delta;
                result = this.elapsed >= (this.args.get("seconds") as number) ? "Success" : "Running";
                break;
            case "success": result = "Success"; break;
            case "failure": result = "Failure"; break;
            case "blackboardSet":
                blackboard.set(this.args.get("key") as string, this.args.get("value") as Value);
                result = "Success";
                break;
            case "blackboardEquals": {
                const operation = (this.args.get("operator") as string | undefined) ?? "==";
                result = compareBlackboardValues(blackboard.get(this.args.get("key") as string), this.args.get("value")!, operation)
                    ? "Success" : "Failure";
                break;
            }
            default: result = this.stepScript(blackboard, delta); break;
        }
        if (result !== "Running") this.clear();
        return result;
    }

    private stepScript(blackboard: Blackboard, deltaSeconds: number): Status {
        try {
            if (!this.script) this.script = this.factory!(this.scriptArgs);
            if (!this.script || typeof this.script.tick !== "function") throw new Error("Factory returned an invalid node.");
            const status = this.script.tick({ blackboard, nodeId: this.id, deltaSeconds });
            if (status !== "Success" && status !== "Failure" && status !== "Running") {
                throw new Error("Script returned an invalid status.");
            }
            return status;
        } catch (error) {
            throw nodeError(this.id, this.type, "Tick failed. " + String(error));
        }
    }

    private ordered(blackboard: Blackboard, delta: number, stop: Status, exhausted: Status): Status {
        while (this.cursor < this.children.length) {
            const status = this.children[this.cursor].step(blackboard, delta);
            if (status === stop || status === "Running") return status;
            this.cursor++;
        }
        return exhausted;
    }

    private parallel(blackboard: Blackboard, delta: number): Status {
        if (!this.completed) this.completed = new Array<boolean>(this.children.length).fill(false);
        let waiting = false;
        for (let i = 0; i < this.children.length; i++) {
            if (this.completed[i]) continue;
            const status = this.children[i].step(blackboard, delta);
            if (status === "Failure") {
                this.cancelChildren(blackboard);
                return "Failure";
            }
            this.completed[i] = status === "Success";
            if (status === "Running") waiting = true;
        }
        return waiting ? "Running" : "Success";
    }

    cancel(blackboard: Blackboard): void {
        if (!this.active) return;
        const script = this.script;
        this.clear();
        this.cancelChildren(blackboard);
        try { script?.abort?.({ blackboard, nodeId: this.id, deltaSeconds: 0 }); }
        catch (error) { throw nodeError(this.id, this.type, "Abort failed. " + String(error)); }
    }

    private cancelChildren(blackboard: Blackboard): void {
        const errors: unknown[] = [];
        for (const child of this.children) {
            try { child.cancel(blackboard); }
            catch (error) { errors.push(error); }
        }
        if (errors.length) throw new Error("Failed to abort behavior tree nodes. " + errors.map(String).join("; "));
    }

    private clear(): void {
        this.active = false;
        this.cursor = 0;
        this.elapsed = 0;
        this.script = undefined;
        this.completed = undefined;
    }
}
