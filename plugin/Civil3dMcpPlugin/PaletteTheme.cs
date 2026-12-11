using System.Drawing;
using System.Drawing.Text;

namespace Civil3DMcpPlugin;

/// <summary>
/// The palette's colors and fonts, by role. Every themed control reads these instead of
/// hard-coding colors, and repaints when <see cref="Theme.Changed"/> fires.
///
/// The colors used for conversation text (<see cref="ConversationRoles"/>) must differ from
/// each other within a theme: switching themes remaps them in the conversation's RTF.
/// </summary>
internal sealed record PaletteTheme
{
  public required string Name { get; init; }
  public bool IsDark { get; init; }

  // ---- Surfaces ----
  /// <summary>Palette body and conversation.</summary>
  public Color Background { get; init; }
  /// <summary>Status strip at the top, like a palette title.</summary>
  public Color Header { get; init; }
  /// <summary>Toolbar, chip row and input row.</summary>
  public Color Panel { get; init; }
  /// <summary>Text fields (the input box).</summary>
  public Color Field { get; init; }
  public Color FieldBorder { get; init; }
  /// <summary>Code and results (step viewer).</summary>
  public Color Code { get; init; }

  // ---- Text ----
  public Color Text { get; init; }
  /// <summary>Work lines ("▸ Read the drawing") and the idle status.</summary>
  public Color TextMuted { get; init; }
  /// <summary>Steps, footers, hints.</summary>
  public Color TextDetail { get; init; }
  /// <summary>"You: …"</summary>
  public Color User { get; init; }
  public Color Link { get; init; }
  public Color Info { get; init; }
  public Color Error { get; init; }

  // ---- Syntax highlighting (code blocks) ----
  public Color SyntaxKeyword { get; init; }
  public Color SyntaxString { get; init; }
  public Color SyntaxComment { get; init; }
  public Color SyntaxNumber { get; init; }
  public Color SyntaxType { get; init; }
  public Color Warning { get; init; }
  /// <summary>The status line while Claude works.</summary>
  public Color Spinner { get; init; }
  public Color Disabled { get; init; }

  // ---- Controls ----
  /// <summary>Primary buttons, toggles, focus borders (Autodesk blue).</summary>
  public Color Accent { get; init; }
  public Color AccentHover { get; init; }
  public Color AccentText { get; init; }
  public Color Button { get; init; }
  public Color ButtonHover { get; init; }
  public Color ButtonPressed { get; init; }
  public Color ButtonBorder { get; init; }
  public Color Selection { get; init; }
  public Color SelectionText { get; init; }
  public Color ChipBack { get; init; }
  public Color ChipText { get; init; }
  public Color ChipOffBack { get; init; }
  public Color ChipOffText { get; init; }
  /// <summary>Notice strips (the wait prompt), like Autodesk's Tech Preview banner.</summary>
  public Color NoticeBack { get; init; }
  public Color NoticeBorder { get; init; }
  public Color NoticeText { get; init; }

  /// <summary>Tighter spacing (Settings > Appearance > Density), for a narrow palette.</summary>
  public bool Compact { get; init; }

  // ---- Fonts ----
  public string FontFamily { get; init; } = "Segoe UI";
  public float FontSize { get; init; } = 9f;
  public string CodeFontFamily { get; init; } = "Consolas";
  public float CodeFontSize { get; init; } = 9.5f;

  /// <summary>Colors that end up inside the conversation's text, in a fixed order.</summary>
  public Color[] ConversationRoles => new[]
  {
    Text, TextMuted, TextDetail, User, Link, Info, Error,
    SyntaxKeyword, SyntaxString, SyntaxComment, SyntaxNumber, SyntaxType,
  };

  /// <summary>The UI font (falls back to Segoe UI when the family isn't installed).</summary>
  public Font CreateFont(FontStyle style = FontStyle.Regular, float? size = null) =>
    new(Fonts.Resolve(FontFamily), size ?? FontSize, style);

