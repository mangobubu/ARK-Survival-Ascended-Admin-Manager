using Microsoft.Data.Sqlite;
using System.Text.Json;

namespace ArkAdmin.Data;

internal sealed partial class Catalog
{
    public const int PageSize = 48;
    private readonly string _connectionString;
    public Catalog(string directory)
    {
        Directory.CreateDirectory(directory);
        _connectionString = new SqliteConnectionStringBuilder { DataSource = System.IO.Path.Combine(directory, "catalog.db"), ForeignKeys = true }.ToString();
    }

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(_connectionString);
        connection.Open();
        return connection;
    }

    public void Initialize()
    {
        using var db = Open();
        using var transaction = db.BeginTransaction();
        using var cmd = db.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = "PRAGMA user_version";
        long version = (long)cmd.ExecuteScalar()!;
        if (version < 2) MigrateItems(db, transaction, version);
        if (version < 3)
        {
            cmd.CommandText = """
                CREATE TABLE creature(id INTEGER PRIMARY KEY, icon TEXT NOT NULL, name TEXT NOT NULL, english TEXT NOT NULL,
                    category TEXT NOT NULL, alias TEXT NOT NULL, path TEXT NOT NULL UNIQUE, source TEXT NOT NULL);
                CREATE INDEX creature_category ON creature(category,id);
                CREATE INDEX creature_source ON creature(source,id);
                CREATE TABLE creature_term(value TEXT COLLATE NOCASE NOT NULL, item_id INTEGER NOT NULL REFERENCES creature(id),
                    PRIMARY KEY(value,item_id)) WITHOUT ROWID;
                """;
            cmd.ExecuteNonQuery();
            Seed(db, transaction, CatalogSection.Creatures, ReadData<ArkCreature>("creatures"), false);
            cmd.CommandText = "PRAGMA user_version = 3";
            cmd.ExecuteNonQuery();
        }
        if (version < 4) CreatePersonalTables(cmd);
        if (version < 5)
        {
            // Earlier migrations already seed the current JSON when they create a catalog.
            if (version >= 2)
            {
                cmd.CommandText = "SELECT item.path FROM custom_item JOIN item ON item.id=custom_item.item_id";
                var customPaths = Rows(cmd, r => r.GetString(0)).ToHashSet(StringComparer.OrdinalIgnoreCase);
                var items = ReadData<ArkItem>("items").Where(i => IsDecemberDlc(i) && !customPaths.Contains(i.Path));
                Seed(db, transaction, CatalogSection.Items, items, true);
            }
            if (version >= 3)
                Seed(db, transaction, CatalogSection.Creatures, ReadData<ArkCreature>("creatures").Where(IsDecemberDlc), true);
            cmd.CommandText = "PRAGMA user_version = 5";
            cmd.ExecuteNonQuery();
        }
        transaction.Commit();
        _saddlesByCreature = BuildSaddleIndex();
    }

    private static bool IsDecemberDlc(CatalogEntry entry) =>
        entry.Path.StartsWith("/Game/Dragontopia/", StringComparison.OrdinalIgnoreCase) ||
        entry.Path.StartsWith("/Game/GalaxyWars/", StringComparison.OrdinalIgnoreCase);

    private static void MigrateItems(SqliteConnection db, SqliteTransaction transaction, long version)
    {
        using var cmd = db.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = version == 0 ? """
            CREATE TABLE item(id INTEGER PRIMARY KEY, icon TEXT NOT NULL, name TEXT NOT NULL, english TEXT NOT NULL,
                category TEXT NOT NULL, alias TEXT NOT NULL, path TEXT NOT NULL UNIQUE, equipment INTEGER NOT NULL,
                can_blueprint INTEGER NOT NULL, source TEXT NOT NULL);
            CREATE INDEX item_category ON item(category,id);
            CREATE TABLE term(value TEXT COLLATE NOCASE NOT NULL, item_id INTEGER NOT NULL REFERENCES item(id),
                PRIMARY KEY(value,item_id)) WITHOUT ROWID;
            CREATE TABLE preference(key TEXT PRIMARY KEY, value INTEGER NOT NULL);
            """ : """
            ALTER TABLE item ADD COLUMN can_blueprint INTEGER NOT NULL DEFAULT 0;
            ALTER TABLE item ADD COLUMN source TEXT NOT NULL DEFAULT '原版';
            UPDATE item SET can_blueprint=equipment;
            """;
        cmd.ExecuteNonQuery();
        cmd.CommandText = "CREATE INDEX item_source ON item(source,id); CREATE INDEX term_item ON term(item_id)";
        cmd.ExecuteNonQuery();
        Seed(db, transaction, CatalogSection.Items, ReadData<ArkItem>("items"), version == 1);
    }

    private static T[] ReadData<T>(string resourceName)
    {
        using var stream = typeof(Catalog).Assembly.GetManifestResourceStream($"ArkAdmin.Data.{resourceName}.json")
            ?? throw new InvalidDataException($"缺少目录资源 {resourceName}");
        return JsonSerializer.Deserialize<T[]>(stream, new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
            ?? throw new InvalidDataException($"目录资源无效 {resourceName}");
    }

    private static void Seed(SqliteConnection db, SqliteTransaction transaction, CatalogSection section,
        IEnumerable<CatalogEntry> entries, bool replaceTerms)
    {
        var (table, termTable) = Tables(section);
        bool items = section == CatalogSection.Items;
        using var cmd = db.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = $"""
            INSERT INTO {table}(icon,name,english,category,alias,path,source{(items ? ",equipment,can_blueprint" : "")})
            VALUES ($icon,$name,$english,$category,$alias,$path,$source{(items ? ",$equipment,$blueprint" : "")})
            ON CONFLICT(path) DO UPDATE SET icon=excluded.icon,name=excluded.name,english=excluded.english,
                category=excluded.category,alias=excluded.alias,source=excluded.source
                {(items ? ",equipment=excluded.equipment,can_blueprint=excluded.can_blueprint" : "")}
            RETURNING id
            """;
        foreach (string field in new[] { "$icon", "$name", "$english", "$category", "$alias", "$path", "$source" })
            cmd.Parameters.Add(field, SqliteType.Text);
        if (items)
        {
            cmd.Parameters.Add("$equipment", SqliteType.Integer);
            cmd.Parameters.Add("$blueprint", SqliteType.Integer);
        }
        using var clearTerms = db.CreateCommand();
        clearTerms.Transaction = transaction;
        clearTerms.CommandText = $"DELETE FROM {termTable} WHERE item_id=$id";
        var oldItemId = clearTerms.Parameters.Add("$id", SqliteType.Integer);
        using var insertTerm = db.CreateCommand();
        insertTerm.Transaction = transaction;
        insertTerm.CommandText = $"INSERT OR IGNORE INTO {termTable}(value,item_id) VALUES ($term,$id)";
        var value = insertTerm.Parameters.Add("$term", SqliteType.Text);
        var itemId = insertTerm.Parameters.Add("$id", SqliteType.Integer);
        foreach (var entry in entries)
        {
            cmd.Parameters["$icon"].Value = entry.Icon;
            cmd.Parameters["$name"].Value = entry.Name;
            cmd.Parameters["$english"].Value = entry.English;
            cmd.Parameters["$category"].Value = entry.Category;
            cmd.Parameters["$alias"].Value = entry.Alias;
            cmd.Parameters["$path"].Value = entry.Path;
            cmd.Parameters["$source"].Value = entry.Source;
            if (entry is ArkItem item)
            {
                cmd.Parameters["$equipment"].Value = item.Equipment;
                cmd.Parameters["$blueprint"].Value = item.CanBlueprint;
            }
            long id = (long)cmd.ExecuteScalar()!;
            if (replaceTerms)
            {
                oldItemId.Value = id;
                clearTerms.ExecuteNonQuery();
            }
            itemId.Value = id;
            foreach (var term in SearchTerms(entry))
            {
                value.Value = term;
                insertTerm.ExecuteNonQuery();
            }
        }
    }

    private static (string Table, string TermTable) Tables(CatalogSection section) =>
        section == CatalogSection.Creatures ? ("creature", "creature_term") : ("item", "term");

    private static HashSet<string> SearchTerms(CatalogEntry item)
    {
        var terms = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { item.Path, item.ClassName + "_C" };
        foreach (var name in new[] { item.Name, item.English, item.ClassName }.Concat(item.Alias.Split('|', StringSplitOptions.RemoveEmptyEntries)))
        {
            terms.Add(name);
            foreach (var word in name.Split([' ', '_', '-'], StringSplitOptions.RemoveEmptyEntries)) terms.Add(word);
            for (int i = 1; i < name.Length; i++)
            {
                // Chinese has no spaces; indexing suffixes keeps infix searches on the same B-tree.
                if (name[i] is >= '\u3400' and <= '\u9fff' || char.IsUpper(name[i]) && char.IsLower(name[i - 1]))
                    terms.Add(name[i..]);
            }
        }
        terms.Remove("");
        return terms;
    }

    public (List<string> Categories, List<string> Sources) Filters(CatalogSection section = CatalogSection.Items)
    {
        using var db = Open();
        List<string> List(string sql)
        {
            using var cmd = db.CreateCommand();
            cmd.CommandText = sql;
            using var reader = cmd.ExecuteReader();
            var values = new List<string>();
            while (reader.Read()) values.Add(reader.GetString(0));
            return values;
        }
        var (table, _) = Tables(section);
        return (List($"SELECT category FROM {table} GROUP BY category ORDER BY min(id)"),
            List($"SELECT source FROM {table} GROUP BY source ORDER BY source LIKE '模组 · %', min(id)"));
    }

    public (List<ArkItem> Items, int Total) Search(string query, string category, int page, string source = "")
        => Query(CatalogSection.Items, query, category, page, source, ReadItem);

    private static ArkItem ReadItem(SqliteDataReader r) =>
        new(r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetString(5),
            r.GetBoolean(7), r.GetBoolean(8), r.GetString(6)) { IsCustom = r.GetBoolean(9) };

    public (IReadOnlyList<CatalogEntry> Items, int Total) Search(CatalogSection section, string query, string category, int page, string source = "")
    {
        if (section == CatalogSection.Items) return Search(query, category, page, source);
        return Query(section, query, category, page, source, r =>
            new ArkCreature(r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetString(5), r.GetString(6)));
    }

    private (List<T> Items, int Total) Query<T>(CatalogSection section, string query, string category, int page, string source,
        Func<SqliteDataReader, T> read)
    {
        var (table, termTable) = Tables(section);
        using var db = Open();
        using var cmd = db.CreateCommand();
        var filters = new List<string>();
        if (query.Length > 0)
        {
            filters.Add($@"id IN (SELECT item_id FROM {termTable} WHERE value LIKE $term ESCAPE '\')");
            var literal = query.Replace(@"\", @"\\").Replace("%", @"\%").Replace("_", @"\_");
            cmd.Parameters.AddWithValue("$term", literal + "%");
        }
        if (category.Length > 0)
        {
            filters.Add("category = $category");
            cmd.Parameters.AddWithValue("$category", category);
        }
        if (source.Length > 0)
        {
            filters.Add("source = $source");
            cmd.Parameters.AddWithValue("$source", source);
        }
        var where = filters.Count == 0 ? "" : " WHERE " + string.Join(" AND ", filters);
        cmd.CommandText = $"SELECT count(*) FROM {table}" + where;
        var total = Convert.ToInt32(cmd.ExecuteScalar());
        var order = "id";
        if (query.Length > 0)
        {
            order = """
                CASE WHEN name=$exact COLLATE NOCASE OR english=$exact COLLATE NOCASE OR path=$exact COLLATE NOCASE
                    OR substr(path,instr(path,'.')+1)=$exact COLLATE NOCASE
                    OR (substr(path,instr(path,'.')+1) || '_C')=$exact COLLATE NOCASE THEN 0 ELSE 1 END, id
                """;
            cmd.Parameters.AddWithValue("$exact", query);
        }
        string itemColumns = section == CatalogSection.Items ? ",equipment,can_blueprint,EXISTS(SELECT 1 FROM custom_item c WHERE c.item_id=item.id)" : "";
        cmd.CommandText = $"SELECT icon,name,english,category,alias,path,source{itemColumns} FROM {table}" + where +
            " ORDER BY " + order + " LIMIT $limit OFFSET $offset";
        cmd.Parameters.AddWithValue("$limit", PageSize);
        cmd.Parameters.AddWithValue("$offset", (long)page * PageSize);
        using var reader = cmd.ExecuteReader();
        var items = new List<T>();
        while (reader.Read()) items.Add(read(reader));
        return (items, total);
    }

    public int ConsoleKey(int? newKey = null)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        if (newKey.HasValue)
        {
            cmd.CommandText = "INSERT INTO preference VALUES ('console_key',$key) ON CONFLICT(key) DO UPDATE SET value=excluded.value";
            cmd.Parameters.AddWithValue("$key", newKey.Value);
            cmd.ExecuteNonQuery();
            return newKey.Value;
        }
        cmd.CommandText = "SELECT value FROM preference WHERE key='console_key'";
        return cmd.ExecuteScalar() is long key and > 0 and < 255 ? (int)key : 0xC0;
    }
}
