using System.Text.Json;
using System.Text.RegularExpressions;
using ArkAdmin.Data;
using Microsoft.Data.Sqlite;

// Run from the project root. The temporary databases never touch the desktop app's settings.
static void Check(bool passed, string message)
{
    if (!passed) throw new InvalidDataException(message);
}

var commands = AdminCommandCatalog.All;
var byVerb = commands.ToDictionary(c => c.Verb, StringComparer.OrdinalIgnoreCase);
Check(commands.Count >= 610 && commands.Count(c => c.Route != CommandRoute.Reference) >= 574, "Incomplete admin catalog");
Check(byVerb.ContainsKey("InfiniteWeight") && byVerb.ContainsKey("DeepPockets"), "Missing weight commands");
foreach (var command in commands)
{
    Check(command.Label.Any(c => c is >= '\u3400' and <= '\u9fff') && !string.IsNullOrEmpty(command.Owner), command.Verb);
    if (command.Route == CommandRoute.Reference)
    {
        Check(command.Prepare([], out _) == null && !command.QuickActions.Any(), "Reference entry can execute: " + command.Verb);
        continue;
    }
    var inputs = command.Parameters.Select(p => p.Default ?? (p.Kind switch
    {
        ArgumentKind.Bool => "false", ArgumentKind.Time => "07:15", ArgumentKind.Blueprint => "/Game/Test/Sample.Sample",
        ArgumentKind.Text or ArgumentKind.Quoted or ArgumentKind.Message => "Sample", _ => "1"
    })).ToArray();
    var prepared = command.Prepare(inputs, out string issue);
    Check(prepared != null, $"Unusable form {command.Verb}: {issue}");
    Check(prepared!.ConsoleText.Split(' ')[0] == (command.Route == CommandRoute.Client ? command.Verb : "admincheat"), command.Verb + " routing");
    Check(!prepared.ConsoleText.Any(c => char.IsControl(c) || c is '|' or ';') && !prepared.ConsoleText.Contains('<'), command.Verb + " not a single finished command");
    int required = Array.FindIndex(command.Parameters, p => p.Default == null);
    if (required >= 0)
    {
        inputs[required] = "";
        Check(command.Prepare(inputs, out _) == null, "Missing required argument accepted: " + command.Verb);
    }
    else Check(command.Prepare(command.Parameters.Select(_ => "").ToArray(), out _)?.Syntax == command.Verb, "Trailing optionals " + command.Verb);
}
string? Build(string verb, params string[] args) => byVerb[verb].Prepare(args, out _)?.ConsoleText;
Check(Build("InfiniteWeight") == "admincheat InfiniteWeight" && Build("DeepPockets") == "admincheat DeepPockets", "Weight needs its dedicated toggle");
Check(Build("WhoAmI") == "WhoAmI" && Build("ShowMyAdminManager") == "ShowMyAdminManager", "Direct console routing");
Check(Build("SetTimeOfDay", "7:30") == "admincheat SetTimeOfDay 07:30:00" && Build("SetTimeOfDay", "25:70") == null, "Time parsing");
Check(Build("SetPlayerPos", "-24.5", "0", "16") == "admincheat SetPlayerPos -24.5 0 16", "Signed coordinates");
Check(Build("TeleportPlayerIDToMe", "4294967295") == "admincheat TeleportPlayerIDToMe 4294967295" &&
    Build("TeleportPlayerIDToMe", "9999999999999999999999") == null, "64-bit player ID");
Check(Build("ServerChatTo", "abc123", "Hello tribe") == "admincheat ServerChatTo \"abc123\" Hello tribe", "Account and message formatting");
Check(Build("KickPlayer", "\"\"") == null && Build("GiveItem", "\"\"", "1", "0", "false") == null, "Quoted empty required identifier");
Check(Build("SpawnSetupDino","/Game/Test/Rex.Rex","\"\"","0","150","\"\"","500","0","0")
    == "admincheat SpawnSetupDino \"Blueprint'/Game/Test/Rex.Rex'\" \"\" 0 150 \"\" 500 0 0", "Supported empty saddle and stats fields");
