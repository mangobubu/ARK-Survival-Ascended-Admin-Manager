using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace ArkAdmin.Data;

internal sealed partial class Catalog
{
    public List<Kit> Kits() => ReadRows("SELECT id,name FROM kit ORDER BY name", r => new Kit(r.GetInt64(0), r.GetString(1)));

    public long AddToKit(string name, ArkItem item, ItemOptions options)
    {
        name = Required(name, "物资包名称");
        if (item.MakeCommand(options, "", out string error) == null) throw new ArgumentException(error);
        using var db = Open();
        using var tx = db.BeginTransaction();
        using var kit = Sql(db, tx, "INSERT INTO kit(name) VALUES($name) ON CONFLICT(name) DO UPDATE SET name=kit.name RETURNING id", ("name", name));
        long id = (long)kit.ExecuteScalar()!;
        using var line = Sql(db, tx, "INSERT INTO kit_line(kit_id,item_id,options) SELECT $kit,id,$options FROM item WHERE path=$path",
            ("kit", id), ("options", JsonSerializer.Serialize(options)), ("path", item.Path));
        if (line.ExecuteNonQuery() != 1) throw new InvalidOperationException("此物品已从目录移除。");
        tx.Commit();
        return id;
    }

    public List<KitLine> KitLines(long kitId)
    {
        using var db = Open();
        return ReadLines(db, null, kitId);
    }

    private static List<KitLine> ReadLines(SqliteConnection db, SqliteTransaction? tx, long kitId)
    {
        using var cmd = Sql(db, tx, $"SELECT {ItemProjection},k.id,k.options FROM kit_line k JOIN item ON item.id=k.item_id WHERE kit_id=$kit ORDER BY k.id", ("kit", kitId));
        return Rows(cmd, r => new KitLine(r.GetInt64(10), ReadItem(r), JsonSerializer.Deserialize<ItemOptions>(r.GetString(11))!));
    }

    public void RemoveKitLine(long id) => DeleteRow("DELETE FROM kit_line WHERE id=$id", id);
    public void RemoveKit(long id) => DeleteRow("DELETE FROM kit WHERE id=$id", id);
    public void CloseBatch(long id) => DeleteRow("DELETE FROM kit_batch WHERE id=$id", id);

    public KitBatch? LastBatch(long kitId)
    {
        using var db = Open();
        using var tx = db.BeginTransaction(deferred: true);
        using var cmd = Sql(db, tx, "SELECT id,recipient FROM kit_batch WHERE kit_id=$kit", ("kit", kitId));
        var batch = Rows(cmd, r => (Id: r.GetInt64(0), Recipient: r.GetString(1))).SingleOrDefault();
        if (batch.Id == 0) return null;
        using var steps = Sql(db, tx, "SELECT id,label,command,state FROM kit_step WHERE batch_id=$id ORDER BY id", ("id", batch.Id));
        return new(batch.Id, batch.Recipient, Rows(steps, r => new KitStep(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetString(3))));
    }

    public void StartBatch(long kitId, string recipient, IReadOnlyList<KitLine>? reviewed = null)
    {
        using var db = Open();
        using var tx = db.BeginTransaction();
        var lines = ReadLines(db, tx, kitId);
        if (lines.Count == 0) throw new InvalidOperationException("请先从物品库加入物品。");
        if (reviewed != null && !lines.SequenceEqual(reviewed)) throw new InvalidOperationException("物资包内容已改变，请重新核对清单。");
        using var batch = Sql(db, tx, "INSERT INTO kit_batch(kit_id,recipient) VALUES($kit,$recipient) RETURNING id",
            ("kit", kitId), ("recipient", recipient));
        long id = (long)batch.ExecuteScalar()!;
        foreach (var line in lines)
        {
            var command = line.Item.MakeCommand(line.Options, recipient, out var error);
            if (command == null) throw new ArgumentException(error);
            using var step = Sql(db, tx, "INSERT INTO kit_step(batch_id,label,command) VALUES($id,$label,$command)",
                ("id", id), ("label", line.Display), ("command", command));
            step.ExecuteNonQuery();
        }
        tx.Commit();
    }

    public bool ReserveStep(long step)
    {
        using var db = Open();
        using var cmd = Sql(db, null, """
            UPDATE kit_step AS s SET state='sending' WHERE id=$id AND state='pending' AND NOT EXISTS
            (SELECT 1 FROM kit_step earlier WHERE earlier.batch_id=s.batch_id AND earlier.id<s.id AND earlier.state!='sent')
            """, ("id", step));
        return cmd.ExecuteNonQuery() == 1;
    }

    public void ResolveStep(long step, bool sent)
    {
        using var db = Open();
        using var cmd = Sql(db, null, "UPDATE kit_step SET state=$state WHERE id=$id AND state='sending'", ("id", step), ("state", sent ? "sent" : "pending"));
        if (cmd.ExecuteNonQuery() != 1) throw new InvalidOperationException("发放记录已改变，请重新查看进度。");
    }
}
