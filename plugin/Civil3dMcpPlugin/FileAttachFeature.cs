using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Windows.Forms;
using App = Autodesk.AutoCAD.ApplicationServices.Application;

namespace Civil3DMcpPlugin;

/// <summary>
/// Attach files to the next message (docs/features/file-uploads.md): the Attach file button, /file, files dropped
/// anywhere on the palette, and files or a picture pasted into the message box. Each file gets a chip above the
/// message box (✕ removes it) and goes inline with the next message: images as image blocks, PDFs as documents,
/// text and .xlsx sheets as text documents (see <see cref="FileAttachments"/>). Files are read in the background,
/// so a large file on a cloud drive doesn't hold up the palette.
/// </summary>
internal sealed class FileAttachFeature : IPaletteFeature
{
  /// <summary>Longest side of an image sent, as for the view (larger images are scaled down by the API anyway).</summary>
  private const int MaxSide = 1568;

  /// <summary>Images up to this size are read (and scaled down); other files must fit the message limit as they are.</summary>
  private const long MaxImageFileBytes = 50L * 1024 * 1024;

  private sealed record Pending(Attachment File, InputChip Chip, Bitmap? Preview);

  private readonly List<Pending> _files = new();
  private int _reading;
  private int _pasted;
  private ClaudePaletteControl? _palette;
  private ToolStripButton? _button;

  // Before the view (50), so a turn refused while a file is still being read doesn't use up the attached view
  public int Order => 45;

  public void Attach(ClaudePaletteControl palette)
  {
    _palette = palette;
    _button = new ToolStripButton("Attach file")
    {
      ToolTipText = "Attach images, PDFs, .xlsx or text files to your next message.\n" +
                    "You can also drop files anywhere on the palette, or paste them (or a picture) into the message box.",
    };
    _button.Click += (_, _) => { Browse(); palette.FocusInput(); };
    palette.AddToolbarItem(_button, ToolbarSlot.AttachFile);
    palette.FilesGiven += Add;
    palette.ImagePasted += AddPicture;
  }

  public IEnumerable<SlashCommand> SlashCommands => new[]
  {
    new SlashCommand("file", "Attach files to your next message", args =>
    {
      var path = args.Trim().Trim('"');
      if (path.Length == 0) Browse(); else Add(new[] { path });
      _palette?.FocusInput();
    })
    {
      ArgumentHint = "[path]",
      Preview = args => args.Trim().Length == 0
        ? "Choose files to send with your next message (images, PDFs, .xlsx, text)."
        : $"Attach {Path.GetFileName(args.Trim().Trim('"'))} to your next message.",
      NeedsIdle = false,
    },
  };

  // ---- Adding ----------------------------------------------------------------------

  private void Browse()
  {
    if (_palette == null) return;
    using var dialog = new OpenFileDialog
    {
      Title = "Attach files to your next message",
      Multiselect = true,
      Filter = "Images, PDFs, spreadsheets and text|*.png;*.jpg;*.jpeg;*.gif;*.webp;*.pdf;*.xlsx;*.xlsm;" +
               string.Join(";", FileAttachments.TextTypes.Select(t => "*" + t)) + "|All files|*.*",
    };
    try
    {
      var drawing = App.DocumentManager.MdiActiveDocument?.Name;
      if (drawing != null && Path.IsPathRooted(drawing)) dialog.InitialDirectory = Path.GetDirectoryName(drawing);
    }
    catch
    {
      // The dialog's own default folder
    }
    if (dialog.ShowDialog(_palette) == DialogResult.OK) Add(dialog.FileNames);
  }