Check(Build("GiveItem", "/Game/Test/Stone", "2", "0", "1") == "admincheat GiveItem \"Blueprint'/Game/Test/Stone.Stone'\" 2 0 true", "Blueprint formatting");
Check(Build("TPCoords", "24.5", "30", "", "2") == "admincheat TPCoords 24.5 30 0 2", "Interior optional defaults");
Check(Build("SetGodMode","") == null && Build("SetGodMode","neither") == null, "Required booleans");
Check(Build("SetBabyAge","1.5") == null && Build("SetPlayerPos","1","NaN","2")==null, "Numbers outside supported range");
foreach (string invalid in new[] { "hi|Fly", "hi;Fly", "hi\r\nFly", "hi\u2028Fly", "hi\"there" })
    Check(Build("Broadcast",invalid)==null, "Invalid single-line message: "+invalid);
Check(byVerb["DestroyWildDinos"].Confirm && byVerb["ClearPlayerInventory"].Confirm && !byVerb["InfiniteWeight"].Confirm, "Action review flags");
var actions = commands.SelectMany(c => c.QuickActions.Concat(c.Parameters.Length == 0 && c.Prepare([], out _) is { } a ?
    new[] { a with { Label = c.Button } } : Array.Empty<AdminAction>())).ToArray();
var expectedCommands = new Dictionary<string, string>
{
    ["飞行"] = "admincheat Fly", ["穿墙"] = "admincheat Ghost", ["恢复行走"] = "admincheat Walk",
    ["开启上帝模式"] = "admincheat SetGodMode 1", ["关闭上帝模式"] = "admincheat SetGodMode 0",
    ["补满一次"] = "admincheat RefillStats", ["切换无限状态"] = "admincheat InfiniteStats",
    ["让生物忽略我"] = "admincheat EnemyInvisible true", ["恢复正常仇恨"] = "admincheat EnemyInvisible false",
    ["切换创造模式"] = "admincheat GiveCreativeMode"
};
foreach (var (label, command) in expectedCommands)
    Check(actions.Single(a => a.Label == label).ConsoleText == command, $"Incorrect admin action: {label}");
Check(actions.All(a => !a.ConsoleText.Any(ch => char.IsControl(ch) || ch == '|')), "Each action must be one console command");
Check(AdminCommandCatalog.Search("  fLY ")[0].Verb == "Fly" && AdminCommandCatalog.Search("恢复行走")[0].Verb == "Walk", "Fly/Walk discovery");
Check(AdminCommandCatalog.Search("无敌").Any(c => c.Verb == "SetGodMode"), "God mode discovery");
Check(AdminCommandCatalog.Search("admincheat SetGodMode 0").Single().Verb == "SetGodMode" &&
    AdminCommandCatalog.Search("切换无限状态").Any(c => c.Verb == "InfiniteStats"), "Legacy preset syntax and button labels remain searchable");
Check(AdminCommandCatalog.Search("gcm")[0].Verb=="GCM", "Creative mode alias");
Check(AdminCommandCatalog.Search("admincheat InfiniteWeight")[0].Verb=="InfiniteWeight" && AdminCommandCatalog.Search("负重")[0].Verb=="InfiniteWeight", "Weight discovery");
Check(AdminCommandCatalog.Search("传送","生物与驯养").Count == 0 && AdminCommandCatalog.Search("unknown-game-command").Count == 0, "Search scopes");

