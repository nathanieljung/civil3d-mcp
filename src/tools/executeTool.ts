import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { z } from "zod";
import { withApplicationConnection } from "../utils/ConnectionManager.js";
import { describeScriptError, scriptTiming } from "../utils/scriptProgress.js";
import { createLogger } from "../utils/logger.js";

const log = createLogger("ExecuteTool");

/**
 * civil3d_execute — Executes C# code in Civil 3D with WRITE access.
 * The code runs inside a transaction that gets committed on success.
 *
 * Available globals in the script:
 *   - Document (active AutoCAD document)
 *   - CivilDoc (active Civil 3D document)
 *   - Database (document database)
 *   - Transaction (active transaction — auto-committed)
 *   - Editor (document editor)
 *   - SheetSets (Sheet Set Manager: list, read, preview and apply renumbering)
 *
 * The script can use all Civil 3D and AutoCAD namespaces (auto-imported).
 * Return a value to send it back as JSON to the AI.
 */
export function registerExecuteTool(server: McpServer) {
  server.tool(
    "civil3d_execute",
    "Execute C# code in Civil 3D with write access. The code runs inside a committed transaction. " +
      "Available globals: Document, CivilDoc, Database, Transaction, Editor, and SheetSets (Sheet Set Manager: " +
      "civil3d_skills category \"sheetsets\"). " +
      "All Civil 3D namespaces are auto-imported. Return a value to get results back as JSON. " +
      "Use this for operations that MODIFY the drawing (create, edit, delete objects)." +
      " Long-running scripts are fine: there is no fixed time limit while Civil 3D is working (the server waits as long as Civil 3D reports progress, up to 30 minutes), and a script that has to wait for the user to finish a command is never run late.",
    {
      code: z.string().describe(
        "C# code to execute. Has access to Document, CivilDoc, Database, Transaction, Editor. " +
          "Example: var id = TinSurface.Create(Database, \"MySurface\"); return new { success = true };"
      ),
      description: z.string().optional().describe(
        "Short title for this change, shown to the user as the step name and in the approval " +
          "dialog (e.g. \"Add volume label\"). Always provide one."
      ),
    },
    {
      title: "Modify Civil 3D drawing",
      readOnlyHint: false,
      destructiveHint: true,
      idempotentHint: false,
      openWorldHint: false,
    },
    async (args, extra) => {
      try {
        log.info("Executing write operation", { description: args.description });
        log.debug("Code", { code: args.code });

        const timing = scriptTiming(extra);
        const result = await withApplicationConnection(async (client) =>
          await client.runScript(
            { code: args.code, readOnly: false, description: args.description },
            timing.onProgress
          )
        );

        const note = timing.note();
        return {
          content: [
            {
              type: "text" as const,
              text: JSON.stringify(result, null, 2),
            },
            ...(note ? [{ type: "text" as const, text: note }] : []),
          ],
        };
      } catch (error) {
        const message = describeScriptError(error, true);
        log.error("Execute failed", { error: message });
        return {
          content: [{ type: "text" as const, text: `Execution failed: ${message}` }],
          isError: true,
        };
      }
    }
  );
}
