using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace ArkAdmin.Data;

public sealed record AdminAction(string Label, string Syntax, string Description, bool Local = false, bool Confirm = false)
{
    public string ConsoleText => Local ? Syntax : $"admincheat {Syntax}";
}

public enum CommandRoute { Admin, Client, Reference }
public enum ArgumentKind { Text, Bool, Int, Long, Byte, SByte, Short, Number, Time, Blueprint, Quoted, Message }
public sealed record CommandPreset(string Label, string Arguments, string Description);

public sealed record CommandParameter(string Key, string Label, ArgumentKind Kind = ArgumentKind.Text,
    string? Default = null, string? Hint = null, double? Min = null, double? Max = null, bool AllowEmpty = false)
{
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
    private static readonly Regex ObjectPath = new(@"^/(?:[\w.-]+/)+[\w.-]+$", RegexOptions.CultureInvariant);
    public string Header => Default is null ? Label : $"{Label}（可选）";
    public string Placeholder => Hint ?? (Default is not null ? $"游戏默认值：{(Default.Length == 0 ? "空字符串" : Default)}" : Kind switch
    {
        ArgumentKind.Int or ArgumentKind.Long or ArgumentKind.Byte or ArgumentKind.SByte or ArgumentKind.Short => "输入整数",
        ArgumentKind.Number => "输入数值，小数点使用 .",
        ArgumentKind.Time => "例如 12:30 或 12:30:00",
        ArgumentKind.Blueprint => "输入完整蓝图路径",
        _ => $"输入 {Key}"
    });

    internal bool TryFormat(string raw, out string value, out string error)
    {
        value = raw.Trim();
        error = "";
        if (raw.Any(c => char.IsControl(c) || c is '|' or ';' or '\u2028' or '\u2029'))
        {
            error = $"{Label}含有换行或命令分隔符";
            return false;
        }
        if (value.Length >= 2 && value[0] == '"' && value[^1] == '"') value = value[1..^1];
        if (value.Contains('"'))
        {
            error = $"{Label}中包含未配对或嵌套的双引号";
            return false;
        }
        if (string.IsNullOrWhiteSpace(value) && Default != "" && !AllowEmpty)
        {
            error = $"请填写{Label}";
            return false;
        }

        if (Kind == ArgumentKind.Bool)
        {
            if (value == "1" || value.Equals("true", StringComparison.OrdinalIgnoreCase)) { value = "true"; return true; }
            if (value == "0" || value.Equals("false", StringComparison.OrdinalIgnoreCase)) { value = "false"; return true; }
            error = $"请选择{Label}";
            return false;
        }
        if (Kind is ArgumentKind.Int or ArgumentKind.Long or ArgumentKind.Short or ArgumentKind.Byte or ArgumentKind.SByte)
        {
            if (!long.TryParse(value, NumberStyles.AllowLeadingSign, Invariant, out var number) ||
                Kind == ArgumentKind.Int && number is < int.MinValue or > int.MaxValue ||
                Kind == ArgumentKind.Short && number is < short.MinValue or > short.MaxValue ||
                Kind == ArgumentKind.SByte && number is < sbyte.MinValue or > sbyte.MaxValue ||
                Kind == ArgumentKind.Byte && number is < 0 or > 255)
            {
                error = $"{Label}需要填写有效范围内的整数";
                return false;
            }
            value = number.ToString(Invariant);
            return InRange(number, out error);
        }
        if (Kind == ArgumentKind.Number)
        {
            if (!float.TryParse(value, NumberStyles.Float, Invariant, out float number) || !float.IsFinite(number))
            {
                error = $"{Label}需要填写有限数值";
                return false;
            }
            value = number.ToString("R", Invariant);
            return InRange(number, out error);
        }
        if (Kind == ArgumentKind.Time)
        {
            if (!TimeOnly.TryParseExact(value, ["H:mm", "HH:mm", "H:mm:ss", "HH:mm:ss"], Invariant, DateTimeStyles.None, out var time))
            {
                error = "请输入 24 小时制的游戏时间，例如 06:30 或 18:00:00";
                return false;
            }
            value = time.ToString("HH:mm:ss", Invariant);
            return true;
        }
        if (Kind == ArgumentKind.Blueprint && value.Length > 0)
        {
            if (value.StartsWith("Blueprint'", StringComparison.OrdinalIgnoreCase) && value.EndsWith('\'')) value = value[10..^1];
            if (!ObjectPath.IsMatch(value))
            {
                error = $"{Label}需要填写 /Game/… 或 /模组名/… 的完整蓝图路径";
                return false;
            }
            if (!value[(value.LastIndexOf('/') + 1)..].Contains('.')) value += "." + value[(value.LastIndexOf('/') + 1)..];
            value = $"\"Blueprint'{value}'\"";
            return true;
        }
        if (Kind == ArgumentKind.Message && string.IsNullOrWhiteSpace(value))
        {
            error = $"请填写{Label}";
            return false;
        }
        bool quote = value.Length == 0 || Kind == ArgumentKind.Quoted || Kind != ArgumentKind.Message && value.Any(char.IsWhiteSpace);
        if (quote && value.EndsWith('\\'))
        {
            error = $"{Label}不能以反斜杠结束";
            return false;
        }
        if (quote) value = $"\"{value}\"";
        return true;
    }

    private bool InRange(double number, out string error)
    {
        if (number < Min) { error = $"{Label}的最小值为 {Min}"; return false; }
        if (number > Max) { error = $"{Label}的最大值为 {Max}"; return false; }
        error = "";
        return true;
    }
}

