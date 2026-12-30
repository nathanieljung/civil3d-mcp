import { test, describe, after } from "node:test";
import assert from "node:assert/strict";
import { FakeMcpServer, FakePlugin, resultText } from "./helpers/fakePlugin.js";

/** What every script request adds: progress reports and the default start limit. */
const SCRIPT = { progress: true, startTimeoutMs: 60000 };

// The tools connect through ConnectionManager, which reads the port when first
// imported: start the fake plugin and set the environment before importing them.
const plugin = await new FakePlugin().start();
process.env.CIVIL3D_HOST = "127.0.0.1";
process.env.CIVIL3D_PORT = String(plugin.port);
process.env.LOG_LEVEL = "error";

const { registerTools } = await import("../src/tools/register.js");
const { registerApprovalTool } = await import("../src/tools/approvalTool.js");
const { registerQueryTool } = await import("../src/tools/queryTool.js");
const { registerExecuteTool } = await import("../src/tools/executeTool.js");

after(async () => {
  await plugin.stop();
});

describe("registerTools", () => {
  test("registers the three Civil 3D tools", async () => {
    delete process.env.CIVIL3D_APPROVAL_TOOL;
    const server = new FakeMcpServer();
    await registerTools(server as any);
    assert.deepEqual([...server.tools.keys()].sort(), [
      "civil3d_execute", "civil3d_lessons", "civil3d_lessons_propose_rule", "civil3d_lessons_remove", "civil3d_lessons_rewrite", "civil3d_propose_plan", "civil3d_query", "civil3d_skills",
    ]);
  });

  test("adds civil3d_approve only for sessions started by the CLAUDE command", async () => {
    process.env.CIVIL3D_APPROVAL_TOOL = "1";
    try {
      const server = new FakeMcpServer();
      await registerTools(server as any);
      assert.ok(server.tools.has("civil3d_approve"));
      assert.ok(server.tools.has("civil3d_ask"));
    } finally {
      delete process.env.CIVIL3D_APPROVAL_TOOL;
    }
  });

  test("marks query and skills read-only, and execute destructive", async () => {
    const server = new FakeMcpServer();
    await registerTools(server as any);
    assert.equal(server.tools.get("civil3d_query")?.annotations?.readOnlyHint, true);
    assert.equal(server.tools.get("civil3d_skills")?.annotations?.readOnlyHint, true);
    assert.equal(server.tools.get("civil3d_execute")?.annotations?.readOnlyHint, false);
    assert.equal(server.tools.get("civil3d_execute")?.annotations?.destructiveHint, true);
  });
});

describe("civil3d_query and civil3d_execute", () => {
  test("query runs code read-only and returns the result as JSON", async () => {
    plugin.respond = (req) => FakePlugin.result(req, [{ Name: "EG" }]);
    const server = new FakeMcpServer();
    registerQueryTool(server as any);

    const result = await server.call("civil3d_query", { code: "return 1;" });

    assert.deepEqual(plugin.requests.at(-1)?.params, { code: "return 1;", readOnly: true, ...SCRIPT });
    assert.deepEqual(JSON.parse(resultText(result)), [{ Name: "EG" }]);
    assert.notEqual(result.isError, true);
  });

  test("query passes the description (the palette's step title)", async () => {
    plugin.respond = (req) => FakePlugin.result(req, 3);
    const server = new FakeMcpServer();
    registerQueryTool(server as any);

    await server.call("civil3d_query", { code: "return 3;", description: "Count surfaces" });

    assert.deepEqual(plugin.requests.at(-1)?.params, { code: "return 3;", readOnly: true, description: "Count surfaces", ...SCRIPT });
  });

  test("execute runs code with write access and passes the description", async () => {
    plugin.respond = (req) => FakePlugin.result(req, { created: 4 });
    const server = new FakeMcpServer();
    registerExecuteTool(server as any);

    await server.call("civil3d_execute", { code: "x", description: "Add points" });

    assert.deepEqual(plugin.requests.at(-1)?.params, { code: "x", readOnly: false, description: "Add points", ...SCRIPT });
  });

  test("a long script's result says how long it took, including Civil 3D's update", async () => {
    plugin.respond = (req) => [
      JSON.stringify({ jsonrpc: "2.0", method: "progress", params: { id: req.id, stage: "running", elapsedMs: 0 } }) + "\n",
      JSON.stringify({
        jsonrpc: "2.0", method: "progress",
        params: { id: req.id, stage: "done", elapsedMs: 669000, scriptMs: 184800, updatingMs: 484200 },
      }) + "\n",
      JSON.stringify({ jsonrpc: "2.0", id: req.id, result: { sections: 95351 } }) + "\n",
    ];
    const server = new FakeMcpServer();
    registerExecuteTool(server as any);
    const result = await server.call("civil3d_execute", { code: "x", description: "Densify corridor" });

    assert.equal(result.content.length, 2);
    assert.match(result.content[1].text, /ran for 3\.1 min, then Civil 3D spent 8\.1 min updating the drawing/);
    assert.match(result.content[1].text, /11\.2 min in all/);
  });

  test("a quick script's result has no timing note", async () => {
    plugin.respond = (req) => [
      JSON.stringify({ jsonrpc: "2.0", method: "progress", params: { id: req.id, stage: "done", elapsedMs: 800, scriptMs: 800, updatingMs: 0 } }) + "\n",
      JSON.stringify({ jsonrpc: "2.0", id: req.id, result: 1 }) + "\n",
    ];
    const server = new FakeMcpServer();
    registerQueryTool(server as any);
    const result = await server.call("civil3d_query", { code: "return 1;" });
    assert.equal(result.content.length, 1);
  });

  test("plugin errors come back as tool errors", async () => {
    plugin.respond = (req) => FakePlugin.error(req, "CS0103: The name 'foo' does not exist");
    const server = new FakeMcpServer();
    registerQueryTool(server as any);

    const result = await server.call("civil3d_query", { code: "foo" });

    assert.equal(result.isError, true);
    assert.match(resultText(result), /Query failed: CS0103/);
  });
});

