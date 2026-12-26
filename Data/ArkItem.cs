using System.Globalization;

namespace ArkAdmin.Data;

public sealed record ArkItem(string Icon, string Name, string English, string Category, string Alias, string Path,
    bool Equipment, bool CanBlueprint, string Source) : CatalogEntry(Icon, Name, English, Category, Alias, Path, Source)
{
    private const string SapPath = "/Game/PrimalEarth/CoreBlueprints/Resources/PrimalItemResource_Sap.PrimalItemResource_Sap";

    protected override string AssetFolder => "Items";
    public bool IsCustom { get; init; }
    public string PickerLabel => IsCustom ? $"{Name} · {Source}" : Name;

    public string? MakeCommand(string quantityText, string qualityText, bool blueprint, out string problem) =>
        MakeCommand(new(quantityText, qualityText, blueprint), "", out problem);

    public string? MakeCommand(ItemOptions options, string recipient, out string problem)
    {
        if (!int.TryParse(options.Quantity.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int quantity) || quantity < 1)
        {
            problem = "数量需要填写大于 0 的整数";
            return null;
        }

        decimal quality = 0;
        if (Equipment && !decimal.TryParse(options.Quality.Trim(), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out quality))
        {
            problem = "品质需要填写大于或等于 0 的数值";
            return null;
        }

        string grant;
        if (recipient.Length > 0)
        {
            if (!int.TryParse(recipient.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int id))
            {
                problem = "请填写游戏内角色 ID（32 位整数）";
                return null;
            }
            grant = FormattableString.Invariant($"GiveItemToPlayer {id} \"Blueprint'{Path}'\"");
        }
        // GiveItem can fail for ordinary sap. Bare "Sap" also matches other items, so use the full asset name.
        else if (Path.Equals(SapPath, StringComparison.OrdinalIgnoreCase))
            grant = $"GFI {ClassName}";
        else
            grant = $"GiveItem \"Blueprint'{Path}'\"";

        problem = "";
        return FormattableString.Invariant($"admincheat {grant} {quantity} {quality:0.############################} {(CanBlueprint && options.Blueprint ? 1 : 0)}");
    }
}