public sealed class AdminCommand
{
    public required string Verb { get; init; }
    public required string Label { get; init; }
    public required string Category { get; init; }
    public required string Owner { get; init; }
    public string Description { get; init; } = "";
    public string Aliases { get; init; } = "";
    public string Button { get; init; } = "执行命令";
    public bool Confirm { get; init; }
    public CommandRoute Route { get; init; }
    public CommandParameter[] Parameters { get; init; } = [];
    public CommandPreset[] Presets { get; init; } = [];
    public string Context => Route == CommandRoute.Reference ? $"{Category} · 仅供查阅" : Category;
    public string Format => string.Join(' ', new[] { Verb }.Concat(Parameters.Select(
        p => p.Default is null ? $"<{p.Key}>" : $"[{p.Key}={p.Default}]")));

    public AdminAction? Prepare(IReadOnlyList<string> input, out string error)
    {
        error = "";
        if (Route == CommandRoute.Reference) { error = Description; return null; }
        if (input.Count != Parameters.Length) { error = "参数列表与当前命令不匹配"; return null; }
        int last = Parameters.Length - 1;
        while (last >= 0 && Parameters[last].Default != null && input[last].Length == 0) last--;
        var words = new List<string> { Verb };
        for (int i = 0; i <= last; i++)
        {
            var parameter = Parameters[i];
            string? raw = input[i].Length == 0 ? parameter.Default : input[i];
            if (raw is null || (raw.Length > 0 && string.IsNullOrWhiteSpace(raw)))
            {
                error = $"请填写{parameter.Label}";
                return null;
            }
            if (!parameter.TryFormat(raw, out string argument, out error)) return null;
            words.Add(argument);
        }
        return new AdminAction(Label, string.Join(' ', words), Description, Route == CommandRoute.Client, Confirm);
    }

    public IEnumerable<AdminAction> QuickActions => Route == CommandRoute.Reference ? [] : Presets.Select(p =>
        new AdminAction(p.Label, $"{Verb} {p.Arguments}", p.Description, Route == CommandRoute.Client, Confirm));
}

public static class AdminCommandCatalog
{
    public static IReadOnlyList<AdminCommand> All { get; } = Load();
    public static IReadOnlyList<string> Categories { get; } = All.Select(c => c.Category).Distinct().ToArray();

    private static IReadOnlyList<AdminCommand> Load()
    {
        using var stream = typeof(AdminCommandCatalog).Assembly.GetManifestResourceStream("ArkAdmin.Data.admin-commands.json")
            ?? throw new InvalidDataException("缺少管理员命令目录");
        var options = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
        options.Converters.Add(new JsonStringEnumConverter());
        return JsonSerializer.Deserialize<AdminCommand[]>(stream, options) ?? throw new InvalidDataException("管理员命令目录无效");
    }

    public static IReadOnlyList<AdminCommand> Search(string query, string? category = null)
    {
        var commands = All.Where(c => string.IsNullOrEmpty(category) || c.Category == category);
        string exact = query.Trim();
        foreach (string prefix in new[] { "admincheat ", "cheat " })
            if (exact.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) { exact = exact[prefix.Length..].TrimStart(); break; }
        var words = exact.Split((char[]?)null, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) return commands.ToArray();
        return commands.Where(c => words.All(w =>
            c.Label.Contains(w, StringComparison.OrdinalIgnoreCase) || c.Verb.Contains(w, StringComparison.OrdinalIgnoreCase) ||
            c.Aliases.Contains(w, StringComparison.OrdinalIgnoreCase) || c.Category.Contains(w, StringComparison.OrdinalIgnoreCase) ||
            c.Button.Contains(w, StringComparison.OrdinalIgnoreCase) ||
            c.Presets.Any(p => p.Label.Contains(w, StringComparison.OrdinalIgnoreCase) || p.Arguments.Equals(w, StringComparison.OrdinalIgnoreCase))))
            .OrderBy(c => c.Verb.Equals(exact, StringComparison.OrdinalIgnoreCase) || c.Label.Equals(exact, StringComparison.OrdinalIgnoreCase) ? 0 :
                c.Aliases.Split('|').Contains(exact, StringComparer.OrdinalIgnoreCase) ? 1 : 2)
            .ToArray();
    }
}
