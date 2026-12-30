import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { z } from "zod";
import { withApplicationConnection } from "../utils/ConnectionManager.js";
import { createLogger } from "../utils/logger.js";

const log = createLogger("AskTool");

/** How long to wait for answers: the same as AskUserQuestion's (see approvalTool.ts). */
const QUESTION_TIMEOUT_MS = parseInt(process.env.CIVIL3D_QUESTION_TIMEOUT ?? "3300000", 10);

const OBJECT_TYPES = [
  "Alignment", "Profile", "Surface", "FeatureLine", "Corridor", "CogoPoint", "Parcel", "Pipe", "Structure",
  "Polyline", "Line", "BlockReference", "Text",
] as const;

const question = z.object({
  question: z.string().min(1).describe("The question, ending with a question mark."),
  header: z.string().max(12).optional().describe("A short label for it (12 characters at most)."),
  type: z.enum(["number", "text", "station_range", "pick", "choice"]).describe(
    "number: a value (give unit, and min/max when there are limits). text: free text. station_range: a start and " +
      "end station, typed or picked in the drawing on an alignment in plan or in a profile view (answered like " +
      "10+00.00 to 25+00.00, plus 'on alignment \"name\"' when picked). pick: the user picks an object in the drawing (give " +
      "objectType to limit it; the answer has its type, name and handle). choice: options to pick from."
  ),
  options: z.array(z.object({ label: z.string().min(1), description: z.string().optional() })).max(6).optional()
    .describe("For choice: 2 to 6 options."),
  multiSelect: z.boolean().optional().describe("For choice: allow several."),
  unit: z.string().max(12).optional().describe("For number: the unit, e.g. ft, %, ac."),
  min: z.number().optional().describe("For number: the smallest allowed value."),
  max: z.number().optional().describe("For number: the largest allowed value."),
  objectType: z.enum(OBJECT_TYPES).optional().describe("For pick: the kind of object to pick (omit for any)."),
});

/**
 * civil3d_ask: questions whose answer is a value, answered in the Claude palette's question panel
 * (docs/features/interactive-questions.md, phase 4). Claude Code's own AskUserQuestion only offers
 * choices; this adds numbers with units and limits, free text, station ranges and picking an object in
 * the drawing. Palette sessions only (CIVIL3D_APPROVAL_TOOL=1), and pre-approved there: it changes nothing.
 */
export function registerAskTool(server: McpServer) {
  server.tool(
    "civil3d_ask",
    "Ask the user for values you can't find with civil3d_query: a number with a unit, a station range, an object " +
      "to pick in the drawing, or free text (choices can be mixed in). Up to 4 questions in one call; they are " +
      "answered in the palette and the turn carries on. For plain choices AskUserQuestion is fine too. Don't ask " +
      "what a query can find, and don't ask to confirm a change.",
    { questions: z.array(question).min(1).max(4) },
    async (args) => {
      try {
        const result = await withApplicationConnection(async (client) =>
          await client.sendCommand("askUser", { questions: args.questions }, QUESTION_TIMEOUT_MS)
        );
        const text = typeof result?.text === "string" ? result.text : "";
        if (result?.answered === true && text) return { content: [{ type: "text" as const, text }] };
        const reason = typeof result?.reason === "string" && result.reason ? result.reason : "The user didn't answer.";
        return { content: [{ type: "text" as const, text: reason }] };
      } catch (error) {
        const message = error instanceof Error ? error.message : String(error);
        log.error("Ask failed", { error: message });
        return {
          content: [{ type: "text" as const, text: `The question couldn't be shown: ${message}. Ask in your reply instead.` }],
          isError: true,
        };
      }
    }
  );
}
