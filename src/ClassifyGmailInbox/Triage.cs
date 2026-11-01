using Microsoft.Data.Sqlite;

using Terminal.Gui.Input;

sealed class SenderRow
{
	public required string Address { get; init; }
	public string? Decision { get; set; }
	public long Count { get; init; }
	public long PctRead { get; init; }
	public long PctBulk { get; init; }
	public long PctPdf { get; init; }
	public long PctPromotions { get; init; }
	public required string Last { get; init; }
}

sealed class GroupRow
{
	public required string Key { get; init; }
	public required string Domain { get; init; }
	public required string Template { get; init; }
	public string? Decision { get; set; }
	public long Count { get; init; }
	public long Senders { get; init; }
	public long PctRead { get; init; }
	public long PctBulk { get; init; }
	public long PctPdf { get; init; }
	public required string Last { get; init; }
}

static class Triage
{
	/// <summary>Mark whole senders junk / keep / unsure.</summary>
	public static void Senders(string dbPath)
	{
		using var conn = Db.Open(dbPath);
		var rows = Query(conn, """
			SELECT address, decision, count, pct_read, pct_bulk, pct_pdf, pct_promotions, last
			FROM senders ORDER BY count DESC, address
			""", null, r => new SenderRow {
				Address       = r.GetString(0),
				Decision      = r.IsDBNull(1) ? null : r.GetString(1),
				Count         = r.GetInt64(2),
				PctRead       = r.GetInt64(3),
				PctBulk       = r.GetInt64(4),
				PctPdf        = r.GetInt64(5),
				PctPromotions = r.GetInt64(6),
				Last          = r.IsDBNull(7) ? "" : r.GetString(7),
			});
		if (rows.Count == 0) {
			Console.Error.WriteLine($"No messages in {dbPath}; run `fetch` first.");
			return;
		}

		Tui.Run("Senders", rows,
			new() {
				["decision"] = r => r.Decision ?? "",
				["count"]    = r => r.Count,
				["address"]  = r => r.Address,
				["read%"]    = r => r.PctRead,
				["bulk%"]    = r => r.PctBulk,
				["pdf%"]     = r => r.PctPdf,
				["promo%"]   = r => r.PctPromotions,
				["last"]     = r => r.Last,
			},
			[(Key.J, "j", "junk"), (Key.K, "k", "keep"), (Key.U, "u", "unsure")],
			r => r.Decision,
			(r, d) => { Db.SetSenderDecision(conn, r.Address, d); r.Decision = d; },
			r => Query(conn, """
				SELECT substr(internal_date, 1, 10), subject, has_pdf
				FROM messages WHERE from_addr = $p ORDER BY internal_date DESC LIMIT 50
				""", r.Address, x => $"{Str(x, 0)}  {Str(x, 1)}{(x.GetBoolean(2) ? " [pdf]" : "")}"));
	}

	/// <summary>Route whole subject-template groups: every message in the group gets the decision.</summary>
	public static void Groups(string dbPath, int minCount)
	{
		using var conn = Db.Open(dbPath);
		var rows = Query(conn, """
			SELECT group_key, domain, template, decision, count, senders, pct_read, pct_bulk, pct_pdf, last
			FROM groups WHERE count >= $p ORDER BY count DESC, group_key
			""", minCount, r => new GroupRow {
				Key      = r.GetString(0),
				Domain   = Str(r, 1),
				Template = Str(r, 2) is { Length: > 0 } t ? t : "(no subject)",
				Decision = r.IsDBNull(3) ? null : r.GetString(3),
				Count    = r.GetInt64(4),
				Senders  = r.GetInt64(5),
				PctRead  = r.GetInt64(6),
				PctBulk  = r.GetInt64(7),
				PctPdf   = r.GetInt64(8),
				Last     = Str(r, 9),
			});
		if (rows.Count == 0) {
			Console.Error.WriteLine($"No groups with at least {minCount} messages in {dbPath}; run `fetch` first.");
			return;
		}

		Tui.Run("Groups", rows,
			new() {
				["decision"] = r => r.Decision ?? "",
				["count"]    = r => r.Count,
				["snd"]      = r => r.Senders,
				["pdf%"]     = r => r.PctPdf,
				["read%"]    = r => r.PctRead,
				["bulk%"]    = r => r.PctBulk,
				["last"]     = r => r.Last,
				["domain"]   = r => r.Domain,
				["template"] = r => r.Template,
			},
			[(Key.P, "p", "paperless"), (Key.O, "o", "obsidian"), (Key.J, "j", "junk"), (Key.K, "k", "keep")],
			r => r.Decision,
			(r, d) => { Db.SetGroupDecision(conn, r.Key, d); r.Decision = d; },
			r => Query(conn, """
				SELECT substr(internal_date, 1, 10), from_addr, subject, has_pdf
				FROM messages WHERE group_key = $p ORDER BY internal_date DESC LIMIT 200
				""", r.Key, x => $"{Str(x, 0)}  {Str(x, 1),-32}  {Str(x, 2)}{(x.GetBoolean(3) ? " [pdf]" : "")}"));
	}

	static List<T> Query<T>(SqliteConnection conn, string sql, object? param, Func<SqliteDataReader, T> map)
	{
		using var cmd = conn.CreateCommand();
		cmd.CommandText = sql;
		if (param is not null) {
			cmd.Parameters.AddWithValue("$p", param);
		}
		using var r = cmd.ExecuteReader();
		var list = new List<T>();
		while (r.Read()) {
			list.Add(map(r));
		}
		return list;
	}

	static string Str(SqliteDataReader r, int i) => r.IsDBNull(i) ? "" : r.GetString(i);
}