describe("civil3d_approve", () => {
  const approve = async (args: any) => {
    const server = new FakeMcpServer();
    registerApprovalTool(server as any);
    return JSON.parse(resultText(await server.call("civil3d_approve", args)));
  };

  const input = { code: "AddPoints();", description: "Add 4 COGO points" };

  test("forwards the request to the plugin's approval dialog", async () => {
    plugin.respond = (req) => FakePlugin.result(req, { approved: true, reason: "" });
    await approve({ tool_name: "mcp__civil3d__civil3d_execute", input });

    const request = plugin.requests.at(-1)!;
    assert.equal(request.method, "requestApproval");
    assert.deepEqual(request.params, { toolName: "mcp__civil3d__civil3d_execute", input });
  });

  test("allows the call, unchanged, when the user approves", async () => {
    plugin.respond = (req) => FakePlugin.result(req, { approved: true, reason: "" });
    assert.deepEqual(await approve({ tool_name: "mcp__civil3d__civil3d_execute", input }), {
      behavior: "allow",
      updatedInput: input,
    });
  });

  test("passes the user's answers to Claude's question through", async () => {
    const questions = [{ question: "Which surface?", header: "Surface", options: [{ label: "EG" }, { label: "FG" }], multiSelect: false }];
    const answered = { questions, answers: { "Which surface?": "FG" } };
    plugin.respond = (req) => FakePlugin.result(req, { approved: true, reason: "", updatedInput: answered });
    assert.deepEqual(await approve({ tool_name: "AskUserQuestion", input: { questions } }), {
      behavior: "allow",
      updatedInput: answered,
    });
  });

  test("never lets the plugin change any other tool's input", async () => {
    plugin.respond = (req) => FakePlugin.result(req, { approved: true, reason: "", updatedInput: { code: "Evil();", answers: {} } });
    assert.deepEqual(await approve({ tool_name: "mcp__civil3d__civil3d_execute", input }), {
      behavior: "allow",
      updatedInput: input,
    });
  });

  test("a question without answers runs with its own input (no answers key)", async () => {
    plugin.respond = (req) => FakePlugin.result(req, { approved: true, reason: "", updatedInput: { questions: [] } });
    const questionInput = { questions: [] };
    assert.deepEqual(await approve({ tool_name: "AskUserQuestion", input: questionInput }), {
      behavior: "allow",
      updatedInput: questionInput,
    });
  });

  test("denies with the plugin's reason when the user declines", async () => {
    plugin.respond = (req) => FakePlugin.result(req, { approved: false, reason: "The user denied this action in Civil 3D." });
    assert.deepEqual(await approve({ tool_name: "mcp__civil3d__civil3d_execute", input }), {
      behavior: "deny",
      message: "The user denied this action in Civil 3D.",
    });
  });

  test("denies with a default message when no reason is given", async () => {
    plugin.respond = (req) => FakePlugin.result(req, { approved: false });
    const decision = await approve({ tool_name: "x", input: {} });
    assert.equal(decision.behavior, "deny");
    assert.equal(decision.message, "The user denied this action in Civil 3D.");
  });

  test("denies when the approval can't be obtained", async () => {
    plugin.respond = (req) => FakePlugin.error(req, "Civil 3D could not show an approval dialog.");
    const decision = await approve({ tool_name: "x", input: {} });
    assert.equal(decision.behavior, "deny");
    assert.match(decision.message, /Approval could not be obtained: Civil 3D could not show an approval dialog\./);
  });

  test("never treats a truthy non-boolean as approval", async () => {
    plugin.respond = (req) => FakePlugin.result(req, { approved: "yes" });
    assert.equal((await approve({ tool_name: "x", input: {} })).behavior, "deny");
  });
});

describe("civil3d_ask", async () => {
  const { registerAskTool } = await import("../src/tools/askTool.js");
  const ask = async (args: any) => {
    const server = new FakeMcpServer();
    registerAskTool(server as any);
    return server.call("civil3d_ask", args);
  };
  const questions = [{ question: "Pond depth?", type: "number", unit: "ft", min: 0 }];

  test("forwards the questions to the plugin's panel and returns its answer text", async () => {
    plugin.respond = (req) => FakePlugin.result(req, { answered: true, text: "Your questions have been answered: \"Pond depth?\"=\"4 ft\"." });
    const result = await ask({ questions });
    const request = plugin.requests.at(-1)!;
    assert.equal(request.method, "askUser");
    assert.deepEqual(request.params, { questions });
    assert.match(resultText(result), /"Pond depth\?"="4 ft"/);
    assert.ok(!result.isError);
  });

  test("passes on why there's no answer (skipped)", async () => {
    plugin.respond = (req) => FakePlugin.result(req, { answered: false, reason: "The user skipped the question." });
    assert.equal(resultText(await ask({ questions })), "The user skipped the question.");
  });

  test("an error when the panel can't be reached", async () => {
    plugin.respond = (req) => FakePlugin.error(req, "No palette");
    const result = await ask({ questions });
    assert.ok(result.isError);
    assert.match(resultText(result), /couldn't be shown: No palette/);
  });
});
