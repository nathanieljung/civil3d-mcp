import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { z } from "zod";
import { withApplicationConnection } from "../utils/ConnectionManager.js";
import { describeScriptError, scriptTiming } from "../utils/scriptProgress.js";
import { createLogger } from "../utils/logger.js";

const log = createLogger("QueryTool");

/**
 * civil3d_query — Executes C# code in Civil 3D in READ-ONLY mode.
 * The transaction is NOT committed — no changes are persisted.
 *
 * Same globals as civil3d_execute but safe for data retrieval.
 * Use this for listing objects, getting properties, analyzing data, etc.
 */
export function registerQueryTool(server: McpServer) {
  server.tool(
    "civil3d_query",
    "Execute C# code in Civil 3D in READ-ONLY mode (no changes saved). " +
      "Available globals: Document, CivilDoc, Database, Transaction, Editor, and SheetSets (Sheet Set Manager: " +
      "civil3d_skills category \"sheetsets\"). " +
      "All Civil 3D namespaces are auto-imported. Return a value to get results as JSON. " +
      "Use this for querying data: listing objects, getting properties, analyzing surfaces, etc." +
      " Long-running scripts are fine: there is no fixed time limit while Civil 3D is working (the server waits as long as Civil 3D reports progress, up to 30 minutes), and a script that has to wait for the user to finish a command is never run late.",
    {
      code: z.string().describe(
        "C# code to query data. Has access to Document, CivilDoc, Database, Transaction, Editor. " +
          "Example: var surfaces = new List<object>(); " +
          "foreach (ObjectId id in CivilDoc.GetSurfaceIds()) { " +
          "var s = Transaction.GetObject(id, OpenMode.ForRead) as TinSurface; " +
          'surfaces.Add(new { s.Name, s.Layer }); } return surfaces;'
      ),
      description: z.string().optional().describe(
        "Short title for this query, shown to the user as the step name (e.g. \"List surfaces\", " +
          "\"Compute EG/FG volume\"). Always provide one."
      ),
    },
    {
      title: "Query Civil 3D (read-only)",
      readOnlyHint: true,
      destructiveHint: false,
      idempotentHint: true,
      openWorldHint: false,
    },
    async (args, extra) => {
      try {
        log.debug("Executing query", { description: args.description, code: args.code });

        const timing = scriptTiming(extra);
        const result = await withApplicationConnection(async (client) =>
          await client.runScript(
            { code: args.code, readOnly: true, description: args.description },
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
        const message = describeScriptError(error, false);
        log.error("Query failed", { error: message });
        return {
          content: [{ type: "text" as const, text: `Query failed: ${message}` }],
          isError: true,
        };
      }
    }
  );
}
