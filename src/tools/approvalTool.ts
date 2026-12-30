import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { z } from "zod";
import { withApplicationConnection } from "../utils/ConnectionManager.js";
import { createLogger } from "../utils/logger.js";

const log = createLogger("ApprovalTool");

/** How long to wait for the user to answer the approval dialog in Civil 3D. */
const APPROVAL_TIMEOUT_MS = parseInt(process.env.CIVIL3D_APPROVAL_TIMEOUT ?? "900000", 10);

/**
 * How long to wait for an answer to Claude's question (AskUserQuestion, answered in the palette).
 * Longer than an approval, but under Claude Code's MCP_TOOL_TIMEOUT (1 h in the palette); the
 * plugin closes the question after 50 min, before this runs out.
 */
const QUESTION_TIMEOUT_MS = parseInt(process.env.CIVIL3D_QUESTION_TIMEOUT ?? "3300000", 10);

/** Claude Code's built-in question tool: its call comes here so the palette can collect the answers. */
export const ASK_USER_QUESTION = "AskUserQuestion";

/**
 * civil3d_approve — permission-prompt handler for headless Claude Code sessions
 * started by the plugin's CLAUDE command (`--permission-prompt-tool`).
 *
 * Claude Code calls this whenever a tool call needs the user's permission
 * (e.g. civil3d_execute). The request is forwarded to the plugin, which shows an
 * approval dialog inside Civil 3D. Only registered when CIVIL3D_APPROVAL_TOOL=1,
 * so external clients (Claude Code / Claude Desktop windows) are unaffected and
 * keep using their own approval prompts.
 */
export function registerApprovalTool(server: McpServer) {
  server.tool(
    "civil3d_approve",
    "Internal permission handler for the Civil 3D CLAUDE command. Do not call this tool directly.",
    {
      tool_name: z.string().describe("Name of the tool requesting permission."),
      input: z.record(z.string(), z.unknown()).describe("Input the tool will run with."),
      tool_use_id: z.string().optional(),
    },
    async (args) => {
      let approved = false;
      let reason = "";
      // For AskUserQuestion: the input with the user's answers added
      let updatedInput: Record<string, unknown> | undefined;

      try {
        const result = await withApplicationConnection(async (client) =>
          await client.sendCommand(
            "requestApproval",
            { toolName: args.tool_name, input: args.input },
            args.tool_name === ASK_USER_QUESTION ? QUESTION_TIMEOUT_MS : APPROVAL_TIMEOUT_MS
          )
        );
        approved = result?.approved === true;
        reason = typeof result?.reason === "string" ? result.reason : "";
        updatedInput = pickUpdatedInput(args.tool_name, result?.updatedInput);
      } catch (error) {
        reason = `Approval could not be obtained: ${error instanceof Error ? error.message : String(error)}`;
        log.error("Approval request failed", { error: reason });
      }

      log.info("Approval decision", { tool: args.tool_name, approved });

      const decision = approved
        ? { behavior: "allow", updatedInput: updatedInput ?? args.input }
        : { behavior: "deny", message: reason || "The user denied this action in Civil 3D." };

      return { content: [{ type: "text" as const, text: JSON.stringify(decision) }] };
    }
  );
}

/**
 * The plugin may change a call's input only for AskUserQuestion (to add the answers), and only by
 * adding "answers": every other tool runs with exactly the input that was approved.
 */
export function pickUpdatedInput(toolName: string, updated: unknown): Record<string, unknown> | undefined {
  if (toolName !== ASK_USER_QUESTION) return undefined;
  if (!updated || typeof updated !== "object" || Array.isArray(updated)) return undefined;
  const answers = (updated as Record<string, unknown>).answers;
  if (!answers || typeof answers !== "object" || Array.isArray(answers)) return undefined;
  return updated as Record<string, unknown>;
}
