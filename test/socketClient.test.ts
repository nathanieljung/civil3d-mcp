import { test, describe, before, after, afterEach } from "node:test";
import assert from "node:assert/strict";
import { ApplicationClientConnection } from "../src/utils/SocketClient.js";
import { FakePlugin } from "./helpers/fakePlugin.js";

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
    await assert.rejects(connect().sendCommand("executeCode", {}, 150), /timed out after 150ms: executeCode/);
  });
});
