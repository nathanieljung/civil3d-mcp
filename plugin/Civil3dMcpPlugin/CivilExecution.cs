using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.Civil.ApplicationServices;
using App = Autodesk.AutoCAD.ApplicationServices.Application;

namespace Civil3DMcpPlugin;

/// <summary>
/// Helper for executing Civil 3D API operations safely on the main thread.
/// The Civil 3D API is single-threaded — all operations must be marshaled to
/// the main AutoCAD thread via ExecuteInCommandContextAsync.
/// </summary>
public static class CivilExecution
{
  /// <summary>
  /// Execute an operation within a proper document lock and transaction.
  /// If <paramref name="write"/> is true, the transaction is committed.
  /// </summary>
  public static async Task<T> ExecuteAsync<T>(
    Func<Document, CivilDocument, Database, Transaction, T> action,
    bool write,
    string? code = null)
  {
    T? result = default;
    Exception? capturedException = null;

    await App.DocumentManager.ExecuteInCommandContextAsync(async _ =>
    {
      try
      {
        var doc = App.DocumentManager.MdiActiveDocument
          ?? throw new JsonRpcDispatchException("CIVIL3D.NO_DRAWING", "No active drawing is open in Civil 3D.");
        var civilDoc = CivilApplication.ActiveDocument
          ?? throw new JsonRpcDispatchException("CIVIL3D.NO_DRAWING", "No active Civil 3D document is available.");
        var database = doc.Database;

        // Palette features (undo marks, change tracking) see each write before and after it runs
        var operation = write ? new WriteOperation { Document = doc, Code = code } : null;
        if (operation != null) RaiseWrite(WriteStarting, operation);
        try
        {
          using var documentLock = doc.LockDocument();
          using var transaction = database.TransactionManager.StartTransaction();

          result = action(doc, civilDoc, database, transaction);

          if (write)
          {
            transaction.Commit();
            if (operation != null) operation.Committed = true;
          }
          else
          {
            // Explicitly roll back anything a read-only script touched
            transaction.Abort();
          }
        }
        finally
        {
          if (operation != null) RaiseWrite(WriteFinished, operation);
        }
      }
      catch (Exception ex)
      {
        capturedException = ex;
      }

      await Task.CompletedTask;
    }, null);

    if (capturedException != null)
    {
      throw capturedException;
    }

    return result!;
  }

  /// <summary>
  /// Raised on the main thread, in the command context, before a write locks the drawing
  /// (an undo mark can be set here with Editor.Command).
  /// </summary>
  internal static event Action<WriteOperation>? WriteStarting;

  /// <summary>Raised after a write's transaction was committed or rolled back, and the drawing unlocked.</summary>
  internal static event Action<WriteOperation>? WriteFinished;

  private static void RaiseWrite(Action<WriteOperation>? handlers, WriteOperation operation)
  {
    if (handlers == null) return;
    foreach (var handler in handlers.GetInvocationList().Cast<Action<WriteOperation>>())
    {
      // A feature's problem must never block or fail the user's change
      try { handler(operation); }
      catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"[C3D-MCP] write hook failed: {ex.Message}"); }
    }
  }

  /// <summary>Execute a read-only operation (no commit).</summary>
  public static Task<T> ReadAsync<T>(
    Func<Document, CivilDocument, Database, Transaction, T> action)
    => ExecuteAsync(action, false);

  /// <summary>Execute a write operation (commits the transaction).</summary>
  public static Task<T> WriteAsync<T>(
    Func<Document, CivilDocument, Database, Transaction, T> action)
    => ExecuteAsync(action, true);
}
