namespace ArkAdmin.Data;

internal sealed partial class Catalog
{
    // Each group lists exact blueprint classes. Display names and search aliases can span different species.
    private sealed record SaddleGroup(string[] Creatures, string[] Saddles);
    private Dictionary<string, ArkItem[]> _saddlesByCreature = [];

    public List<ArkItem> Saddles() => ReadRows(
        $"SELECT {ItemProjection} FROM item WHERE category='鞍具' ORDER BY name,source,id", ReadItem);

    public IReadOnlyList<ArkItem> SaddlesFor(ArkCreature creature) =>
        _saddlesByCreature.GetValueOrDefault(creature.ClassName, []);

    private Dictionary<string, ArkItem[]> BuildSaddleIndex()
    {
        var items = Saddles();
        var builtIn = items.Where(i => !i.IsCustom).ToDictionary(i => i.ClassName, StringComparer.OrdinalIgnoreCase);
        var index = new Dictionary<string, ArkItem[]>(StringComparer.OrdinalIgnoreCase);
        foreach (var group in ReadData<SaddleGroup>("saddles"))
        {
            var options = group.Saddles.Where(builtIn.ContainsKey).Select(key => builtIn[key]).ToArray();
            foreach (string creature in group.Creatures) index.Add(creature, options);
        }

        var custom = items.Where(i => i.IsCustom).ToList();
        if (custom.Count == 0) return index;
        var creatures = ReadRows("SELECT name,english,substr(path,instr(path,'.')+1) FROM creature",
            r => (Name: r.GetString(0), English: r.GetString(1), Class: r.GetString(2)));
        var classes = creatures.Select(c => c.Class).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var item in custom)
        {
            // Explicit mod targets take precedence. A name alone must identify one species.
            var targets = item.Alias.Split('|', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                .Select(alias => alias.EndsWith("_C", StringComparison.OrdinalIgnoreCase) ? alias[..^2] : alias)
                .Where(classes.Contains).ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (targets.Count == 0)
            {
                var matches = creatures.Where(c => item.English.Length > 0
                    ? item.English.Equals(c.English + " Saddle", StringComparison.OrdinalIgnoreCase)
                    : item.Name == c.Name + "鞍" || item.Name == c.Name + "鞍具").ToList();
                if (matches.Select(c => c.English).Distinct().Count() != 1) continue;
                foreach (var match in matches) targets.Add(match.Class);
            }
            foreach (string target in targets)
                index[target] = [.. index.GetValueOrDefault(target, []), item];
        }

        return index;
    }
}
