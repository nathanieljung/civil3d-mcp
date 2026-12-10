using System.Text;
using System.Text.RegularExpressions;

namespace Civil3DMcpPlugin;

/// <summary>
/// Type aliases added to every script. AutoCAD and Civil 3D both define some type names, and
/// scripts import both namespaces, so a bare <c>Entity</c> or <c>DBObject</c> failed with CS0104
/// ("ambiguous reference") until it was fully qualified (from the palette's tool lessons).
/// The AutoCAD types are the base classes (Civil objects derive from them), so they're the
/// ones the short names mean. A script that declares its own alias keeps it.
/// </summary>
internal static class ScriptAliases
{
  private static readonly (string Name, string Type)[] Aliases =
  {
    ("Entity", "Autodesk.AutoCAD.DatabaseServices.Entity"),
    ("DBObject", "Autodesk.AutoCAD.DatabaseServices.DBObject"),
  };

  /// <summary>
  /// <paramref name="code"/> with the aliases added after any leading #r/#load directives, then
  /// <c>#line 1</c> so compiler errors still give the script's own line numbers.
  /// </summary>
  public static string Apply(string code)
  {
    var missing = Aliases.Where(a => !Regex.IsMatch(code, $@"\busing\s+{a.Name}\s*=")).ToList();
    if (missing.Count == 0) return code;

    // #r and #load must stay first in a script
    var lines = code.Replace("\r\n", "\n").Split('\n');
    int header = 0;
    while (header < lines.Length && (lines[header].TrimStart().StartsWith("#r ") || lines[header].TrimStart().StartsWith("#load ")))
      header++;

    var sb = new StringBuilder();
    for (int i = 0; i < header; i++) sb.Append(lines[i]).Append('\n');
    foreach (var (name, type) in missing) sb.Append("using ").Append(name).Append(" = ").Append(type).Append(";\n");
    sb.Append("#line ").Append(header + 1).Append('\n');
    sb.Append(string.Join("\n", lines.Skip(header)));
    return sb.ToString();
  }
}
