using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace ArkAdmin.Data;

internal sealed partial class Catalog
{
    private const string ItemProjection = """
        item.icon,item.name,item.english,item.category,item.alias,item.path,item.source,item.equipment,item.can_blueprint,
        EXISTS(SELECT 1 FROM custom_item c WHERE c.item_id=item.id)
        """;

    private static void CreatePersonalTables(SqliteCommand cmd)
    {
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS custom_item(item_id INTEGER PRIMARY KEY REFERENCES item(id) ON DELETE CASCADE);
            CREATE TABLE IF NOT EXISTS saved_action(id INTEGER PRIMARY KEY AUTOINCREMENT, name TEXT NOT NULL, payload TEXT NOT NULL, recent INTEGER NOT NULL);
            CREATE UNIQUE INDEX IF NOT EXISTS recent_payload ON saved_action(payload) WHERE recent=1;
            CREATE TABLE IF NOT EXISTS kit(id INTEGER PRIMARY KEY AUTOINCREMENT, name TEXT NOT NULL UNIQUE COLLATE NOCASE);
            CREATE TABLE IF NOT EXISTS kit_line(id INTEGER PRIMARY KEY AUTOINCREMENT, kit_id INTEGER NOT NULL REFERENCES kit(id) ON DELETE CASCADE,
                item_id INTEGER NOT NULL REFERENCES item(id), options TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS kit_batch(id INTEGER PRIMARY KEY AUTOINCREMENT, kit_id INTEGER NOT NULL UNIQUE REFERENCES kit(id) ON DELETE CASCADE, recipient TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS kit_step(id INTEGER PRIMARY KEY AUTOINCREMENT, batch_id INTEGER NOT NULL REFERENCES kit_batch(id) ON DELETE CASCADE,
                label TEXT NOT NULL, command TEXT NOT NULL, state TEXT NOT NULL DEFAULT 'pending' CHECK(state IN ('pending','sending','sent')));
            CREATE TABLE IF NOT EXISTS waypoint(id INTEGER PRIMARY KEY AUTOINCREMENT, server TEXT NOT NULL COLLATE NOCASE, map TEXT NOT NULL COLLATE NOCASE,
                name TEXT NOT NULL COLLATE NOCASE, coordinates TEXT NOT NULL, UNIQUE(server,map,name));
            PRAGMA user_version=4;
            """;
        cmd.ExecuteNonQuery();
    }

    private static SqliteCommand Sql(SqliteConnection db, SqliteTransaction? tx, string text, params (string Name, object Value)[] args)
    {
        var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = text;
        foreach (var (name, value) in args) cmd.Parameters.AddWithValue("$" + name, value);
        return cmd;
    }

    private List<T> ReadRows<T>(string sql, Func<SqliteDataReader, T> read, params (string, object)[] args)
    {
        using var db = Open();
        using var cmd = Sql(db, null, sql, args);
        return Rows(cmd, read);
    }

    private static List<T> Rows<T>(SqliteCommand cmd, Func<SqliteDataReader, T> read)
    {
        using var reader = cmd.ExecuteReader();
        var result = new List<T>();
        while (reader.Read()) result.Add(read(reader));
        return result;
    }

    private void DeleteRow(string sql, long id)
    {
        using var db = Open();
        using var cmd = Sql(db, null, sql, ("id", id));
        cmd.ExecuteNonQuery();
    }

    private static string Required(string text, string label) => string.IsNullOrWhiteSpace(text)
        ? throw new ArgumentException($"请填写{label}。") : text.Trim();

    public List<SavedEntry> Saved(bool recent) => ReadRows(
        "SELECT id,name,payload FROM saved_action WHERE recent=$recent ORDER BY id DESC",
        r => new SavedEntry(r.GetInt64(0), r.GetString(1), JsonSerializer.Deserialize<ActionSpec>(r.GetString(2))!), ("recent", recent));

    public void SaveAction(string name, ActionSpec spec, bool recent = false)
    {
        using var db = Open();
        using var tx = db.BeginTransaction();
        var payload = JsonSerializer.Serialize(spec);
        if (recent)
        {
            using var remove = Sql(db, tx, "DELETE FROM saved_action WHERE recent=1 AND payload=$payload", ("payload", payload));
            remove.ExecuteNonQuery();
        }
        using var insert = Sql(db, tx, "INSERT INTO saved_action(name,payload,recent) VALUES($name,$payload,$recent)",
            ("name", Required(name, "收藏名称")), ("payload", payload), ("recent", recent));
        insert.ExecuteNonQuery();
        if (recent)
        {
            using var trim = Sql(db, tx, "DELETE FROM saved_action WHERE recent=1 AND id NOT IN (SELECT id FROM saved_action WHERE recent=1 ORDER BY id DESC LIMIT 30)");
            trim.ExecuteNonQuery();
        }
        tx.Commit();
    }

    public void RemoveSaved(long id) => DeleteRow("DELETE FROM saved_action WHERE id=$id", id);

    public ArkItem SaveCustomItem(string? existingPath, string rawPath, string name, string english, string category,
        string mod, string alias, bool equipment, bool blueprint)
    {
        name = Required(name, "中文名");
        category = Required(category, "分类");
        string path = NormalizeItemPath(rawPath);
        if (existingPath != null && !path.Equals(existingPath, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("编辑原条目时请保留原蓝图路径。");
        string source = "模组 · " + (string.IsNullOrWhiteSpace(mod) ? "自定义" : mod.Trim());
        string icon = category switch
        {
            "建筑" => "category-structure", "外观" => "category-skin", "消耗品" or "饲料" => "category-consumable",
            "资源" or "弹药" => "category-resource", "种子" => "category-seed", "袖珍生物" => "category-chibi", _ => "category-gear"
        };
        using var db = Open();
        using var tx = db.BeginTransaction();
        using var find = Sql(db, tx, "SELECT id,path FROM item WHERE path=$path COLLATE NOCASE", ("path", path));
        var found = Rows(find, r => (Id: r.GetInt64(0), Path: r.GetString(1))).SingleOrDefault();
        if (existingPath == null && found.Path != null) throw new ArgumentException("该蓝图已在物品库中。请打开已有条目。");
        if (existingPath != null)
        {
            using var owned = Sql(db, tx, "SELECT 1 FROM custom_item WHERE item_id=$id", ("id", found.Id));
            if (owned.ExecuteScalar() == null) throw new ArgumentException("未找到要编辑的自定义条目。");
            path = found.Path!;
        }
        var item = new ArkItem(icon, name, english.Trim(), category, alias.Trim(), path, equipment, blueprint, source) { IsCustom = true };
        Seed(db, tx, CatalogSection.Items, [item], existingPath != null);
        using var mark = Sql(db, tx, "INSERT OR IGNORE INTO custom_item SELECT id FROM item WHERE path=$path", ("path", path));
        mark.ExecuteNonQuery();
        tx.Commit();
        _saddlesByCreature = BuildSaddleIndex();
        return item;
    }

    private static string NormalizeItemPath(string raw)
    {
        var value = raw.Trim();
        if (value.Length >= 2 && value[0] == '"' && value[^1] == '"') value = value[1..^1];
        foreach (string prefix in new[] { "BlueprintGeneratedClass'", "/Script/Engine.BlueprintGeneratedClass'", "/Script/Engine.Blueprint'" })
        {
            if (!value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) || !value.EndsWith('\'')) continue;
            value = value[prefix.Length..^1];
            break;
        }
        var parameter = new CommandParameter("path", "物品蓝图", ArgumentKind.Blueprint);
        if (!parameter.TryFormat(value, out string quoted, out string error)) throw new ArgumentException(error);
        var path = quoted[11..^2];
        string leaf = path[(path.LastIndexOf('/') + 1)..];
        var names = leaf.Split('.');
        if (names.Length != 2 || !Regex.IsMatch(path, @"^/(?:[\w-]+/)+[\w-]+\.[\w-]+$"))
            throw new ArgumentException("蓝图需要指向具体物品，例如 /MyMod/Items/Tool.Tool。");
        return names[1].Equals(names[0] + "_C", StringComparison.OrdinalIgnoreCase) ? path[..^2] : path;
    }

    public List<Waypoint> Waypoints() => ReadRows("SELECT id,server,map,name,coordinates FROM waypoint ORDER BY server,map,name",
        r => new Waypoint(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetString(3), WorldPosition.Parse(r.GetString(4))));

    public long SaveWaypoint(long? id, string server, string map, string name, string coordinates)
    {
        var position = WorldPosition.Parse(coordinates);
        using var db = Open();
        using var cmd = Sql(db, null, id.HasValue
            ? "UPDATE waypoint SET server=$server,map=$map,name=$name,coordinates=$pos WHERE id=$id RETURNING id"
            : "INSERT INTO waypoint(server,map,name,coordinates) VALUES($server,$map,$name,$pos) RETURNING id",
            ("server", Required(server, "服务器或单人存档名")), ("map", Required(map, "地图")), ("name", Required(name, "地点名")), ("pos", position.Coordinates));
        if (id.HasValue) cmd.Parameters.AddWithValue("$id", id.Value);
        try { return cmd.ExecuteScalar() as long? ?? throw new InvalidOperationException("地点已被移除。"); }
        catch (SqliteException ex) when (ex.SqliteExtendedErrorCode == 2067) { throw new ArgumentException("此服务器的这张地图已有同名地点。"); }
    }

    public void RemoveWaypoint(long id) => DeleteRow("DELETE FROM waypoint WHERE id=$id", id);
}
