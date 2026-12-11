using System.Text.RegularExpressions;

namespace Civil3DMcpPlugin;

/// <summary>What a piece of code is, for its color.</summary>
internal enum Syntax { None, Keyword, String, Comment, Number, Type }

/// <summary>
/// A small line-by-line tokenizer for the code blocks Claude writes: C# (and C-like: JavaScript,
/// TypeScript, Java), JSON, Python, PowerShell and shell, SQL and AutoLISP, with a generic
/// fallback for other languages. It finds comments, strings, numbers, keywords and type names;
/// block comments carry over between lines. Good enough to read code by, not a compiler.
/// Pure text work, so it is unit tested.
/// </summary>
internal static class SyntaxHighlighter
{
  /// <summary>One token: a range of the line and what it is.</summary>
  public readonly record struct Token(int Start, int Length, Syntax Kind);

  private enum Family { None, CLike, Json, Python, Shell, Sql, Lisp, Generic }

  private static readonly HashSet<string> CSharpKeywords = Words(
    "abstract as async await base bool break byte case catch char checked class const continue decimal default " +
    "delegate do double else enum event explicit extern false finally fixed float for foreach goto if implicit in " +
    "int interface internal is lock long namespace new null object operator out override params private protected " +
    "public readonly record ref return sbyte sealed short sizeof stackalloc static string struct switch this throw " +
    "true try typeof uint ulong unchecked unsafe ushort using var virtual void volatile while yield get set init " +
    "when where let from select orderby group into join " +
    // JavaScript / TypeScript extras
    "function const let undefined export import extends implements type interface yield of instanceof");
  private static readonly HashSet<string> PythonKeywords = Words(
    "and as assert async await break class continue def del elif else except False finally for from global if " +
    "import in is lambda None nonlocal not or pass raise return True try while with yield self print");
  private static readonly HashSet<string> ShellKeywords = Words(
    "if then else elif fi for foreach while do done in function return switch param begin process end try catch " +
    "finally throw break continue exit echo export local true false");
  private static readonly HashSet<string> SqlKeywords = Words(
    "select from where and or not insert into values update set delete create table drop alter join left right " +
    "inner outer on group by order having as distinct null is in like between union all limit top case when then " +
    "else end", ignoreCase: true);
  private static readonly HashSet<string> LispKeywords = Words(
    "defun setq setvar getvar if progn while foreach lambda let cond and or not command entget entmod ssget " +
    "princ vl-load-com nil t", ignoreCase: true);

