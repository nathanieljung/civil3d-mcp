using System.Drawing;
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Civil3DMcpPlugin;

/// <summary>
/// Custom skins: small JSON files that start from a built-in theme and change only what they
/// list. For example:
/// <code>
/// { "name": "Night Shift", "base": "Autodesk dark",
///   "colors": { "background": "#1E1E1E", "accent": "#D97757" },
///   "fonts": { "ui": "Segoe UI", "uiSize": 9.5, "code": "Cascadia Mono", "codeSize": 9 } }
/// </code>
/// Pure parsing and writing, so it is unit tested.
/// </summary>
internal static class SkinFile
{
  /// <summary>Every color a skin can set, with what it colors (also used to brief Claude).</summary>
  public static readonly (string Key, string Description)[] ColorKeys =
  {
    ("background", "palette body and conversation"),
    ("header", "status strip at the top"),
    ("panel", "toolbar, chip row, input row and menus"),
    ("field", "text fields such as the input box"),
    ("fieldBorder", "text field borders, rules, menu borders"),
    ("code", "code and result boxes"),
    ("text", "main text and Claude's replies"),
    ("textMuted", "work lines and the idle status"),
    ("textDetail", "step lines, footers and hints"),
    ("user", "your messages (\"You: ...\")"),
    ("link", "links"),
    ("info", "information lines"),
    ("error", "errors"),
    ("warning", "warnings in dialogs"),
    ("spinner", "the status line while Claude works"),
    ("disabled", "disabled text"),
    ("accent", "primary buttons, toggles, focus borders"),
    ("accentHover", "primary button under the mouse"),
    ("accentText", "text on primary buttons"),
    ("button", "secondary buttons"),
    ("buttonHover", "secondary button under the mouse"),
    ("buttonPressed", "secondary button being pressed"),
    ("buttonBorder", "secondary button borders"),
    ("selection", "selected menu items"),
    ("selectionText", "text of selected menu items"),
    ("chipBack", "chips above the input"),
    ("chipText", "chip text"),
    ("chipOffBack", "chips that are turned off"),
    ("chipOffText", "text of chips that are turned off"),
    ("noticeBack", "notice strips (the wait prompt)"),
    ("noticeBorder", "notice strip borders"),
    ("noticeText", "notice strip text"),
    ("syntaxKeyword", "code: keywords (if, var, return…)"),
    ("syntaxString", "code: strings"),
    ("syntaxComment", "code: comments"),
    ("syntaxNumber", "code: numbers"),
    ("syntaxType", "code: type names and JSON keys"),
  };

  private static readonly Dictionary<string, PropertyInfo> ColorProperties =
    typeof(PaletteTheme).GetProperties().Where(p => p.PropertyType == typeof(Color))
      .ToDictionary(p => p.Name, StringComparer.OrdinalIgnoreCase);

  /// <summary>A parsed skin, or why it couldn't be used.</summary>
  public sealed record Result(PaletteTheme? Theme, IReadOnlyList<string> Problems)
  {
    public bool Ok => Theme != null;
  }

  /// <summary>Parse a skin. Unknown keys and bad values are reported but don't stop it.</summary>
  public static Result Parse(string json, string? fallbackName = null)
  {
    var problems = new List<string>();
    JsonObject root;
    try
    {
      root = JsonNode.Parse(json, documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }) as JsonObject
             ?? throw new JsonException("The skin must be a JSON object.");
    }
    catch (JsonException ex)
    {
      return new Result(null, new[] { "Not valid JSON: " + ex.Message });
    }

    var name = Text(root["name"]) ?? fallbackName;
    if (string.IsNullOrWhiteSpace(name)) return new Result(null, new[] { "The skin needs a \"name\"." });

    var baseName = Text(root["base"]) ?? "Autodesk dark";
    var theme = BaseTheme(baseName);
    if (theme == null)
    {
      problems.Add($"Unknown base \"{baseName}\"; using Autodesk dark.");
      theme = Themes.AutodeskDark;
    }
    if (root["dark"] is JsonValue d && d.TryGetValue<bool>(out var dark)) theme = theme with { IsDark = dark };
    theme = theme with { Name = name.Trim() };

    if (root["colors"] is JsonObject colors)
    {
      foreach (var (key, value) in colors)
      {
        if (!ColorProperties.TryGetValue(key, out var property)) { problems.Add($"Unknown color \"{key}\"."); continue; }
        if (!TryColor(Text(value), out var color)) { problems.Add($"\"{key}\": \"{Text(value)}\" isn't a #RRGGBB color."); continue; }
        theme = With(theme, property, color);
      }
    }
    else if (root["colors"] != null) problems.Add("\"colors\" must be an object.");

