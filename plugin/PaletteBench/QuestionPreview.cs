using Civil3DMcpPlugin;

namespace PaletteBench;

/// <summary>--question: a picture of the question panel as it would sit above the palette's message box.</summary>
internal sealed partial class Bench
{
  private void RunQuestion()
  {
    try
    {
      var t = Theme.Current;
      Form.BackColor = t.Background;
      Form.Font = t.CreateFont();
      var panel = new QuestionPanel
      {
        Font = Form.Font,
        // Stand-ins so the pick buttons draw enabled (there's no drawing here)
        Picker = _ => (null, "No drawing here."),
        StationPicker = () => (null, null, null, "No drawing here."),
      };
      Form.Controls.Add(panel);
      var typed = _o.Typed switch
      {
        "number" => new AskQuestion("How much deeper should the pond be?", "Depth", Array.Empty<AskOption>(), false, AskKind.Number, "ft", 0.5, 10),
        "station" => new AskQuestion("Which part of the corridor should the labels cover?", "Range", Array.Empty<AskOption>(), false, AskKind.StationRange),
        "pick" => new AskQuestion("Which alignment is the centerline?", "Alignment", Array.Empty<AskOption>(), false, AskKind.Pick, ObjectType: "Alignment"),
        "text" => new AskQuestion("What should the new surface be called?", "Name", Array.Empty<AskOption>(), false, AskKind.Text),
        _ => null,
      };
      var questions = new List<AskQuestion>
      {
        typed ?? (_o.Multi
          ? new AskQuestion("Which layers should the labels go on?", "Layers", new[]
            {
              new AskOption("C-ROAD-LABL", "Road labels, the office standard"),
              new AskOption("C-PROF-TEXT", "Profile text, used on the sheets"),
              new AskOption("C-ANNO", ""),
            }, true)
          : new AskQuestion("Which surface should the volume use as the base?", "Surface", new[]
            {
              new AskOption("EG", "Existing ground from the 2024 survey"),
              new AskOption("EG-Lidar", "County lidar, coarser but covers the whole site"),
              new AskOption("FG", "Finished grade (would give a zero volume against itself)"),
            }, false)),
        new AskQuestion("Station range?", "Range", new[] { new AskOption("Whole alignment", ""), new AskOption("10+00 to 25+00", "") }, false),
        new AskQuestion("Label style?", "Style", new[] { new AskOption("Standard", "") }, false),
      };
      panel.Open(questions, _ => { });
      if (_o.Multi) { }   // nothing picked: Submit disabled
      for (int i = 0; i < 10; i++) { Application.DoEvents(); Thread.Sleep(20); }
      using var bmp = new Bitmap(panel.Width, panel.Height);
      panel.DrawToBitmap(bmp, new Rectangle(0, 0, panel.Width, panel.Height));
      bmp.Save(_o.Question!, System.Drawing.Imaging.ImageFormat.Png);
    }
    catch (Exception ex)
    {
      File.WriteAllText(_o.Question! + ".txt", ex.ToString());
      ExitCode = 1;
    }
    Form.Close();
  }
}
