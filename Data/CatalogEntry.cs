namespace ArkAdmin.Data;

internal enum CatalogSection { Items, Creatures }

public abstract record CatalogEntry(string Icon, string Name, string English, string Category, string Alias, string Path, string Source)
{
    protected abstract string AssetFolder { get; }
    public Uri ImageUri => new(System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", AssetFolder, Icon + ".png"));
    public string ClassName => Path[(Path.LastIndexOf('.') + 1)..];
    public string OriginLabel => $"{Source} · {Category}";
    public virtual string CardContext => Source;
    public bool IsCreature => this is ArkCreature;
    public string CardHint => $"{Name} / {English}\n{OriginLabel}\n{Path}";
    public string IconHint => Icon.StartsWith("category-", StringComparison.Ordinal) ? $"{Category}分类图标" :
        IsCreature ? $"{Name} · 物种参考图" : Name;
}
