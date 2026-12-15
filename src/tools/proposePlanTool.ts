import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { z } from "zod";

/**
 * civil3d_propose_plan: a marker for plan-first mode. Claude calls it once, with the numbered plan,
 * only when the plan includes at least one drawing change (a civil3d_execute step). The palette
 * shows the Go / Adjust plan buttons only for turns that called it. It changes nothing.
 */
export function registerProposePlanTool(server: McpServer) {
  server.tool(
    "civil3d_propose_plan",
    "Plan-first mode only. Call once, at the end of your reply, when the plan contains at least one drawing change " +
      "(a civil3d_execute step); the user then sees Go and Adjust plan buttons. Do NOT call it for answers, questions, " +
      "lessons, notes or read-only results. It changes nothing in the drawing.",
    {
      steps: z.array(z.string()).min(1).describe("The numbered plan's steps, one string each (the changes only)."),
    },
    async (args) => ({
      content: [{ type: "text" as const, text: `Plan shown to the user (${args.steps.length} steps). Wait for their approval.` }],
    }),
  );
}
