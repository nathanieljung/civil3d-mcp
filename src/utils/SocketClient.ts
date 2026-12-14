import * as net from "net";
import { createLogger } from "./logger.js";

const log = createLogger("SocketClient");
const COMMAND_TIMEOUT_MS = parseInt(process.env.CIVIL3D_COMMAND_TIMEOUT ?? "120000", 10);
/** How long a script may wait for Civil 3D's command line before the plugin gives it up. */
const START_TIMEOUT_MS = parseInt(process.env.CIVIL3D_START_TIMEOUT ?? "60000", 10);
/** How long a running script may take before the server stops waiting (0 = no limit). */
const RUN_TIMEOUT_MS = parseInt(process.env.CIVIL3D_RUN_TIMEOUT ?? "1800000", 10);
/** The plugin reports every 5s; this long without a report means Civil 3D stopped responding. */
const HEARTBEAT_TIMEOUT_MS = parseInt(process.env.CIVIL3D_HEARTBEAT_TIMEOUT ?? "30000", 10);

/** A progress report from the plugin while a script waits for the command line or runs. */
export interface ScriptProgress {
  /** "done" comes last, just before the response, with how the time split. */
  stage: "waiting" | "running" | "done";
  elapsedMs: number;
  /** Why the script is waiting, e.g. "the OFFSET command is active in Civil 3D". */
  detail?: string;
  /** done: how long the script's code ran. */
  scriptMs?: number;
  /** done: how long Civil 3D then spent finishing the command (regenerating, rebuilding). */
  updatingMs?: number;
}

export interface CommandOptions {
  /** Called for each progress report (only sent when params.progress is true). */
  onProgress?: (progress: ScriptProgress) => void;
  /** Once the plugin reports progress: fail when it goes quiet this long. */
  heartbeatTimeoutMs?: number;
  /** Once the script runs: stop waiting after this long (0 = no limit). */
  runTimeoutMs?: number;
}

/** Why a command gave up, so the tools can tell Claude what it means. */
export type TimeoutKind = "no-answer" | "silent" | "still-running" | "unresponsive";

/**
 * When a script last timed out (this server process lives for one palette turn or one Claude
 * session). Until Civil 3D answers a health check, further scripts aren't sent: they would only
 * queue behind whatever is blocking it (an error dialog, a frozen command).
 */
let unresponsiveSince: number | undefined;

/** For tests: set or clear (undefined) the time of an earlier timeout. */
export function setUnresponsiveSince(time: number | undefined): void {
  unresponsiveSince = time;
}

export class CommandTimeoutError extends Error {
  constructor(message: string, readonly kind: TimeoutKind) {
    super(message);
    this.name = "CommandTimeoutError";
  }
}

/** "45s", "3 min", "1 h 30 min" */
export function formatDuration(ms: number): string {
  const seconds = Math.round(ms / 1000);
  if (seconds < 60) return `${seconds}s`;
  const minutes = Math.round(seconds / 60);
  if (minutes < 60) return `${minutes} min`;
  return `${Math.floor(minutes / 60)} h` + (minutes % 60 ? ` ${minutes % 60} min` : "");
}

export class ApplicationClientConnection {
  host: string;
  port: number;
  socket: net.Socket;
  isConnected: boolean = false;
  responseCallbacks: Map<string, (response: string) => void> = new Map();
  progressCallbacks: Map<string, (progress: ScriptProgress) => void> = new Map();
  buffer: string = "";

  constructor(host: string, port: number) {
    this.host = host;
    this.port = port;
    this.socket = new net.Socket();
    this.setupSocketListeners();
  }

  private setupSocketListeners(): void {
    this.socket.on("connect", () => {
      this.isConnected = true;
      log.info("Connected", { host: this.host, port: this.port });
    });

    this.socket.on("data", (data) => {
      this.buffer += data.toString();
      this.processBuffer();
    });

    this.socket.on("close", () => {
      this.isConnected = false;
      log.debug("Connection closed");
    });

    this.socket.on("error", (error) => {
      log.error("Connection error", { error: String(error) });
      this.isConnected = false;
    });
  }

  /**
   * The plugin sends one JSON object per line (progress reports, then the response).
   * Older plugins send a single object with no newline: parse the rest when it is complete.
   */
  private processBuffer(): void {
    let newline: number;
    while ((newline = this.buffer.indexOf("\n")) >= 0) {
      const line = this.buffer.slice(0, newline).trim();
      this.buffer = this.buffer.slice(newline + 1);
      if (line) this.handleMessage(line);
    }
    if (!this.buffer.trim()) return;
    try {
      JSON.parse(this.buffer);
    } catch {
      return; // incomplete: wait for more data
    }
    const message = this.buffer;
    this.buffer = "";
    this.handleMessage(message);
  }

  public connect(): boolean {
    if (this.isConnected) {
      return true;
    }

    try {
      this.socket.connect(this.port, this.host);
      return true;
    } catch (error) {
      log.error("Failed to connect", { host: this.host, port: this.port, error: String(error) });
      return false;
    }
  }

  public disconnect(): void {
    this.socket.end();
    this.isConnected = false;
  }

  private generateRequestId(): string {
    return Date.now().toString() + Math.random().toString().substring(2, 8);
  }

  private handleMessage(data: string): void {
    try {
      const message = JSON.parse(data);
      if (message.method === "progress") {
        this.progressCallbacks.get(String(message.params?.id))?.(message.params);
        return;
      }
    } catch (error) {
      log.error("Error parsing message", { error: String(error) });
      return;
    }
    this.handleResponse(data);
  }

