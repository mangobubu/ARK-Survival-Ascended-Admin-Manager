using ArkAdmin.Data;
using Microsoft.Data.Sqlite;

internal static class PersonalChecks
{
    private static void Expect(bool condition, string message)
    {
        if (!condition) throw new InvalidDataException(message);
    }

    private static void Reject<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new InvalidDataException("Expected " + typeof(T).Name);
    }

    public static void Run(string directory, ArkItem stone, ArkCreature rex)
    {
        var catalog = new Catalog(directory);
        catalog.Initialize();
        // An installed v0.5 catalog has schema 3, a populated item/creature index and preferences.
        catalog.ConsoleKey(118);
        using (var old = new SqliteConnection($"Data Source={Path.Combine(directory, "catalog.db")}"))
        {
            old.Open();
            using var cmd = old.CreateCommand();
            cmd.CommandText = """
                DROP TABLE kit_step; DROP TABLE kit_batch; DROP TABLE kit_line; DROP TABLE kit;
                DROP TABLE custom_item; DROP TABLE waypoint; DROP TABLE saved_action; PRAGMA user_version=3;
                """;
            cmd.ExecuteNonQuery();
        }
        catalog.Initialize();
        Expect(catalog.ConsoleKey() == 118 && catalog.Search(stone.Path, "", 0).Items.Single().IsCustom == false, "v3 upgrade lost data");

        const string path = "/Workshop/Items/TestSaddle.TestSaddle";
        var saddle = catalog.SaveCustomItem(null, $"\"BlueprintGeneratedClass'{path}_C'\"", "测试鞍", "Test Saddle", "鞍具", "测试模组", "旧搜索词", true, true);
        Expect(saddle.Path == path && catalog.Saddles().Any(i => i.Path == path && i.IsCustom), "Imported saddle identity");
        Expect(!catalog.SaddlesFor(rex).Any(i => i.IsCustom), "Unrelated mod saddle leaked into Rex options");
        Expect(catalog.Search("旧搜索词", "鞍具", 0, saddle.Source).Items.Single().Path == path, "Custom search and filters");
        Reject<ArgumentException>(() => catalog.SaveCustomItem(null, stone.Path.ToUpperInvariant(), "重复", "", "资源", "", "", false, false));
        Reject<ArgumentException>(() => catalog.SaveCustomItem(stone.Path, stone.Path, "替换", "", "资源", "", "", false, false));
        Reject<ArgumentException>(() => catalog.SaveCustomItem(null, path + "|Fly", "无效", "", "资源", "", "", false, false));
        var updated = catalog.SaveCustomItem(path.ToLowerInvariant(), path, "改名测试鞍", "", "鞍具", "另一个模组", "新搜索词|Rex_Character_BP_C", true, true);
        var raptor = (ArkCreature)catalog.Search(CatalogSection.Creatures, "Raptor_Character_BP_C", "", 0).Items.First();
        Expect(catalog.SaddlesFor(rex).Single(i => i.IsCustom).Path == path &&
            !catalog.SaddlesFor(raptor).Any(i => i.IsCustom), "Edited mod saddle must only appear for its target");
        Expect(catalog.Search("旧搜索词", "", 0).Total == 0 && catalog.Search("新搜索词", "", 0).Items.Single().Path == path, "Reindexed custom item");
        Expect(File.Exists(updated.ImageUri.LocalPath) || File.Exists(Path.Combine("Assets", "Items", updated.Icon + ".png")), "Custom item thumbnail");

        const string otherPath = "/Workshop/Items/Other.Other";
        catalog.SaveCustomItem(null, otherPath, "迅猛龙鞍", "", "鞍具", "", "", true, false);
        Expect(catalog.SaddlesFor(raptor).Single(i => i.IsCustom).Path == otherPath, "Chinese saddle name fallback");
        catalog.SaveCustomItem(otherPath, otherPath, "巨盗龙鞍", "", "鞍具", "", "", true, false);
        var sameName = catalog.Search(CatalogSection.Creatures, "巨盗龙", "常规生物", 0).Items.Cast<ArkCreature>().ToArray();
        Expect(sameName.Length == 2 && sameName.All(c => !catalog.SaddlesFor(c).Any(i => i.IsCustom)) &&
            !catalog.SaddlesFor(raptor).Any(i => i.IsCustom), "Ambiguous mod name or stale saddle after edit");
        catalog.SaveCustomItem(otherPath, otherPath, "巨盗龙鞍", "Megaraptor Saddle", "鞍具", "", "", true, false);
        Expect(sameName.Single(c => catalog.SaddlesFor(c).Any(i => i.IsCustom)).English == "Megaraptor", "English saddle name disambiguation");
        catalog.SaveCustomItem(otherPath, otherPath, "巨盗龙鞍", "Megaraptor Saddle", "资源", "", "", true, false);
        Expect(sameName.All(c => !catalog.SaddlesFor(c).Any(i => i.IsCustom)), "Recategorized saddle still visible");

        var advanced = new SummonOptions("150", "475.5", true, path, "3.5", new() { ["Weight"] = "12", ["Health"] = "2" });
        string? spawn = rex.MakeCommand(advanced, out _);
        Expect(spawn == $"admincheat SpawnSetupDino \"Blueprint'{rex.Path}'\" \"Blueprint'{path}'\" 3.5 150 \"Health=2,Weight=12\" 475.5 0 0", "Advanced summon argument order");
        Expect(rex.MakeCommand(advanced with { Tamed = false }, out _) == rex.MakeCommand("150", "475.5", false, out _), "Wild summon inherits saddle options");
        Expect(rex.MakeCommand(advanced with { Points = new() { ["Weight"] = "-3" } }, out _) == null &&
            rex.MakeCommand(advanced with { SaddleQuality = "NaN" }, out _) == null, "Invalid summon input accepted");

        var itemOptions = new ItemOptions("4", "2", true);
        var favorite = new ActionSpec(SavedKind.Creature, rex.Path, Creature: advanced);
        var give = new ActionSpec(SavedKind.Item, saddle.Path, Item: itemOptions, Recipient: "1234");
        var clock = new ActionSpec(SavedKind.Command, "SetTimeOfDay", Arguments: ["07:30"]);
        var toggle = new ActionSpec(SavedKind.Command, "SetGodMode", Arguments: [""], Preset: "0");
        foreach (var (label, spec) in new[] { ("霸王龙", favorite), ("寄送鞍具", give), ("清晨", clock), ("关闭无敌", toggle) }) catalog.SaveAction(label, spec);
        var reopened = new Catalog(directory);
        reopened.Initialize();
        var saved = reopened.Saved(false).ToDictionary(x => x.Name, x => x.Action);
        Expect(rex.MakeCommand(saved["霸王龙"].Creature!, out _) == spawn && saved["寄送鞍具"] == give &&
            saved["清晨"].Arguments!.Single() == "07:30" && saved["关闭无敌"].Preset == "0", "Favorite round trip");
        for (int i = 0; i < 32; i++) catalog.SaveAction("最近", give with { Recipient = i.ToString() }, true);
        catalog.SaveAction("清晨", clock, true);
        catalog.SaveAction("再用清晨", clock, true);
        var recent = reopened.Saved(true);
        Expect(recent.Count == 30 && recent[0].Name == "再用清晨" && recent.Count(r => r.Action.Key == clock.Key) == 1, "Recent retention and deduplication");

        long kit = catalog.AddToKit("巡服补给", saddle, itemOptions);
        Expect(catalog.AddToKit("巡服补给", stone, new("50", "0", false)) == kit, "Appending to a named kit created a duplicate");
        var lines = reopened.KitLines(kit);
        Expect(lines.Count == 2 && lines[0].Item.IsCustom && lines[0].Options == itemOptions, "Kit item parameters after restart");
        Reject<ArgumentException>(() => catalog.StartBatch(kit, "12|Fly"));
        Expect(reopened.LastBatch(kit) == null, "Failed batch left a partial journal");
        catalog.StartBatch(kit, "1234", lines);
        var batch = reopened.LastBatch(kit)!;
        Expect(batch.Recipient == "1234" && batch.Steps[0].Command == $"admincheat GiveItemToPlayer 1234 \"Blueprint'{path}'\" 4 2 1", "Targeted kit command");
        var first = batch.Steps[0].Id;
        var second = batch.Steps[1].Id;
        Expect(!catalog.ReserveStep(second) && catalog.ReserveStep(first) && !reopened.ReserveStep(first), "Duplicate or out-of-order dispatch");
        Expect(reopened.LastBatch(kit)!.Steps[0].State == "sending" && !reopened.ReserveStep(second), "Interrupted dispatch lost its checkpoint");
        reopened.ResolveStep(first, false);
        Expect(catalog.ReserveStep(first), "Confirmed unsent step cannot retry");
        catalog.ResolveStep(first, true);
        Expect(!catalog.ReserveStep(first) && catalog.ReserveStep(second), "Resume replayed a sent item");
        catalog.ResolveStep(second, true);
        Expect(reopened.LastBatch(kit)!.Steps.All(s => s.State == "sent"), "Final journal state");
        catalog.CloseBatch(batch.Id);
        catalog.RemoveKitLine(lines[1].Id);
        Reject<InvalidOperationException>(() => catalog.StartBatch(kit, "", lines));
        catalog.StartBatch(kit, "");
        Expect(catalog.LastBatch(kit)!.Steps.Single().Command == saddle.MakeCommand("4", "2", true, out _), "Self delivery");
        catalog.RemoveKit(kit);
        Expect(reopened.KitLines(kit).Count == 0 && reopened.LastBatch(kit) == null, "Kit cascade");

        Expect(WorldPosition.Parse(" -120.5 35 64 180 -40 ").Command == "admincheat SetPlayerPos -120.5 35 64", "Game clipboard format");
        Expect(WorldPosition.Parse("cheat SetPlayerPos -120.5 35 64") == WorldPosition.Parse("(X=-120.5,Y=35,Z=64)"), "Manual coordinate formats");
        foreach (string invalid in new[] { "", "1 2", "NaN 0 0", "1e300 0 0", "0 0 0|Fly", "abc 1 2 3" }) Reject<ArgumentException>(() => WorldPosition.Parse(invalid));
        long door = catalog.SaveWaypoint(null, "测试服", "孤岛", "南门", "-120.5 35 64 180 0");
        catalog.SaveWaypoint(null, "测试服", "焦土", "南门", "0 0 1");
        Reject<ArgumentException>(() => catalog.SaveWaypoint(null, "测试服", "孤岛", "南门", "1 2 3"));
        catalog.SaveWaypoint(door, "测试服", "孤岛", "基地", "-1 2 3");
        Expect(reopened.Waypoints().Single(p => p.Id == door).Position.Command == "admincheat SetPlayerPos -1 2 3", "Waypoint update after restart");
        catalog.RemoveWaypoint(door);
        Expect(reopened.Waypoints().Single().Map == "焦土", "Waypoint scope deletion");
        Console.WriteLine("Verified v3 upgrade, custom mod indexing, advanced summons, favorites and history, targeted kits, interruption recovery and scoped waypoints.");
    }
}
