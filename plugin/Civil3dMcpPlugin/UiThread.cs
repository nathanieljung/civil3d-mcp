using System.Windows.Forms;

namespace Civil3DMcpPlugin;

/// <summary>
/// Marshals work onto the AutoCAD main (UI) thread. The TCP server and the
/// Claude process reader run on background threads, but palettes and dialogs
/// must be touched from the main thread. Initialize() must be called from the
/// main thread (IExtensionApplication.Initialize).
/// </summary>
internal static class UiThread
{
  private static Control? _marshal;

  public static bool IsReady => _marshal is { IsHandleCreated: true };

  public static void Initialize()
  {
    if (_marshal != null) return;
    _marshal = new Control();
    _ = _marshal.Handle; // force handle creation on this (main) thread
  }

  /// <summary>Run on the UI thread and wait for the result.</summary>
  public static T Invoke<T>(Func<T> func)
  {
    var marshal = _marshal ?? throw new InvalidOperationException("UI thread helper is not initialized.");
    return marshal.InvokeRequired ? marshal.Invoke(func) : func();
  }

  /// <summary>Queue work on the UI thread without waiting.</summary>
  public static void Post(Action action)
  {
    var marshal = _marshal;
    if (marshal == null || !marshal.IsHandleCreated) return;
    if (marshal.InvokeRequired)
    {
      marshal.BeginInvoke(action);
    }
    else
    {
      action();
    }
  }
}