  public Font CreateCodeFont() => new(Fonts.Resolve(CodeFontFamily, "Consolas"), CodeFontSize);
}

/// <summary>The built-in themes.</summary>
internal static class Themes
{
  private static Color C(int rgb) => Color.FromArgb((rgb >> 16) & 0xFF, (rgb >> 8) & 0xFF, rgb & 0xFF);

  /// <summary>Autodesk's current dark UI (Civil 3D / AutoCAD 2026+), sampled from its dialogs and palettes.</summary>
  public static readonly PaletteTheme AutodeskDark = new()
  {
    Name = "Autodesk dark",
    IsDark = true,
    Background = C(0x3B4453), Header = C(0x454F61), Panel = C(0x2E3440),
    Field = C(0x2C3440), FieldBorder = C(0x5B6577), Code = C(0x222933),
    Text = C(0xF0F2F5), TextMuted = C(0xB4BCC8), TextDetail = C(0x8C97A6),
    User = C(0x7CC8F0), Link = C(0x38ABDF), Info = C(0x7CC46A), Error = C(0xFF7B72),
    Warning = C(0xF5A623), Spinner = C(0xE08A6A), Disabled = C(0x6B7585),
    Accent = C(0x0696D7), AccentHover = C(0x1AA6E6), AccentText = C(0xFFFFFF),
    Button = C(0x3B4453), ButtonHover = C(0x454F61), ButtonPressed = C(0x2E3440), ButtonBorder = C(0x5B6577),
    Selection = C(0x176B97), SelectionText = C(0xFFFFFF),
    ChipBack = C(0x2E4A63), ChipText = C(0xCFE9F8), ChipOffBack = C(0x353D4A), ChipOffText = C(0x8C97A6),
    NoticeBack = C(0x4A4436), NoticeBorder = C(0x9C7A3A), NoticeText = C(0xF5E3BF),
    SyntaxKeyword = C(0xD49BD3), SyntaxString = C(0xE5A884), SyntaxComment = C(0x8DB57C), SyntaxNumber = C(0xC2DEB2), SyntaxType = C(0x5FD4BC),
    FontFamily = "Artifakt Element", FontSize = 9f, CodeFontFamily = "Cascadia Mono", CodeFontSize = 9f,
  };

  /// <summary>The same layout in Autodesk's light theme colors.</summary>
  public static readonly PaletteTheme AutodeskLight = new()
  {
    Name = "Autodesk light",
    IsDark = false,
    Background = C(0xF5F6F8), Header = C(0xE4E7EB), Panel = C(0xECEEF1),
    Field = C(0xFFFFFF), FieldBorder = C(0xBFC5CD), Code = C(0xE9ECF0),
    Text = C(0x2B2F36), TextMuted = C(0x5F6773), TextDetail = C(0x7A8390),
    User = C(0x105E8C), Link = C(0x0670A8), Info = C(0x2E7D32), Error = C(0xC62828),
    Warning = C(0xB05000), Spinner = C(0xC9603C), Disabled = C(0xA3AAB3),
    Accent = C(0x0696D7), AccentHover = C(0x0A82BC), AccentText = C(0xFFFFFF),
    Button = C(0xFFFFFF), ButtonHover = C(0xE6F3FA), ButtonPressed = C(0xCCE7F5), ButtonBorder = C(0xBFC5CD),
    Selection = C(0xCCE7F5), SelectionText = C(0x1B2A36),
    ChipBack = C(0xDDEEF8), ChipText = C(0x105E8C), ChipOffBack = C(0xE4E7EB), ChipOffText = C(0x7A8390),
    NoticeBack = C(0xFFF4E5), NoticeBorder = C(0xE8B06A), NoticeText = C(0x5A3A10),
    SyntaxKeyword = C(0x7A1FA2), SyntaxString = C(0xA31515), SyntaxComment = C(0x2F7D32), SyntaxNumber = C(0x0B7A5C), SyntaxType = C(0x1D6F86),
    FontFamily = "Artifakt Element", FontSize = 9f, CodeFontFamily = "Cascadia Mono", CodeFontSize = 9f,
  };