  private static HashSet<string> Words(string words, bool ignoreCase = false) =>
    new(words.Split(' ', StringSplitOptions.RemoveEmptyEntries), ignoreCase ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

  private static readonly Regex Number = new(@"\G(0x[0-9A-Fa-f]+|\d+(\.\d+)?([eE][-+]?\d+)?[fFdDmMlLuU]?)\b");
  private static readonly Regex Identifier = new(@"\G[A-Za-z_][A-Za-z0-9_]*");
  private static readonly Regex LispSymbol = new(@"\G[A-Za-z_*+!?<>=/-][A-Za-z0-9_*+!?<>=/.-]*");

  private static Family FamilyOf(string language) => language.Trim().ToLowerInvariant() switch
  {
    "cs" or "csharp" or "c#" or "js" or "javascript" or "ts" or "typescript" or "java" or "c" or "cpp" or "c++" => Family.CLike,
    "json" or "jsonc" => Family.Json,
    "py" or "python" => Family.Python,
    "ps" or "ps1" or "powershell" or "pwsh" or "sh" or "bash" or "shell" or "bat" or "cmd" => Family.Shell,
    "sql" => Family.Sql,
    "lisp" or "autolisp" or "lsp" => Family.Lisp,
    "" or "text" or "txt" or "plaintext" or "output" or "console" => Family.None,
    _ => Family.Generic,
  };

  /// <summary>Whether blocks in <paramref name="language"/> get any highlighting.</summary>
  public static bool Highlights(string language) => FamilyOf(language) != Family.None;

  /// <summary>
  /// Tokens for one line (unmarked text is plain). <paramref name="inBlockComment"/> carries a
  /// /* … */ comment from the previous line in and out.
  /// </summary>
  public static List<Token> Tokenize(string line, string language, ref bool inBlockComment)
  {
    var tokens = new List<Token>();
    var family = FamilyOf(language);
    if (family == Family.None) return tokens;

    int i = 0;
    if (inBlockComment)
    {
      int close = line.IndexOf("*/", StringComparison.Ordinal);
      int end = close < 0 ? line.Length : close + 2;
      tokens.Add(new Token(0, end, Syntax.Comment));
      inBlockComment = close < 0;
      i = end;
    }

    while (i < line.Length)
    {
      char c = line[i];
      // Comments to the end of the line
      if ((family is Family.CLike or Family.Json or Family.Generic && c == '/' && At(line, i + 1) == '/') ||
          (family is Family.Python or Family.Shell or Family.Generic && c == '#') ||
          (family == Family.Sql && c == '-' && At(line, i + 1) == '-') ||
          (family == Family.Lisp && c == ';'))
      {
        tokens.Add(new Token(i, line.Length - i, Syntax.Comment));
        break;
      }
      // Block comments
      if (family is Family.CLike or Family.Generic && c == '/' && At(line, i + 1) == '*')
      {
        int close = line.IndexOf("*/", i + 2, StringComparison.Ordinal);
        int end = close < 0 ? line.Length : close + 2;
        tokens.Add(new Token(i, end - i, Syntax.Comment));
        inBlockComment = close < 0;
        i = end;
        continue;
      }
      // Strings (C# $"…" and @"…" included); JSON keys are strings followed by ':'
      bool prefixed = family == Family.CLike && (c == '$' || c == '@') && At(line, i + 1) == '"';
      if (c == '"' || prefixed || (c == '\'' && family != Family.Lisp))
      {
        int start = i;
        if (prefixed) i++;
        char quote = line[i];
        bool verbatim = line[start] == '@';
        i++;
        while (i < line.Length)
        {
          if (!verbatim && line[i] == '\\') { i += 2; continue; }
          if (line[i] == quote) { i++; break; }
          i++;
        }
        i = Math.Min(i, line.Length);
        var kind = Syntax.String;
        if (family == Family.Json)
        {
          int k = i;
          while (k < line.Length && line[k] == ' ') k++;
          if (At(line, k) == ':') kind = Syntax.Type;
        }
        tokens.Add(new Token(start, i - start, kind));
        continue;
      }
      // Numbers (not inside words)
      if (char.IsDigit(c) && (i == 0 || !char.IsLetterOrDigit(line[i - 1]) && line[i - 1] != '_'))
      {
        var m = Number.Match(line, i);
        if (m.Success && m.Length > 0) { tokens.Add(new Token(i, m.Length, Syntax.Number)); i += m.Length; continue; }
      }
      // Shell and PowerShell $variables
      if (family == Family.Shell && c == '$')
      {
        var m = Identifier.Match(line, i + 1);
        int len = m.Success ? m.Length + 1 : 1;
        tokens.Add(new Token(i, len, Syntax.Type));
        i += len;
        continue;
      }
      // Words: keywords and type names
      var word = family == Family.Lisp ? LispSymbol.Match(line, i) : Identifier.Match(line, i);
      if ((char.IsLetter(c) || c == '_' || (family == Family.Lisp && word.Success && word.Index == i)) && word.Success && word.Index == i && word.Length > 0)
      {
        var w = word.Value;
        var kind = Classify(w, family, line, i + w.Length, AfterDot(line, i));
        if (kind != Syntax.None) tokens.Add(new Token(i, w.Length, kind));
        i += w.Length;
        continue;
      }
      i++;
    }
    return tokens;
  }

  /// <summary>Whether the word at <paramref name="i"/> is a member (".Count"), which isn't a type name.</summary>
  private static bool AfterDot(string line, int i)
  {
    int k = i - 1;
    while (k >= 0 && line[k] == ' ') k--;
    return k >= 0 && line[k] == '.';
  }

  private static Syntax Classify(string word, Family family, string line, int after, bool member)
  {
    switch (family)
    {
      case Family.CLike:
        if (CSharpKeywords.Contains(word)) return Syntax.Keyword;
        // A capitalized name that isn't called like a method reads as a type (Transaction, ObjectId)
        if (!member && char.IsUpper(word[0]) && At(line, Skip(line, after)) != '(') return Syntax.Type;
        return Syntax.None;
      case Family.Json:
        return word is "true" or "false" or "null" ? Syntax.Keyword : Syntax.None;
      case Family.Python:
        return PythonKeywords.Contains(word) ? Syntax.Keyword
             : !member && char.IsUpper(word[0]) && At(line, Skip(line, after)) != '(' ? Syntax.Type : Syntax.None;
      case Family.Shell:
        return ShellKeywords.Contains(word) ? Syntax.Keyword : Syntax.None;
      case Family.Sql:
        return SqlKeywords.Contains(word) ? Syntax.Keyword : Syntax.None;
      case Family.Lisp:
        return LispKeywords.Contains(word) ? Syntax.Keyword : Syntax.None;
      case Family.Generic:
        return CSharpKeywords.Contains(word) || PythonKeywords.Contains(word) ? Syntax.Keyword : Syntax.None;
      default:
        return Syntax.None;
    }
  }

  private static char At(string s, int i) => i >= 0 && i < s.Length ? s[i] : '\0';
  private static int Skip(string s, int i) { while (i < s.Length && s[i] == ' ') i++; return i; }
}