  /// <summary>Check and read each file in the background; each becomes a chip when ready (UI thread).</summary>
  private void Add(string[] paths)
  {
    var palette = _palette;
    if (palette == null) return;
    foreach (var path in paths.Distinct(StringComparer.OrdinalIgnoreCase))
    {
      var name = Path.GetFileName(path);
      if (_files.Any(f => string.Equals(f.File.Path, path, StringComparison.OrdinalIgnoreCase))) continue;
      if (Directory.Exists(path)) { palette.AppendError($"{name} is a folder. Attach the files in it instead."); continue; }
      if (!File.Exists(path)) { palette.AppendError($"Can't attach {path}: the file doesn't exist."); continue; }
      var (kind, refusal) = FileAttachments.Classify(path);
      if (kind is not { } k) { palette.AppendError(refusal!); continue; }

      // Too big as it is: say so before reading it (a 300 MB plan set shouldn't be read for nothing)
      long length = new FileInfo(path).Length;
      if (k == AttachKind.Image ? length > MaxImageFileBytes : FileAttachments.Base64Chars(length) > FileAttachments.MaxMessageChars)
      {
        palette.AppendError($"{name} is too big to send ({FileAttachments.Size(length)}; up to about " +
          $"{FileAttachments.Size(k == AttachKind.Image ? MaxImageFileBytes : FileAttachments.MaxMessageChars * 3 / 4)} goes with one message)." +
          (k == AttachKind.Pdf ? " Send only the pages you need: print them to a new PDF." : ""));
        continue;
      }

      _reading++;
      Task.Run(() => Prepare(path, k)).ContinueWith(task => palette.BeginInvoke(() =>
      {
        _reading--;
        if (task.Exception?.GetBaseException() is { } ex) palette.AppendError($"Couldn't attach {name}: {Explain(ex)}");
        else AddReady(task.Result.File, task.Result.Preview);
      }));
    }
  }

  private static string Explain(Exception ex) => ex switch
  {
    IOException io => io.Message,
    UnauthorizedAccessException => "you don't have permission to read it.",
    System.IO.InvalidDataException => "it isn't a readable workbook (is it password-protected?).",
    _ => ex.Message,
  };

  private static (Attachment File, Bitmap? Preview) Prepare(string path, AttachKind kind)
  {
    byte[] bytes;
    // Open even while Excel or another program has the file open
    using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
    using (var copy = new MemoryStream())
    {
      stream.CopyTo(copy);
      bytes = copy.ToArray();
    }
    return kind switch
    {
      AttachKind.Pdf => (FileAttachments.Pdf(path, bytes), null),
      AttachKind.Text => (FileAttachments.Text(path, bytes), null),
      AttachKind.Spreadsheet => (FileAttachments.Spreadsheet(path, bytes), null),
      _ => PrepareImage(path, bytes),
    };
  }

  /// <summary>An image as sent: as it is when small enough, else scaled to <see cref="MaxSide"/> (PNG, or JPEG for photos).</summary>
  private static (Attachment, Bitmap?) PrepareImage(string path, byte[] bytes)
  {
    var mediaType = FileAttachments.ImageMediaType(path);
    Image image;
    try { image = Image.FromStream(new MemoryStream(bytes)); }
    catch (ArgumentException)
    {
      // GDI+ can't read it (WebP): send it as it is when the API takes it
      if (bytes.Length > FileAttachments.MaxImageBytes)
        throw new IOException($"it's {FileAttachments.Size(bytes.Length)}, and images this type can't be scaled down here (up to 5 MB is sent).");
      return (FileAttachments.Image(path, bytes.Length, bytes, mediaType, "Image"), null);
    }
    using (image)
    {
      var preview = ImageTip.Thumbnail(image);
      int w = image.Width, h = image.Height;
      if (Math.Max(w, h) <= MaxSide && bytes.Length <= FileAttachments.MaxImageBytes)
        return (FileAttachments.Image(path, bytes.Length, bytes, mediaType, $"Image, {w} × {h}"), preview);
      bool photo = mediaType == "image/jpeg";
      var (data, sw, sh) = Scale(image, photo);
      return (FileAttachments.Image(path, bytes.Length, data, photo ? "image/jpeg" : "image/png", $"Image, {w} × {h}, sent at {sw} × {sh}"), preview);
    }
  }

