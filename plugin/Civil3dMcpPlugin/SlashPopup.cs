using System.Drawing;
using System.Windows.Forms;

namespace Civil3DMcpPlugin;

/// <summary>
/// The list of slash commands above the message box, with a line under it that previews what
/// the highlighted command will do. It is a control inside the palette, not a popup window:
/// AutoCAD palettes don't show separate popup windows (see ImageTip). It never takes focus,
/// so typing continues in the message box, and it takes no space while hidden.
/// </summary>
internal sealed class SlashPopup : Control
{
  public const int MaxRows = 7;

  private List<SlashRow> _items = new();
  private int _selected;   // -1: nothing highlighted
  private int _top;   // first visible row
  private string _detail = "";

  /// <summary>A row was clicked.</summary>
  public event Action<SlashRow>? Chosen;

  public SlashPopup()
  {
    SetStyle(ControlStyles.Selectable, false);
    SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.ResizeRedraw, true);
    TabStop = false;
    Visible = false;
    Dock = DockStyle.Bottom;
    Height = 0;
  }

  public IReadOnlyList<SlashRow> Items => _items;

  public SlashRow? Selected => _selected >= 0 && _selected < _items.Count ? _items[_selected] : null;

  private int RowHeight => Font.Height + 6;
  private int DetailHeight => Font.Height * 2 + 10;

  /// <summary>
  /// Show these rows, keeping the highlight on the row keyed <paramref name="keep"/> when it is still listed.
  /// With <paramref name="highlight"/> false and nothing kept, no row is highlighted until Up or Down.
  /// </summary>
  public void SetItems(List<SlashRow> items, string? keep, string detail, bool highlight = true)
  {
    _items = items;
    int index = keep == null ? -1 : items.FindIndex(r => r.Key.Equals(keep, StringComparison.OrdinalIgnoreCase));
    _selected = index >= 0 ? index : highlight ? 0 : -1;
    _detail = detail;
    ClampScroll();
    UpdateHeight();
    Invalidate();
  }

  /// <summary>Change the line under the list (the highlighted command's preview).</summary>
  public void SetDetail(string detail)
  {
    if (_detail == detail) return;
    _detail = detail;
    Invalidate();
  }

  /// <summary>Move the highlight up or down the list, wrapping around.</summary>
  public void MoveSelection(int delta)
  {
    if (_items.Count == 0) return;
    _selected = _selected < 0
      ? (delta > 0 ? 0 : _items.Count - 1)
      : (_selected + delta + _items.Count) % _items.Count;   // wraps around
    ClampScroll();
    Invalidate();
  }

  private void ClampScroll()
  {
    int rows = Math.Min(MaxRows, _items.Count);
    if (_selected >= 0 && _selected < _top) _top = _selected;
    if (_selected >= _top + rows) _top = _selected - rows + 1;
    _top = Math.Max(0, Math.Min(_top, Math.Max(0, _items.Count - rows)));
  }

  private void UpdateHeight()
  {
    int rows = Math.Min(MaxRows, _items.Count);
    int height = rows == 0 ? 0 : rows * RowHeight + DetailHeight + 2;
    if (Height != height) Height = height;
  }

  protected override void OnFontChanged(EventArgs e) { base.OnFontChanged(e); UpdateHeight(); }

  protected override void OnMouseDown(MouseEventArgs e)
  {
    base.OnMouseDown(e);
    int row = e.Y / RowHeight;
    int index = _top + row;
    if (row < Math.Min(MaxRows, _items.Count) && index < _items.Count)
    {
      _selected = index;
      Invalidate();
      Chosen?.Invoke(_items[index]);
    }
  }

  protected override void OnMouseWheel(MouseEventArgs e)
  {
    base.OnMouseWheel(e);
    int rows = Math.Min(MaxRows, _items.Count);
    _top = Math.Max(0, Math.Min(_top + (e.Delta > 0 ? -1 : 1), Math.Max(0, _items.Count - rows)));
    Invalidate();
  }

  protected override void OnPaint(PaintEventArgs e)
  {
    var theme = Theme.Current;
    var g = e.Graphics;
    g.Clear(theme.Field);
    using (var border = new Pen(theme.FieldBorder)) g.DrawRectangle(border, 0, 0, Width - 1, Height - 1);

    const TextFormatFlags flags = TextFormatFlags.NoPadding | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine;
    int rows = Math.Min(MaxRows, _items.Count);
    int pad = 6;

    // Name column: as wide as the longest visible name, but never more than 45% of the list
    using var bold = new Font(Font, FontStyle.Bold);
    int nameWidth = 0;
    for (int i = 0; i < rows; i++)
    {
      var c = _items[_top + i];
      nameWidth = Math.Max(nameWidth, TextRenderer.MeasureText(g, c.Label, bold, Size.Empty, TextFormatFlags.NoPadding).Width);
    }
    nameWidth = Math.Min(nameWidth + 12, (int)(Width * 0.45));

    for (int i = 0; i < rows; i++)
    {
      var c = _items[_top + i];
      bool selected = _top + i == _selected;
      var row = new Rectangle(1, 1 + i * RowHeight, Width - 2, RowHeight);
      if (selected) using (var fill = new SolidBrush(theme.Selection)) g.FillRectangle(fill, row);

      var nameColor = selected ? theme.SelectionText : theme.Accent;
      var descColor = selected ? theme.SelectionText : theme.TextMuted;
      TextRenderer.DrawText(g, c.Label, bold, new Rectangle(row.X + pad, row.Y, nameWidth, row.Height), nameColor, flags);
      TextRenderer.DrawText(g, c.Description, Font, new Rectangle(row.X + pad + nameWidth, row.Y, row.Width - nameWidth - pad * 2, row.Height), descColor, flags);
    }

    // The preview line: what Enter will do for the highlighted command
    int detailTop = 1 + rows * RowHeight;
    using (var line = new Pen(theme.FieldBorder)) g.DrawLine(line, 1, detailTop, Width - 2, detailTop);
    using var italic = new Font(Font, FontStyle.Italic);
    TextRenderer.DrawText(g, _detail, italic, new Rectangle(1 + pad, detailTop + 2, Width - 2 - pad * 2, DetailHeight - 2), theme.TextDetail,
      TextFormatFlags.NoPadding | TextFormatFlags.WordBreak | TextFormatFlags.EndEllipsis);
  }
}
