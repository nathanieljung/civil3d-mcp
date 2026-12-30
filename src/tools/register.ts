import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { registerExecuteTool } from "./executeTool.js";
import { registerQueryTool } from "./queryTool.js";
import { registerSkillsTool } from "./skillsTool.js";
import { registerApprovalTool } from "./approvalTool.js";
import { registerLessonsTool } from "./lessonsTool.js";
import { registerProposePlanTool } from "./proposePlanTool.js";
import { registerAskTool } from "./askTool.js";

/**
 * Register the 3 meta-tools for code execution architecture.
 *
 * - civil3d_execute: Write operations (committed transaction)
 * - civil3d_query: Read-only operations (no commit)
 * - civil3d_skills: Browse/search/read code skill templates
 */
export async function registerTools(server: McpServer) {
  registerExecuteTool(server);
  registerQueryTool(server);
  registerSkillsTool(server);
  // Lessons from earlier sessions: civil3d_lessons, and civil3d_lessons_rewrite for compaction
  registerLessonsTool(server);
  // Plan-first marker: the palette shows Go only after this call
  registerProposePlanTool(server);

  // Only for headless sessions launched by the plugin's CLAUDE command.
  if (process.env.CIVIL3D_APPROVAL_TOOL === "1") {
    registerApprovalTool(server);
    // Questions with typed answers, shown in the palette's question panel
    registerAskTool(server);
  }
}
