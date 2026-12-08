import { CommandTimeoutError, ScriptProgress, formatDuration } from "./SocketClient.js";
import { createLogger } from "./logger.js";

const log = createLogger("ScriptProgress");

/** The part of the MCP SDK's request handler "extra" argument used here. */
interface ToolExtra {
  _meta?: { progressToken?: string | number };
  sendNotification?: (notification: any) => Promise<void>;
}

/**
 * Forwards the plugin's progress reports to the MCP client as progress notifications
 * (when it asked for them with a progress token), so a long script doesn't look stuck.
 */
export function progressReporter(extra?: ToolExtra): (progress: ScriptProgress) => void {
  let count = 0;
  return (progress) => {
    log.debug("Script progress", { ...progress });
    if (progress.stage === "done") return;
    const token = extra?._meta?.progressToken;
    if (token === undefined || !extra?.sendNotification) return;
    const message =
      progress.stage === "waiting"
        ? `Waiting for Civil 3D: ${progress.detail ?? "the command line is busy"}`
        : `Running in Civil 3D (${formatDuration(progress.elapsedMs)})`;
    extra
      .sendNotification({ method: "notifications/progress", params: { progressToken: token, progress: ++count, message } })
      .catch(() => {});
  };
}

/** Results shorter than this get no timing note. */
const TIMING_NOTE_MS = 30000;

/** "45s", "3.1 min" */
function minutes(ms: number): string {
  return ms < 60000 ? `${Math.round(ms / 1000)}s` : `${(ms / 60000).toFixed(1)} min`;
}

/**
 * Collects the plugin's final timing report and turns it into a note for long scripts, so
 * Claude knows the real duration (the script's own stopwatch misses the time Civil 3D spends
 * finishing the command) and that long scripts are fine.
 */
export function scriptTiming(extra?: ToolExtra) {
  const forward = progressReporter(extra);
  let done: ScriptProgress | undefined;
  return {
    onProgress: (progress: ScriptProgress) => {
      if (progress.stage === "done") done = progress;
      forward(progress);
    },
    /** A line for the tool result, or null for quick scripts (and older plugins). */
    note(): string | null {
      if (!done || done.elapsedMs < TIMING_NOTE_MS) return null;
      const script = done.scriptMs ?? done.elapsedMs;
      const updating = done.updatingMs ?? 0;
      return (
        `Timing: the script ran for ${minutes(script)}` +
        (updating >= 5000 ? `, then Civil 3D spent ${minutes(updating)} updating the drawing (regenerating and rebuilding what changed)` : "") +
        `; ${minutes(done.elapsedMs)} in all. There is no fixed time limit while Civil 3D is working.`
      );
    },
  };
}

/**
 * The text Claude sees when a script fails. Timeouts say what happened: whether the script
 * never started (safe to retry), is still running (don't retry), or the outcome is unknown.
 */
export function describeScriptError(error: unknown, write: boolean): string {
  const message = error instanceof Error ? error.message : String(error);
  if (!(error instanceof CommandTimeoutError) || error.kind !== "no-answer") return message;
  // An older plugin that doesn't report progress: it can't say which it was
  return (
    `${message}. Civil 3D didn't answer in time: either its command line was busy (a command running, text typed, ` +
    `a prompt or dialog open) so the script never started, or the script took longer than the limit.` +
    (write ? " Check the drawing with civil3d_query before running it again, since it may have made changes." : "")
  );
}
