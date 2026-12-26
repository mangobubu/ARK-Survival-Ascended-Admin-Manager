using System.Globalization;
using System.Text.RegularExpressions;

namespace ArkAdmin.Data;

public sealed record ItemOptions(string Quantity, string Quality, bool Blueprint);

public sealed record SummonOptions(string Level, string Distance, bool Tamed, string SaddlePath = "",
    string SaddleQuality = "0", Dictionary<string, string>? Points = null)
{
    public static readonly IReadOnlyDictionary<string, string> Stats = new Dictionary<string, string>
    {
        ["Health"] = "生命", ["Stamina"] = "耐力", ["Weight"] = "负重", ["MeleeDamageMultiplier"] = "近战伤害",
        ["Oxygen"] = "氧气", ["Food"] = "食物", ["SpeedMultiplier"] = "移动速度", ["CraftingSpeedMultiplier"] = "制作速度"
    };
}

public enum SavedKind { Item, Creature, Command }
public sealed record ActionSpec(SavedKind Kind, string Key, ItemOptions? Item = null, SummonOptions? Creature = null,
    string[]? Arguments = null, string? Preset = null, string Recipient = "");

public sealed record SavedEntry(long Id, string Name, ActionSpec Action)
{
    public string Display => Name;
}

public sealed record Kit(long Id, string Name);
public sealed record KitLine(long Id, ArkItem Item, ItemOptions Options)
{
    public string Display => $"{Item.Name} × {Options.Quantity}" +
        (Item.Equipment ? $" · 品质 {Options.Quality}" : "") + (Options.Blueprint ? " · 制作蓝图" : "");
}

public sealed record KitStep(long Id, string Label, string Command, string State)
{
    public string Display => (State switch { "sent" => "已发送", "sending" => "待核对", _ => "待发送" }) + "　" + Label;
}
internal sealed record KitBatch(long Id, string Recipient, List<KitStep> Steps);

public sealed record WorldPosition(string X, string Y, string Z)
{
    private const string Number = @"[+-]?(?:\d+(?:\.\d*)?|\.\d+)(?:[eE][+-]?\d+)?";
    private static readonly Regex ClipboardFormat = new(
        @$"^\s*(?:(?:admincheat\s+|cheat\s+)?SetPlayerPos\s+)?(?<x>{Number})[\s,]+(?<y>{Number})[\s,]+(?<z>{Number})(?:[\s,]+{Number}[\s,]+{Number})?\s*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex VectorFormat = new(
        @$"^\s*\(?\s*X\s*=\s*(?<x>{Number})[\s,]+Y\s*=\s*(?<y>{Number})[\s,]+Z\s*=\s*(?<z>{Number})\s*\)?\s*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public string Coordinates => $"{X} {Y} {Z}";
    public string Command => $"admincheat SetPlayerPos {Coordinates}";

    public static WorldPosition Parse(string text)
    {
        var match = ClipboardFormat.Match(text.Trim());
        if (!match.Success) match = VectorFormat.Match(text.Trim());
        if (!match.Success) throw new ArgumentException("请填写世界坐标 X Y Z，可直接粘贴游戏复制的坐标。");
        string Read(string key)
        {
            if (!float.TryParse(match.Groups[key].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) || !float.IsFinite(n))
                throw new ArgumentException("世界坐标需要填写有限数值。");
            return n.ToString("R", CultureInfo.InvariantCulture);
        }
        return new(Read("x"), Read("y"), Read("z"));
    }
}

public sealed record Waypoint(long Id, string Server, string Map, string Name, WorldPosition Position)
{
    public string Display => $"{Name}　·　{Server} / {Map}　·　{Position.Coordinates}";
}
