import { test } from "node:test";
import assert from "node:assert/strict";
import { closedPort } from "./helpers/fakePlugin.js";

// ConnectionManager reads its settings when it is first imported, and each test
// file runs in its own process, so set them before importing.
const port = await closedPort();
process.env.CIVIL3D_HOST = "127.0.0.1";
process.env.CIVIL3D_PORT = String(port);
process.env.CIVIL3D_CONNECT_TIMEOUT = "2000";
process.env.LOG_LEVEL = "error";

const { withApplicationConnection } = await import("../src/utils/ConnectionManager.js");

test("explains how to fix it when the plugin isn't running", async () => {
  let ran = false;
  await assert.rejects(
    withApplicationConnection(async () => {
      ran = true;
    }),
    (error: Error) => {
      assert.match(error.message, new RegExp(`Failed to connect to Civil 3D plugin at 127\\.0\\.0\\.1:${port}`));
      assert.match(error.message, /NETLOAD/);
      return true;
    }
  );
  assert.equal(ran, false, "the operation must not run without a connection");
});