using var file = File.OpenRead("Data/items.json");
var rows = JsonSerializer.Deserialize<ArkItem[]>(file, new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
var paths = rows.Select(i => i.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
Check(rows.Length >= 3198 && paths.Count == rows.Length, "Missing or duplicate catalog entries");
var sap = rows.Single(i => i.Path.Contains("PrimalItemResource_Sap", StringComparison.OrdinalIgnoreCase));
foreach (var item in rows)
{
    Check(Regex.IsMatch(item.Path, @"^/(?:[A-Za-z0-9_-]+/)+([A-Za-z0-9_-]+)\.\1$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant), $"Invalid object path {item.Path}");
    Check(!string.IsNullOrEmpty(item.English) && item.Name.Any(c => c is >= '\u3400' and <= '\u9fff'), $"Unlocalized item {item.Path}");
    Check(File.Exists(Path.Combine("Assets", "Items", item.Icon + ".png")), $"Missing image {item.Icon}");
    var expected = item == sap ? "admincheat GFI PrimalItemResource_Sap 10 0 0" :
        $"admincheat GiveItem \"Blueprint'{item.Path}'\" 10 {(item.Equipment ? 2 : 0)} {(item.CanBlueprint ? 1 : 0)}";
    Check(item.MakeCommand("10", "2", true, out _) == expected, item.Path);
}
var sapOptions = new ItemOptions("100", "0", false);
const string sapCommand = "admincheat GFI PrimalItemResource_Sap 100 0 0";
Check(sap.MakeCommand(sapOptions, "", out _) == sapCommand, "Ordinary sap for the current character");
Check(sap.MakeCommand(sapOptions, "1234", out _) == $"admincheat GiveItemToPlayer 1234 \"Blueprint'{sap.Path}'\" 100 0 0",
    "A targeted sap grant must keep the recipient");
Check(sap.MakeCommand("0", "0", false, out _) == null && sap.MakeCommand(sapOptions, "12|Fly", out _) == null,
    "Sap quantity and recipient validation");
var customSap = sap with { IsCustom = true, Path = "/Workshop/Items/PrimalItemResource_Sap.PrimalItemResource_Sap" };
Check(customSap.MakeCommand(sapOptions, "", out _) == $"admincheat GiveItem \"Blueprint'{customSap.Path}'\" 100 0 0",
    "Mods with the same sap class must keep their path");
var stone = rows.Single(i => i.ClassName == "PrimalItemResource_Stone");
using var creatureFile = File.OpenRead("Data/creatures.json");
var creatures = JsonSerializer.Deserialize<ArkCreature[]>(creatureFile, new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
var creaturePaths = creatures.Select(c => c.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
Check(creatures.Length >= 1270 && creaturePaths.Count == creatures.Length && !paths.Overlaps(creaturePaths), "Creature directory identity");
foreach (var c in creatures)
{
    Check(Regex.IsMatch(c.Path, @"^/(?:[\w-]+/)+[\w-]+\.[\w-]+$") && !c.ClassName.EndsWith("_C"), c.Path);
    Check(c.Name.Any(ch => ch is >= '\u3400' and <= '\u9fff') && c.English.Length > 0, $"Creature label {c.Path}");
    Check(File.Exists(Path.Combine("Assets", "Creatures", c.Icon + ".png")), $"Missing creature portrait {c.Icon}");
    Check(c.MakeCommand("150", "500", false, out _) == $"admincheat SpawnDino \"Blueprint'{c.Path}'\" 500 0 0 150", $"Wild {c.Path}");
    Check(c.MakeCommand("80", "250.5", true, out _) == $"admincheat SpawnSetupDino \"Blueprint'{c.Path}'\" \"\" 0 80 \"\" 250.5 0 0", $"Tamed {c.Path}");
}
var rex = creatures.Single(c => c.ClassName == "Rex_Character_BP");
foreach (var badLevel in new[] { "", "-1", "0", "1.5", "1|other", "2147483648" })
    Check(rex.MakeCommand(badLevel, "500", false, out _) == null, $"Invalid creature level {badLevel}");
foreach (var badDistance in new[] { "", "-1", "NaN", "1|other" })
    Check(rex.MakeCommand("150", badDistance, true, out _) == null, $"Invalid spawn distance {badDistance}");
Check(rex.MakeCommand("1", "0", false, out _)?.EndsWith(" 0 0 0 1") == true, "Zero distance and level one");
var temp = Directory.CreateTempSubdirectory("ArkAdmin-catalog-check-");
try
{
    var path = Path.Combine(temp.FullName, "catalog.db");
    using (var old = new SqliteConnection($"Data Source={path}"))
    {
        old.Open();
        using var sql = old.CreateCommand();
        sql.CommandText = """
            CREATE TABLE item(id INTEGER PRIMARY KEY, icon TEXT NOT NULL, name TEXT NOT NULL, english TEXT NOT NULL,
                category TEXT NOT NULL, alias TEXT NOT NULL, path TEXT NOT NULL UNIQUE, equipment INTEGER NOT NULL);
            CREATE INDEX item_category ON item(category,id);
            CREATE TABLE term(value TEXT COLLATE NOCASE NOT NULL,item_id INTEGER NOT NULL REFERENCES item(id),
                PRIMARY KEY(value,item_id)) WITHOUT ROWID;
            CREATE TABLE preference(key TEXT PRIMARY KEY,value INTEGER NOT NULL);
            INSERT INTO item VALUES(901,'stone','旧译名','Stone','资源','旧别名',$path,0);
            INSERT INTO term VALUES('旧别名',901);
            INSERT INTO preference VALUES('console_key',117);
            PRAGMA user_version = 1;
            """;
        sql.Parameters.AddWithValue("$path", stone.Path);
        sql.ExecuteNonQuery();
    }

    var catalog = new Catalog(temp.FullName);
    catalog.Initialize();
    catalog.Initialize();
    Check(catalog.ConsoleKey() == 117 && catalog.Search("旧别名", "", 0).Total == 0, "Upgrade lost preference or left obsolete index entries");
    using (var migrated = new SqliteConnection($"Data Source={path}"))
    {
        migrated.Open();
        using var cmd = migrated.CreateCommand();
        cmd.CommandText = "SELECT id FROM item WHERE path=$path";
        cmd.Parameters.AddWithValue("$path", stone.Path);
        Check((long)cmd.ExecuteScalar()! == 901, "Upgrade replaced an existing item ID");
    }
    var filters = catalog.Filters();
    Check(filters.Categories.Count >= 23 && filters.Sources.Any(s => s.StartsWith("模组")), "Filter lists incomplete");
    var collected = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    for (int page = 0; page * Catalog.PageSize < rows.Length; page++)
    {
        var result = catalog.Search("", "", page);
        Check(result.Total == rows.Length && result.Items.Count <= Catalog.PageSize, "Wrong page count");
        foreach (var item in result.Items) Check(collected.Add(item.Path), "Repeated page entry");
    }
    Check(collected.SetEquals(paths), "Some blueprints are unreachable");
    Check(catalog.Search("石头", "", 0).Items.First().Path == stone.Path, "Exact-name ordering");
    var sapResult = catalog.Search("树脂", "资源", 0).Items.First();
    Check(sapResult.Path == sap.Path && sapResult.MakeCommand(sapOptions, "", out _) == sapCommand, "Chinese sap lookup");
    var sapKit = catalog.AddToKit("树脂", sapResult, sapOptions);
    catalog.StartBatch(sapKit, "");
    Check(catalog.LastBatch(sapKit)!.Steps.Single().Command == sapCommand, "Exactly one sap grant per kit line");
    Check(catalog.Search("铁锭", "资源", 0).Items.Any(i => i.ClassName == "PrimalItemResource_MetalIngot"), "Legacy aliases");
    Check(catalog.Search("复制器", "建筑", 0).Items.Any(i => i.English == "Tek Replicator"), "Chinese infix index");
    Check(catalog.Search(stone.Path, "", 0).Total == 1 && catalog.Search(stone.ClassName + "_C", "", 0).Total == 1, "Blueprint search");
    Check(catalog.Search("fabricated pistol", "武器", 0, "创世纪 1").Total >= 2, "Lost variants or incorrect source filter");
    Check(catalog.Search("%", "", 0).Total == 0 && catalog.Search("___", "", 0).Total == 0, "Wildcard escaping");
    var fresh = new Catalog(Directory.CreateDirectory(Path.Combine(temp.FullName, "fresh")).FullName);
    fresh.Initialize();
    Check(fresh.Search("", "", 0).Total == rows.Length, "New install catalog incomplete");
    const CatalogSection dinos = CatalogSection.Creatures;
    var seenCreatures = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    for (int page = 0; page * Catalog.PageSize < creatures.Length; page++)
    {
        var result = catalog.Search(dinos, "", "", page);
        Check(result.Total == creatures.Length && result.Items.All(c => c is ArkCreature), "Mixed catalog sections");
        foreach (var c in result.Items) Check(seenCreatures.Add(c.Path), "Repeated creature page entry");
    }
    Check(seenCreatures.SetEquals(creaturePaths), "Unreachable creature variants");
    Check(catalog.Search(dinos, "霸王龙", "", 0).Items[0].Path == rex.Path, "Base Rex must lead the Chinese results");
    Check(catalog.Search(dinos, "Rex_Character_BP_C", "", 0).Items[0].Path == rex.Path, "Creature class ID lookup");
    Check(catalog.Search(dinos, "暴龙", "常规生物", 0).Items.Any(c => c.Path == rex.Path), "Creature alias");
    Check(catalog.Search(dinos, "泰克霸王龙", "泰克与机械", 0, "孤岛与通用生物").Items[0].ClassName == "BionicRex_Character_BP", "Creature type and origin");
    Check(catalog.Search(dinos, "Rex", "精英生物", 0).Items.Any(c => c.ClassName == "MegaRex_Character_BP"), "Alpha Rex");
    Check(catalog.Search(dinos, stone.Path, "", 0).Total == 0 && catalog.Search(rex.Path, "", 0).Total == 0, "Item/creature separation");
    Check(catalog.Filters(dinos).Categories.Contains("首领") && fresh.Search(dinos, "", "", 0).Total == creatures.Length, "Fresh creature filters");
    var byClass = creatures.ToDictionary(c => c.ClassName);
    void CheckSaddles(string creatureClass, params string[] expected)
    {
        var matches = catalog.SaddlesFor(byClass[creatureClass]);
        Check(matches.Count == expected.Length && matches.Select(s => s.ClassName).ToHashSet().SetEquals(expected),
            $"Incorrect saddles for {creatureClass}: {string.Join(", ", matches.Select(s => s.ClassName))}");
    }
    foreach (var name in new[] { "Rex_Character_BP", "BionicRex_Character_BP", "MegaRex_Character_BP", "Volcano_Rex_Character_BP" })
        CheckSaddles(name, "PrimalItemArmor_RexSaddle", "PrimalItemArmor_RexSaddle_Tek");
    CheckSaddles("Raptor_Character_BP", "PrimalItemArmor_RaptorSaddle");
    CheckSaddles("Deinonychus_Character_BP", "PrimalItemArmor_DeinonychusSaddle");
    CheckSaddles("Gigantoraptor_Character_BP", "PrimalItemArmor_GigantoraptorSaddle");
    CheckSaddles("ValMegaraptor_Character_BP", "PrimalItemArmor_ValMegaraptorSaddle");
    CheckSaddles("Sauropod_Character_BP", "PrimalItemArmor_SauroSaddle", "PrimalItemArmor_SauroSaddle_Platform");
    CheckSaddles("Mosa_Character_BP", "PrimalItemArmor_MosaSaddle", "PrimalItemArmor_MosaSaddle_Platform", "PrimalItemArmor_MosaSaddle_Tek");
    CheckSaddles("ClassicDragon_Crystal_Character_BP", "PrimalItemArmor_ClassicDragon_CrystalSaddle");
    CheckSaddles("Dodo_Character_BP");
    CheckSaddles("DodoRex_Character_BP");
    CheckSaddles("Microraptor_Character_BP");
    CheckSaddles("Salmon_Character_BP");
    using var saddleGroups = JsonDocument.Parse(File.ReadAllText("Data/saddles.json"));
    foreach (var group in saddleGroups.RootElement.EnumerateArray())
    {
        var expected = group.GetProperty("saddles").EnumerateArray().Select(s => s.GetString()!).ToArray();
        foreach (var creature in group.GetProperty("creatures").EnumerateArray())
            CheckSaddles(creature.GetString()!, expected);
    }

    const string dragontopia = "龙之国度（Dragontopia）", galaxyWars = "银河战争（Galaxy Wars）";
    foreach (string species in new[] { "Pyraxus", "Nanuqo", "Khoron", "Qilin", "Silvanor", "Vitryon", "Xeranox", "Zuffin", "Drathorak" })
        Check(fresh.Search(dinos, species, "常规生物", 0, dragontopia).Items.Any(c => c.English == species), "Missing dragon " + species);
    var galaxyItems = fresh.Search("", "", 0, galaxyWars).Items;
    Check(galaxyItems.Select(i => i.English).ToHashSet().SetEquals(new[] {
        "Federation Power Suit Costume", "Federation Power Rifle", "Dropship Deployment Module", "Creature Recall Beacon"
    }), "Galaxy Wars day-one catalog");
    Check(fresh.Search("雷晶龙", "鞍具", 0, dragontopia).Items.Single().Equipment, "Vitryon saddle");

    // Model a v0.6 user who previously imported a blueprint that is now official.
    var beacon = galaxyItems.Single(i => i.English == "Creature Recall Beacon");
    using (var db = new SqliteConnection($"Data Source={Path.Combine(temp.FullName, "fresh", "catalog.db")}"))
    {
        db.Open();
        using var sql = db.CreateCommand();
        sql.CommandText = """
            DELETE FROM term WHERE item_id IN (SELECT id FROM item WHERE source=$galaxy);
            DELETE FROM item WHERE source=$galaxy;
            DELETE FROM creature_term WHERE item_id IN (SELECT id FROM creature WHERE english='Vitryon' AND category='常规生物');
            DELETE FROM creature WHERE english='Vitryon' AND category='常规生物';
            UPDATE item SET source='Dragontopia' WHERE source=$dragons;
            PRAGMA user_version=4;
            """;
        sql.Parameters.AddWithValue("$galaxy", galaxyWars);
        sql.Parameters.AddWithValue("$dragons", dragontopia);
        sql.ExecuteNonQuery();
    }
    var custom = fresh.SaveCustomItem(null, beacon.Path.ToLowerInvariant(), "我的召回台", "", "建筑", "自用", "个人信标", false, false);
    var kitId = fresh.AddToKit("召回套件", custom, new("2", "0", false));
    fresh.ConsoleKey(119);
    fresh.Initialize();
    fresh.Initialize();
    Check(fresh.Search("运输舰", "建筑", 0, galaxyWars).Items.Single().English == "Dropship Deployment Module" &&
        fresh.Search(dinos, "雷晶龙", "常规生物", 0, dragontopia).Total == 1, "Installed v0.6 catalog missed DLC records or search terms");
    Check(fresh.Search("龙爪", "", 0, dragontopia).Items.Any(i => i.English == "Drake Claw") &&
        !fresh.Filters().Sources.Contains("Dragontopia"), "Earlier Dragontopia items were left under the old source");
    Check(fresh.Search("个人信标", "", 0).Items.Single().IsCustom && fresh.Search(beacon.Path, "", 0).Total == 1 &&
        fresh.KitLines(kitId).Single().Item.Name == "我的召回台" && fresh.ConsoleKey() == 119, "DLC upgrade overwrote a personal item, kit or preference");

    // Reproduce the already-installed v0.2 schema and verify upgrading it does not reseed items.
    var v2 = new Catalog(Directory.CreateDirectory(Path.Combine(temp.FullName, "v2")).FullName);
    v2.Initialize();
    using (var db = new SqliteConnection($"Data Source={Path.Combine(temp.FullName, "v2", "catalog.db")}"))
    {
        db.Open();
        using var sql = db.CreateCommand();
        sql.CommandText = "DROP TABLE creature_term; DROP TABLE creature; PRAGMA user_version=2; UPDATE item SET alias='existing' WHERE path=$stone";
        sql.Parameters.AddWithValue("$stone", stone.Path);
        sql.ExecuteNonQuery();
    }
    v2.ConsoleKey(119);
    v2.Initialize();
    v2.Initialize();
    Check(v2.ConsoleKey() == 119 && v2.Search(stone.Path,"",0).Items.Single().Alias == "existing", "v2 item data and preference preservation");
    Check(v2.Search(dinos, "", "", 0).Total == creatures.Length, "v2 creature migration");
    PersonalChecks.Run(Path.Combine(temp.FullName, "personal"), stone, rex);
    Console.WriteLine($"Verified {commands.Count} command definitions, their typed forms, weight toggle, admin/client prefixes, {rows.Length} items, {creatures.Length} creatures, both summon modes and catalog migrations.");
}
finally
{
    SqliteConnection.ClearAllPools();
    temp.Delete(recursive: true);
}