  private static (byte[] Data, int Width, int Height) Scale(Image image, bool jpeg)
  {
    double scale = Math.Min(1.0, (double)MaxSide / Math.Max(image.Width, image.Height));
    int w = Math.Max(1, (int)Math.Round(image.Width * scale)), h = Math.Max(1, (int)Math.Round(image.Height * scale));
    using var bitmap = new Bitmap(w, h);
    using (var g = Graphics.FromImage(bitmap))
    {
      g.InterpolationMode = InterpolationMode.HighQualityBicubic;
      g.PixelOffsetMode = PixelOffsetMode.HighQuality;
      if (jpeg) g.Clear(Color.White);
      g.DrawImage(image, 0, 0, w, h);
    }
    using var stream = new MemoryStream();
    if (jpeg)
    {
      var codec = ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Jpeg.Guid);
      using var options = new EncoderParameters(1);
      options.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 90L);
      bitmap.Save(stream, codec, options);
    }
    else bitmap.Save(stream, ImageFormat.Png);
    return (stream.ToArray(), w, h);
  }

  /// <summary>A picture pasted into the message box (a screenshot, a snip): a PNG, scaled down like any image.</summary>
  private void AddPicture(Image image)
  {
    using (image)
    {
      try
      {
        var name = $"pasted image {++_pasted}.png";
        var (data, w, h) = Scale(image, jpeg: false);
        AddReady(FileAttachments.Image(name, data.Length, data, "image/png", $"Image from the clipboard, {w} × {h}"), ImageTip.Thumbnail(image));
      }
      catch (Exception ex)
      {
        _palette?.AppendError("Couldn't attach the pasted picture: " + ex.Message);
      }
    }
  }

  private void AddReady(Attachment file, Bitmap? preview)
  {
    var palette = _palette;
    if (palette == null || palette.IsDisposed) { preview?.Dispose(); return; }
    if (FileAttachments.TooBig(_files.Select(f => f.File), file) is { } problem)
    {
      palette.AppendError(problem);
      preview?.Dispose();
      return;
    }

    var chip = new InputChip();
    chip.SetText($"{ShortName(file.Name)} · {FileAttachments.Size(file.Bytes)}",
      $"{file.Path}\n{file.Summary}\n\nGoes with your next message. It then stays in the conversation and is sent again " +
      "(cached) with each later message.\nClick ✕ to remove it.");
    if (preview != null)
    {
      chip.Preview = preview;
      chip.PreviewCaption = file.Name + " · " + file.Summary;
    }
    var pending = new Pending(file, chip, preview);
    chip.Dismissed += () => palette.BeginInvoke(() => { Remove(pending); palette.FocusInput(); });
    _files.Add(pending);
    chip.Visible = true;
    palette.AddInputAccessory(chip);
    UpdateButton();
  }

  private static string ShortName(string name)
  {
    const int max = 28;
    if (name.Length <= max) return name;
    var ext = Path.GetExtension(name);
    return name[..(max - ext.Length - 1)] + "…" + ext;
  }

  private void Remove(Pending pending)
  {
    _files.Remove(pending);
    pending.Chip.Parent?.Controls.Remove(pending.Chip);
    pending.Chip.Dispose();
    pending.Preview?.Dispose();
    UpdateButton();
  }

  private void UpdateButton()
  {
    if (_button == null) return;
    _button.Checked = _files.Count > 0;
    _button.Text = _files.Count > 0 ? $"Attach file ({_files.Count})" : "Attach file";
  }

  // ---- Sending ----------------------------------------------------------------------

  public void BeforeLaunch(LaunchContext launch)
  {
    if (_reading > 0)
    {
      launch.Cancel = true;
      launch.CancelReason = "A file you attached is still being read. Send again in a moment.";
      return;
    }
    if (_files.Count == 0) return;

    var files = _files.Select(f => f.File).ToList();
    foreach (var file in files)
      foreach (var block in file.Blocks) launch.Content.Add((System.Text.Json.Nodes.JsonObject)block.DeepClone());
    launch.SystemPrompt.Add(FileAttachments.SystemPromptLine(files));
    launch.DisplayText = FileAttachments.Marker(files) + " " + (launch.DisplayText ?? launch.Prompt);

    // Files go with this message only (they stay in the conversation)
    var sent = _files.ToList();
    ClaudePalette.Post(_ => { foreach (var p in sent) Remove(p); });
  }
}
