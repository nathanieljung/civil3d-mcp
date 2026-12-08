import * as net from "net";

export interface RpcRequest {
  jsonrpc: string;
  method: string;
  params: any;
  id: string;
}

/**
 * Raw socket writes for one reply. Return a string to send it whole, or an
 * array of strings to send it in separate chunks (to test buffering).
 */
export type Responder = (request: RpcRequest) => string | string[] | null;

/**
 * A stand-in for the Civil 3D plugin's TCP server: receives one JSON-RPC
 * request per write and answers through the current responder.
 */
export class FakePlugin {
  readonly requests: RpcRequest[] = [];
  respond: Responder = (req) => JSON.stringify({ jsonrpc: "2.0", id: req.id, result: { ok: true } });

  private server = net.createServer((socket) => {
    let buffer = "";
    socket.on("data", async (data) => {
      buffer += data.toString();
      let request: RpcRequest;
      try {
        request = JSON.parse(buffer);
      } catch {
        return; // wait for the rest of the request
      }
      buffer = "";
      this.requests.push(request);

      const reply = this.respond(request);
      if (reply === null) return; // simulate a plugin that never answers
      for (const chunk of Array.isArray(reply) ? reply : [reply]) {
        socket.write(chunk);
        await new Promise((r) => setTimeout(r, 20));
      }
    });
    socket.on("error", () => {});
  });

  get port(): number {
    return (this.server.address() as net.AddressInfo).port;
  }

  async start(): Promise<this> {
    await new Promise<void>((resolve) => this.server.listen(0, "127.0.0.1", resolve));
    return this;
  }

  async stop(): Promise<void> {
    await new Promise<void>((resolve) => this.server.close(() => resolve()));
  }

  static result(req: RpcRequest, result: unknown): string {
    return JSON.stringify({ jsonrpc: "2.0", id: req.id, result });
  }

  static error(req: RpcRequest, message: string): string {
    return JSON.stringify({ jsonrpc: "2.0", id: req.id, error: { code: -32000, message } });
  }
}

/** A port with nothing listening on it. */
export async function closedPort(): Promise<number> {
  const server = net.createServer();
  await new Promise<void>((resolve) => server.listen(0, "127.0.0.1", resolve));
  const port = (server.address() as net.AddressInfo).port;
  await new Promise<void>((resolve) => server.close(() => resolve()));
  return port;
}

/** Captures tool registrations in place of an McpServer. */
export class FakeMcpServer {
  readonly tools = new Map<string, { annotations?: any; handler: (args: any) => Promise<any> }>();

  tool(name: string, ...rest: any[]): void {
    const handler = rest[rest.length - 1];
    // server.tool(name, description, schema, annotations, handler) or without annotations
    const annotations = rest.length >= 4 ? rest[rest.length - 2] : undefined;
    this.tools.set(name, { annotations, handler });
  }

  async call(name: string, args: any): Promise<any> {
    const tool = this.tools.get(name);
    if (!tool) throw new Error(`Tool ${name} was not registered`);
    return tool.handler(args);
  }
}

/** Text of the first content item in a tool result. */
export function resultText(result: any): string {
  return result?.content?.[0]?.text ?? "";
}