  /// <summary>The palette's original Windows look.</summary>
  public static readonly PaletteTheme Classic = new()
  {
    Name = "Classic",
    IsDark = false,
    Background = SystemColors.Window, Header = SystemColors.Control, Panel = SystemColors.Control,
    Field = SystemColors.Window, FieldBorder = C(0xC8C8C8), Code = C(0xF0F0F0),
    Text = C(0x000000), TextMuted = C(0x6B6B6B), TextDetail = C(0x8A8A8A),
    User = C(0x1F4E8C), Link = C(0x1F6FB5), Info = C(0x2E7D32), Error = C(0xC62828),
    Warning = C(0xB05000), Spinner = C(0xD97757), Disabled = C(0xA0A0A0),
    Accent = C(0x0078D4), AccentHover = C(0x106EBE), AccentText = C(0xFFFFFF),
    Button = C(0xFDFDFD), ButtonHover = C(0xE5F1FB), ButtonPressed = C(0xCCE4F7), ButtonBorder = C(0xC8C8C8),
    Selection = SystemColors.Highlight, SelectionText = SystemColors.HighlightText,
    ChipBack = C(0xE8F0FA), ChipText = C(0x1F4E8C), ChipOffBack = C(0xF0F0F0), ChipOffText = C(0x8A8A8A),
    NoticeBack = C(0xFFF4E5), NoticeBorder = C(0xE8B06A), NoticeText = C(0x5A3A10),
    SyntaxKeyword = C(0x7A1FA2), SyntaxString = C(0xA31515), SyntaxComment = C(0x2F7D32), SyntaxNumber = C(0x0B7A5C), SyntaxType = C(0x1D6F86),
    FontFamily = "Segoe UI", FontSize = 9f, CodeFontFamily = "Consolas", CodeFontSize = 9.5f,
  };

  public static readonly PaletteTheme[] BuiltIn = { AutodeskDark, AutodeskLight, Classic };
}

/// <summary>Which theme the palette uses: follow Civil 3D, or a fixed one.</summary>
internal enum ThemeChoice { MatchCivil3D, AutodeskDark, AutodeskLight, Classic }

/// <summary>The current theme and the event themed controls listen to (UI thread).</summary>
internal static class Theme
{
  private static PaletteTheme _current = Themes.AutodeskDark;

  public static PaletteTheme Current => _current;

  /// <summary>Raised on the UI thread with (old, new) after the theme changes.</summary>
  public static event Action<PaletteTheme, PaletteTheme>? Changed;

  /// <summary>Switch themes (UI thread). Does nothing when it's the same theme.</summary>
  public static void Set(PaletteTheme theme)
  {
    if (theme == _current) return;
    var old = _current;
    _current = theme;
    Changed?.Invoke(old, theme);
  }

  /// <summary>The theme for a choice, given whether Civil 3D is in its dark theme.</summary>
  public static PaletteTheme For(ThemeChoice choice, bool civilIsDark) => choice switch
  {
    ThemeChoice.AutodeskDark => Themes.AutodeskDark,
    ThemeChoice.AutodeskLight => Themes.AutodeskLight,
    ThemeChoice.Classic => Themes.Classic,
    _ => civilIsDark ? Themes.AutodeskDark : Themes.AutodeskLight,
  };
}

/// <summary>Installed font lookup, cached.</summary>
internal static class Fonts
{
  private static HashSet<string>? _installed;

  public static bool IsInstalled(string family)
  {
    if (_installed == null)
    {
      try
      {
        using var fonts = new InstalledFontCollection();
        _installed = new HashSet<string>(fonts.Families.Select(f => f.Name), StringComparer.OrdinalIgnoreCase);
      }
      catch
      {
        _installed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
      }
    }
    return _installed.Contains(family);
  }

  /// <summary><paramref name="family"/> when installed, else the fallback.</summary>
  public static string Resolve(string family, string fallback = "Segoe UI") => IsInstalled(family) ? family : fallback;
}