  private handleResponse(responseData: string): void {
    try {
      const response = JSON.parse(responseData);
      const requestId = response.id || "default";

      const callback = this.responseCallbacks.get(requestId);
      if (callback) {
        callback(responseData);
        this.responseCallbacks.delete(requestId);
      }
    } catch (error) {
      log.error("Error parsing response", { error: String(error) });
    }
  }

  /**
   * Send a JSON-RPC command to the Civil 3D plugin and wait for a response.
   */
  public sendCommand(
    command: string,
    params: any = {},
    timeoutMs: number = COMMAND_TIMEOUT_MS,
    options: CommandOptions = {}
  ): Promise<any> {
    return new Promise((resolve, reject) => {
      try {
        if (!this.isConnected) {
          this.connect();
        }

        const requestId = this.generateRequestId();

        const commandObj = {
          jsonrpc: "2.0",
          method: command,
          params: params,
          id: requestId,
        };

        let timer: NodeJS.Timeout | undefined;
        let runTimer: NodeJS.Timeout | undefined;
        let running = false;
        const clearTimers = () => {
          clearTimeout(timer);
          clearTimeout(runTimer);
          this.progressCallbacks.delete(requestId);
        };
        const fail = (error: CommandTimeoutError) => {
          if (!this.responseCallbacks.has(requestId)) return;
          this.responseCallbacks.delete(requestId);
          clearTimers();
          log.warn("Command timed out", { method: command, requestId, kind: error.kind });
          reject(error);
        };
        const arm = (ms: number, error: () => CommandTimeoutError) => {
          clearTimeout(timer);
          timer = setTimeout(() => fail(error()), ms);
        };

        const heartbeatMs = options.heartbeatTimeoutMs ?? HEARTBEAT_TIMEOUT_MS;
        const runMs = options.runTimeoutMs ?? RUN_TIMEOUT_MS;
        this.progressCallbacks.set(requestId, (progress) => {
          options.onProgress?.(progress);
          if (progress.stage === "running" && !running) {
            running = true;
            if (runMs > 0) {
              runTimer = setTimeout(() => fail(new CommandTimeoutError(
                `Civil 3D is still running the script after ${formatDuration(runMs)}, so the server stopped waiting. ` +
                  `Its result is unknown: it may still finish and change the drawing. Don't run it again; once Civil 3D ` +
                  `responds, check the drawing with civil3d_query. (CIVIL3D_RUN_TIMEOUT sets how long to wait.)`,
                "still-running"
              )), runMs);
            }
          }
          // Civil 3D is alive: give up only if the reports stop
          arm(heartbeatMs, () => new CommandTimeoutError(
            running
              ? `Civil 3D stopped responding while the script was running (${formatDuration(progress.elapsedMs)} in). ` +
                  `Its result is unknown; check the drawing with civil3d_query before running it again.`
              : `Civil 3D stopped responding while the script waited to start. It did not run.`,
            "silent"
          ));
        });

        this.responseCallbacks.set(requestId, (responseData) => {
          // Answered: drop the timeouts so they can't keep the process alive
          clearTimers();
          try {
            const response = JSON.parse(responseData);
            if (response.error) {
              reject(
                new Error(response.error.message || "Unknown error from Civil 3D plugin")
              );
            } else {
              resolve(response.result);
            }
          } catch (error) {
            if (error instanceof Error) {
              reject(new Error(`Failed to parse response: ${error.message}`));
            } else {
              reject(new Error(`Failed to parse response: ${String(error)}`));
            }
          }
        });

        const commandString = JSON.stringify(commandObj);
        log.debug("Sending command", { method: command, requestId });
        this.socket.write(commandString);

        // Until the plugin reports progress: one overall timeout (older plugins never report)
        arm(timeoutMs, () => new CommandTimeoutError(`Command timed out after ${timeoutMs}ms: ${command}`, "no-answer"));
      } catch (error) {
        reject(error);
      }
    });
  }

  /**
   * Run a script (executeCode) with progress reports: the plugin says whether the script is
   * waiting for Civil 3D's command line or running, gives up a script that can't start, and
   * the server waits as long as a running script keeps reporting.
   */
  public async runScript(
    params: { code: string; readOnly: boolean; description?: string },
    onProgress?: (progress: ScriptProgress) => void
  ): Promise<any> {
    if (unresponsiveSince !== undefined) {
      const since = unresponsiveSince;
      try {
        // How long the health check may take (read per call so tests can shorten it)
        await this.sendCommand("getCivil3DHealth", {}, parseInt(process.env.CIVIL3D_HEALTH_TIMEOUT ?? "10000", 10));
        unresponsiveSince = undefined;
        log.info("Civil 3D responds again");
      } catch {
        throw new CommandTimeoutError(
          `Civil 3D still isn't responding (a script timed out ${formatDuration(Date.now() - since)} ago), so this script ` +
            `was not sent. Don't retry yet: ask the user to check Civil 3D for an error dialog, a running command or a ` +
            `prompt, close it, and then tell you to continue.`,
          "unresponsive"
        );
      }
    }
    try {
      return await this.sendCommand(
        "executeCode",
        { ...params, progress: true, startTimeoutMs: START_TIMEOUT_MS },
        // Before the first report (an older plugin never sends one): its start limit plus a margin
        Math.max(COMMAND_TIMEOUT_MS, START_TIMEOUT_MS + 30000),
        { onProgress }
      );
    } catch (error) {
      if (error instanceof CommandTimeoutError) unresponsiveSince ??= Date.now();
      throw error;
    }
  }
}
