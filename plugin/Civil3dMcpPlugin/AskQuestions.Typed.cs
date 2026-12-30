using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Civil3DMcpPlugin;

/// <summary>
/// civil3d_ask: questions whose answer is a value (docs/features/interactive-questions.md, phase 4). Same
/// panel as AskUserQuestion, with typed fields: a number with a unit and limits, free text, a station
/// range, or an object picked in the drawing (choices can be mixed in). Input:
/// <c>{ questions: [{ question, header?, type, options?, multiSelect?, unit?, min?, max?, objectType? }] }</c>.
/// Pure text work, unit tested.
/// </summary>
internal static partial class AskQuestions
{
  public const string TypedToolName = "civil3d_ask";

  /// <summary>Object types a pick can be limited to (civil3d_ask's objectType); anything else picks any object.</summary>
  public static readonly string[] PickTypes =
  {
    "Alignment", "Profile", "Surface", "FeatureLine", "Corridor", "CogoPoint", "Parcel", "Pipe", "Structure",
    "Polyline", "Line", "BlockReference", "Text",
  };

  /// <summary>The questions in a civil3d_ask call; empty when there are none.</summary>
  public static List<AskQuestion> ParseTyped(JsonObject? input)
  {
    var list = new List<AskQuestion>();
    if (input?["questions"] is not JsonArray questions) return list;
    foreach (var q in questions.OfType<JsonObject>())
    {
      var text = q["question"]?.ToString()?.Trim() ?? "";
      if (text.Length == 0) continue;
      var kind = (q["type"]?.ToString() ?? "").Trim().ToLowerInvariant() switch
      {
        "number" => AskKind.Number,
        "station_range" or "stationrange" or "station range" => AskKind.StationRange,
        "pick" => AskKind.Pick,
        "choice" => AskKind.Choice,
        _ => AskKind.Text,
      };
      var options = (q["options"] as JsonArray ?? new JsonArray()).Select(o => o switch
        {
          JsonObject obj => new AskOption(obj["label"]?.ToString()?.Trim() ?? "", obj["description"]?.ToString()?.Trim() ?? ""),
          JsonValue v => new AskOption(v.ToString().Trim(), ""),
          _ => new AskOption("", ""),
        })
        .Where(o => o.Label.Length > 0).ToList();
      if (kind == AskKind.Choice && options.Count == 0) kind = AskKind.Text;   // a choice with nothing to choose
      var objectType = PickTypes.FirstOrDefault(t => string.Equals(t, q["objectType"]?.ToString()?.Trim(), StringComparison.OrdinalIgnoreCase)) ?? "";
      list.Add(new AskQuestion(text, q["header"]?.ToString()?.Trim() ?? "", options,
        kind == AskKind.Choice && q["multiSelect"] is JsonValue m && m.TryGetValue<bool>(out var multi) && multi,
        kind, q["unit"]?.ToString()?.Trim() ?? "", Number(q["min"]), Number(q["max"]), objectType));
    }
    return list;
  }

  private static double? Number(JsonNode? node) =>
    node is JsonValue v && (v.TryGetValue<double>(out var d) || double.TryParse(v.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out d))
      ? d : null;

  // ---- Numbers ----------------------------------------------------------------------

  /// <summary>
  /// A typed number checked against the question's limits: the value, or why it isn't one. Commas as
  /// thousands separators and the unit typed after the number ("12.5 ft") are fine.
  /// </summary>
  public static (double? Value, string? Problem) CheckNumber(string text, AskQuestion q)
  {
    var t = text.Trim().Replace(",", "");
    if (q.Unit.Length > 0 && t.EndsWith(q.Unit, StringComparison.OrdinalIgnoreCase)) t = t[..^q.Unit.Length].Trim();
    if (!double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
      return (null, "Enter a number" + (q.Unit.Length > 0 ? $" (in {q.Unit})" : "") + ".");
    if (q.Min is { } min && value < min) return (null, $"At least {Format(min)}{UnitSuffix(q)}.");
    if (q.Max is { } max && value > max) return (null, $"At most {Format(max)}{UnitSuffix(q)}.");
    return (value, null);
  }

  public static string Format(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);

  private static string UnitSuffix(AskQuestion q) => q.Unit.Length > 0 ? " " + q.Unit : "";

  /// <summary>The answer text for a number: "12.5 ft".</summary>
  public static string NumberAnswer(double value, AskQuestion q) => Format(value) + UnitSuffix(q);

  // ---- Stations ---------------------------------------------------------------------

  private static readonly Regex StationText = new(@"^\s*(-)?\s*(\d+)\s*\+\s*(\d{1,2}(?:\.\d*)?)\s*$");

  /// <summary>A station as typed: "12+34.56", "12+00" or a plain number of feet or meters ("1234.56").</summary>
  public static bool TryParseStation(string text, out double station)
  {
    station = 0;
    var m = StationText.Match(text.Replace(",", ""));
    if (m.Success)
    {
      var hundreds = double.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
      var rest = double.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture);
      if (rest >= 100) return false;
      station = (hundreds * 100 + rest) * (m.Groups[1].Success ? -1 : 1);
      return true;
    }
    return double.TryParse(text.Trim().Replace(",", ""), NumberStyles.Float, CultureInfo.InvariantCulture, out station);
  }

  /// <summary>A station the way plans write it: 1234.5 → "12+34.50".</summary>
  public static string FormatStation(double station)
  {
    var sign = station < 0 ? "-" : "";
    var a = Math.Round(Math.Abs(station), 2);
    var hundreds = Math.Floor(a / 100);
    var rest = a - hundreds * 100;
    return $"{sign}{hundreds.ToString("0", CultureInfo.InvariantCulture)}+{rest.ToString("00.00", CultureInfo.InvariantCulture)}";
  }

  /// <summary>A station range from two typed stations: the answer text ("10+00.00 to 25+00.00"), or why it isn't one.</summary>
  public static (string? Answer, string? Problem) CheckStationRange(string from, string to)
  {
    if (!TryParseStation(from, out var a)) return (null, "Enter the start station, like 10+00 or 1000.");
    if (!TryParseStation(to, out var b)) return (null, "Enter the end station, like 25+00 or 2500.");
    if (b <= a) return (null, "The end station must be after the start station.");
    return ($"{FormatStation(a)} to {FormatStation(b)}", null);
  }

  // ---- The result Claude gets ---------------------------------------------------------------

  /// <summary>
  /// civil3d_ask's tool result: the same "question"="answer" line Claude Code writes for AskUserQuestion
  /// (so the conversation shows it the same way), then the answers as JSON for exact values.
  /// </summary>
  public static string TypedResult(IReadOnlyList<AskQuestion> questions, IReadOnlyDictionary<string, string> answers)
  {
    var pairs = questions.Where(q => answers.ContainsKey(q.Text))
      .Select(q => $"\"{q.Text}\"=\"{answers[q.Text]}\"");
    var json = new JsonObject();
    foreach (var q in questions)
      if (answers.TryGetValue(q.Text, out var a)) json[q.Text] = a;
    return new StringBuilder(AnsweredPrefix).Append(' ').Append(string.Join(", ", pairs)).Append('.')
      .Append("\n\nAnswers as JSON: ").Append(json.ToJsonString(new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
      .ToString();
  }
}
