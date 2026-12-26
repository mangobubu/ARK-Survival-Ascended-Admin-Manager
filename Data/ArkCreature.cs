using System.Globalization;

namespace ArkAdmin.Data;

public sealed record ArkCreature(string Icon, string Name, string English, string Category, string Alias, string Path,
    string Source) : CatalogEntry(Icon, Name, English, Category, Alias, Path, Source)
{
    protected override string AssetFolder => "Creatures";
    public override string CardContext => $"{Category} · {(Source == "孤岛与通用生物" ? "通用" : Source)}";

    public string? MakeCommand(string levelText, string distanceText, bool tamed, out string problem) =>
        MakeCommand(new(levelText, distanceText, tamed), out problem);

    public string? MakeCommand(SummonOptions options, out string problem)
    {
        if (!int.TryParse(options.Level.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int level) || level < 1)
        {
            problem = "生物等级需要填写大于 0 的整数";
            return null;
        }
        if (!decimal.TryParse(options.Distance.Trim(), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out decimal distance))
        {
            problem = "前方距离需要填写大于或等于 0 的数值";
            return null;
        }

        problem = "";
        string target = $"\"Blueprint'{Path}'\"";
        string forward = distance.ToString("0.############################", CultureInfo.InvariantCulture);
        if (!options.Tamed) return FormattableString.Invariant($"admincheat SpawnDino {target} {forward} 0 0 {level}");
        string saddle = "\"\"";
        decimal quality = 0;
        if (options.SaddlePath.Length > 0)
        {
            var parameter = new CommandParameter("saddle", "鞍具", ArgumentKind.Blueprint);
            if (!parameter.TryFormat(options.SaddlePath, out saddle, out problem)) return null;
            if (!decimal.TryParse(options.SaddleQuality.Trim(), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out quality))
            {
                problem = "鞍具品质需要填写大于或等于 0 的数值";
                return null;
            }
        }
        var levels = new List<string>();
        foreach (var (key, label) in SummonOptions.Stats)
        {
            if (options.Points?.TryGetValue(key, out var raw) != true || string.IsNullOrWhiteSpace(raw)) continue;
            if (!int.TryParse(raw.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int points))
            {
                problem = $"{label}加点需要填写非负整数";
                return null;
            }
            if (points > 0) levels.Add(FormattableString.Invariant($"{key}={points}"));
        }
        return FormattableString.Invariant($"admincheat SpawnSetupDino {target} {saddle} {quality:0.############################} {level} \"{string.Join(',', levels)}\" {forward} 0 0");
    }
}