    if (root["fonts"] is JsonObject fonts)
    {
      if (Text(fonts["ui"]) is { Length: > 0 } ui) theme = theme with { FontFamily = ui };
      if (Text(fonts["code"]) is { Length: > 0 } code) theme = theme with { CodeFontFamily = code };
      if (Size(fonts["uiSize"], problems, "uiSize") is { } uiSize) theme = theme with { FontSize = uiSize };
      if (Size(fonts["codeSize"], problems, "codeSize") is { } codeSize) theme = theme with { CodeFontSize = codeSize };
    }

    // Conversation colors are remapped by value on a theme switch, so they must stay distinct
    theme = KeepConversationColorsDistinct(theme);
    return new Result(theme, problems);
  }

  /// <summary>Write <paramref name="theme"/> as a complete skin file (a starting point to edit).</summary>
  public static string Serialize(PaletteTheme theme, string baseName)
  {
    var colors = new JsonObject();
    foreach (var (key, _) in ColorKeys)
      if (ColorProperties.TryGetValue(key, out var p)) colors[key] = Hex((Color)p.GetValue(theme)!);
    var root = new JsonObject
    {
      ["name"] = theme.Name,
      ["base"] = baseName,
      ["dark"] = theme.IsDark,
      ["colors"] = colors,
      ["fonts"] = new JsonObject
      {
        ["ui"] = theme.FontFamily,
        ["uiSize"] = theme.FontSize,
        ["code"] = theme.CodeFontFamily,
        ["codeSize"] = theme.CodeFontSize,
      },
    };
    return root.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
  }

  /// <summary>The first ```json block in <paramref name="text"/> that looks like a skin (has "colors"), or null.</summary>
  public static string? FindInReply(string text)
  {
    foreach (Match m in Regex.Matches(text, @"```(?:json)?\s*\n(.*?)```", RegexOptions.Singleline))
    {
      var block = m.Groups[1].Value.Trim();
      if (block.StartsWith("{") && block.Contains("\"colors\"")) return block;
    }
    return null;
  }

  /// <summary>A file name for a skin: its name with characters Windows doesn't allow removed.</summary>
  public static string FileName(string skinName)
  {
    var safe = string.Concat(skinName.Select(ch => Path.GetInvalidFileNameChars().Contains(ch) ? '-' : ch)).Trim(' ', '.');
    return (safe.Length > 0 ? safe : "skin") + ".json";
  }

  public static PaletteTheme? BaseTheme(string name) =>
    name.Trim().ToLowerInvariant() switch
    {
      "dark" or "autodesk dark" => Themes.AutodeskDark,
      "light" or "autodesk light" => Themes.AutodeskLight,
      "classic" => Themes.Classic,
      _ => null,
    };

  public static string Hex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";

  public static bool TryColor(string? text, out Color color)
  {
    color = Color.Empty;
    if (text == null) return false;
    var s = text.Trim().TrimStart('#');
    if (s.Length == 3) s = string.Concat(s.Select(ch => $"{ch}{ch}"));
    if (s.Length != 6 || !int.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var rgb)) return false;
    color = Color.FromArgb((rgb >> 16) & 0xFF, (rgb >> 8) & 0xFF, rgb & 0xFF);
    return true;
  }

  private static PaletteTheme With(PaletteTheme theme, PropertyInfo property, Color color)
  {
    // Records are immutable: copy with the one property changed
    var copy = theme with { };
    property.SetValue(copy, color);
    return copy;
  }

  private static PaletteTheme KeepConversationColorsDistinct(PaletteTheme theme)
  {
    string[] keys = { "Text", "TextMuted", "TextDetail", "User", "Link", "Info", "Error",
                      "SyntaxKeyword", "SyntaxString", "SyntaxComment", "SyntaxNumber", "SyntaxType" };
    var seen = new HashSet<int>();
    foreach (var key in keys)
    {
      var p = ColorProperties[key];
      var original = (Color)p.GetValue(theme)!;
      var c = original;
      // An invisible nudge of the blue channel to the nearest free value (at most 256 tries)
      for (int n = 1; !seen.Add(c.ToArgb() & 0xFFFFFF) && n < 256; n++)
        c = Color.FromArgb(original.R, original.G, (original.B + (n % 2 == 1 ? (n + 1) / 2 : 256 - n / 2)) % 256);
      theme = With(theme, p, c);
    }
    return theme;
  }

  private static string? Text(JsonNode? node) => node is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

  private static float? Size(JsonNode? node, List<string> problems, string key)
  {
    if (node == null) return null;
    if (node is JsonValue v && v.TryGetValue<double>(out var d) && d >= 6 && d <= 24) return (float)d;
    problems.Add($"\"{key}\" must be a number from 6 to 24.");
    return null;
  }
}
