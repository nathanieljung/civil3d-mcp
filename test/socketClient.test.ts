import { test, describe, before, after, afterEach } from "node:test";
import assert from "node:assert/strict";
import { ApplicationClientConnection, CommandTimeoutError, ScriptProgress, setUnresponsiveSince } from "../src/utils/SocketClient.js";
import { FakePlugin, RpcRequest } from "./helpers/fakePlugin.js";

/** One line of the plugin's newline-delimited replies. */
const line = (message: unknown) => JSON.stringify(message) + "\n";
const progress = (req: RpcRequest, stage: "waiting" | "running", elapsedMs: number, detail?: string) =>
  line({ jsonrpc: "2.0", method: "progress", params: { id: req.id, stage, elapsedMs, detail } });

describe("ApplicationClientConnection.sendCommand", () => {
  let plugin: FakePlugin;
  let client: ApplicationClientConnection | undefined;

  before(async () => {
    plugin = await new FakePlugin().start();
  });

  after(async () => {
    await plugin.stop();
  });

  afterEach(() => {
    client?.disconnect();
    client = undefined;
  });

  const connect = () => (client = new ApplicationClientConnection("127.0.0.1", plugin.port));

  test("sends a JSON-RPC request and resolves with the result", async () => {
    plugin.respond = (req) => FakePlugin.result(req, { surfaces: ["EG", "FG"] });

    const result = await connect().sendCommand("executeCode", { code: "return 1;", readOnly: true });

    assert.deepEqual(result, { surfaces: ["EG", "FG"] });
    const request = plugin.requests.at(-1)!;
    assert.equal(request.jsonrpc, "2.0");
    assert.equal(request.method, "executeCode");
    assert.deepEqual(request.params, { code: "return 1;", readOnly: true });
    assert.ok(request.id);
  });

  test("rejects with the plugin's error message", async () => {
    plugin.respond = (req) => FakePlugin.error(req, "No drawing is open.");
    await assert.rejects(connect().sendCommand("executeCode", {}), /No drawing is open\./);
  });

  test("reassembles a response that arrives in several chunks", async () => {
    plugin.respond = (req) => {
      const full = FakePlugin.result(req, { text: "x".repeat(5000) });
      return [full.slice(0, 100), full.slice(100, 3000), full.slice(3000)];
    };

    const result = await connect().sendCommand("executeCode", {});
    assert.equal(result.text.length, 5000);
  });

  test("times out when the plugin never answers", async () => {
    plugin.respond = () => null;
    await assert.rejects(connect().sendCommand("executeCode", {}, 150), (e: any) =>
      e instanceof CommandTimeoutError && e.kind === "no-answer" && /timed out after 150ms: executeCode/.test(e.message));
  });

  test("reads newline-delimited progress, then the response", async () => {
    plugin.respond = (req) => [
      progress(req, "waiting", 0, "the OFFSET command is active in Civil 3D"),
      progress(req, "running", 0) + progress(req, "running", 5000),
      line({ jsonrpc: "2.0", id: req.id, result: { done: true } }),
    ];
    const seen: ScriptProgress[] = [];
    const result = await connect().sendCommand("executeCode", {}, 1000, { onProgress: (p) => seen.push(p) });

    assert.deepEqual(result, { done: true });
    assert.deepEqual(seen.map((p) => p.stage), ["waiting", "running", "running"]);
    assert.equal(seen[0].detail, "the OFFSET command is active in Civil 3D");
  });

  test("a script that keeps reporting outlives the overall timeout", async () => {
    // Overall timeout 100ms, but reports every 20ms for ~200ms
    plugin.respond = (req) => [
      ...Array.from({ length: 10 }, (_, i) => progress(req, "running", i * 20)),
      line({ jsonrpc: "2.0", id: req.id, result: 42 }),
    ];
    const result = await connect().sendCommand("executeCode", {}, 100, { heartbeatTimeoutMs: 100, runTimeoutMs: 0 });
    assert.equal(result, 42);
  });

  test("fails as 'silent' when a running script stops reporting", async () => {
    plugin.respond = (req) => progress(req, "running", 0);
    await assert.rejects(
      connect().sendCommand("executeCode", {}, 1000, { heartbeatTimeoutMs: 100, runTimeoutMs: 0 }),
      (e: any) => e instanceof CommandTimeoutError && e.kind === "silent" && /while the script was running/.test(e.message)
    );
  });

  test("says a script waiting to start did not run when the plugin goes quiet", async () => {
    plugin.respond = (req) => progress(req, "waiting", 0, "busy");
    await assert.rejects(
      connect().sendCommand("executeCode", {}, 1000, { heartbeatTimeoutMs: 100 }),
      (e: any) => e instanceof CommandTimeoutError && e.kind === "silent" && /It did not run/.test(e.message)
    );
  });

  test("stops waiting at the run limit and says the script may still change the drawing", async () => {
    plugin.respond = (req) => Array.from({ length: 20 }, (_, i) => progress(req, "running", i * 20));
    await assert.rejects(
      connect().sendCommand("executeCode", {}, 1000, { heartbeatTimeoutMs: 1000, runTimeoutMs: 150 }),
      (e: any) => e instanceof CommandTimeoutError && e.kind === "still-running" && /Don't run it again/.test(e.message)
    );
  });

  test("after a timeout, runScript sends nothing while Civil 3D doesn't answer a health check", async () => {
    process.env.CIVIL3D_HEALTH_TIMEOUT = "150";
    setUnresponsiveSince(Date.now() - 60000);
    plugin.respond = () => null;
    const before = plugin.requests.length;
    await assert.rejects(
      connect().runScript({ code: "return 1;", readOnly: true }),
      (e: any) => e instanceof CommandTimeoutError && e.kind === "unresponsive" && /was not sent/.test(e.message) && /1 min ago/.test(e.message)
    );
    assert.deepEqual(plugin.requests.slice(before).map((r) => r.method), ["getCivil3DHealth"]);
    setUnresponsiveSince(undefined);
  });

  test("after a timeout, runScript continues once Civil 3D answers again", async () => {
    setUnresponsiveSince(Date.now());
    plugin.respond = (req) => line({ jsonrpc: "2.0", id: req.id, result: req.method === "getCivil3DHealth" ? { connected: true } : 7 });
    const before = plugin.requests.length;
    assert.equal(await connect().runScript({ code: "return 7;", readOnly: true }), 7);
    assert.deepEqual(plugin.requests.slice(before).map((r) => r.method), ["getCivil3DHealth", "executeCode"]);
    // Cleared: the next script goes straight through
    client?.disconnect();
    const next = plugin.requests.length;
    await connect().runScript({ code: "return 7;", readOnly: true });
    assert.deepEqual(plugin.requests.slice(next).map((r) => r.method), ["executeCode"]);
  });

  test("runScript asks for progress and the start limit", async () => {
    plugin.respond = (req) => line({ jsonrpc: "2.0", id: req.id, result: 1 });
    await connect().runScript({ code: "return 1;", readOnly: true });
    assert.deepEqual(plugin.requests.at(-1)!.params, { code: "return 1;", readOnly: true, progress: true, startTimeoutMs: 60000 });
  });
});
