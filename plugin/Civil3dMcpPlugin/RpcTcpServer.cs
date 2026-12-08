using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace Civil3DMcpPlugin;

/// <summary>
/// TCP server that accepts JSON-RPC requests from the MCP Node.js server.
/// Each request is handled in a separate task to allow concurrent processing.
/// Uses a simple "read until valid JSON" approach for reading the request. Replies are one JSON
/// object per line: optional progress notifications, then the response.
/// </summary>
public sealed class RpcTcpServer
{
  private readonly int _port;
  private readonly Func<string, Func<string, Task>, CancellationToken, Task<string>> _handler;
  private readonly CancellationTokenSource _cts = new();
  private TcpListener? _listener;
  private Task? _acceptLoop;

  /// <param name="handler">Gets the request, a way to send notifications before the response, and a
  /// token cancelled when the client hangs up; returns the response.</param>
  public RpcTcpServer(int port, Func<string, Func<string, Task>, CancellationToken, Task<string>> handler)
  {
    _port = port;
    _handler = handler;
  }

  public void Start()
  {
    _listener = new TcpListener(IPAddress.Loopback, _port);
    _listener.Start();
    _acceptLoop = Task.Run(AcceptLoopAsync, _cts.Token);
  }

  public void Stop()
  {
    try
    {
      _cts.Cancel();
      _listener?.Stop();
      _acceptLoop?.Wait(TimeSpan.FromSeconds(1));
    }
    catch
    {
      // Swallow exceptions during shutdown
    }
  }

  private async Task AcceptLoopAsync()
  {
    while (!_cts.IsCancellationRequested)
    {
      TcpClient? client = null;
      try
      {
        client = await _listener!.AcceptTcpClientAsync(_cts.Token);
        _ = Task.Run(() => ProcessClientAsync(client, _cts.Token), _cts.Token);
      }
      catch (OperationCanceledException)
      {
        break;
      }
      catch
      {
        client?.Dispose();
      }
    }
  }

  private async Task ProcessClientAsync(TcpClient client, CancellationToken cancellationToken)
  {
    using (client)
    await using (var stream = client.GetStream())
    {
      var request = await ReadSingleJsonObjectAsync(stream, cancellationToken);
      if (string.IsNullOrWhiteSpace(request))
      {
        return;
      }

      // The client hanging up (it gave up waiting) cancels the request
      using var hungUp = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
      _ = WatchForHangUpAsync(stream, hungUp);

      var writeGate = new SemaphoreSlim(1, 1);
      async Task Send(string message)
      {
        var bytes = Encoding.UTF8.GetBytes(message + "\n");
        await writeGate.WaitAsync(cancellationToken);
        try
        {
          await stream.WriteAsync(bytes, cancellationToken);
          await stream.FlushAsync(cancellationToken);
        }
        finally { writeGate.Release(); }
      }

      var response = await _handler(request, Send, hungUp.Token);
      try { await Send(response); }
      catch (Exception) when (hungUp.IsCancellationRequested) { /* nobody is listening any more */ }
    }
  }

  /// <summary>The client sends nothing after its request, so a read returning means it closed the connection.</summary>
  private static async Task WatchForHangUpAsync(NetworkStream stream, CancellationTokenSource hungUp)
  {
    try
    {
      var buffer = new byte[256];
      while (await stream.ReadAsync(buffer, hungUp.Token) > 0) { }
    }
    catch { /* closed or reset */ }
    try { hungUp.Cancel(); } catch (ObjectDisposedException) { }
  }

  /// <summary>
  /// Reads from the stream until a valid JSON object can be parsed.
  /// </summary>
  private static async Task<string> ReadSingleJsonObjectAsync(
    NetworkStream stream,
    CancellationToken cancellationToken)
  {
    var buffer = new byte[8192];
    var builder = new StringBuilder();

    while (!cancellationToken.IsCancellationRequested)
    {
      var bytesRead = await stream.ReadAsync(buffer, cancellationToken);
      if (bytesRead <= 0)
      {
        break;
      }

      builder.Append(Encoding.UTF8.GetString(buffer, 0, bytesRead));
      var text = builder.ToString();

      try
      {
        using var _ = JsonDocument.Parse(text);
        return text;
      }
      catch (JsonException)
      {
        // Incomplete JSON — keep reading
      }
    }

    return builder.ToString();
  }
}
