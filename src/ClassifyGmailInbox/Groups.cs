using System.Collections.ObjectModel;
using System.Text.RegularExpressions;

using Microsoft.Data.Sqlite;

using Terminal.Gui.App;
using Terminal.Gui.Input;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;

public sealed class GroupRow
{
	/// <summary>group_key in template mode, from_addr in sender mode.</summary>
	public required string Key { get; init; }
	public required string Domain { get; init; }
	/// <summary>The subject template, or the sender address.</summary>
	public required string Name { get; init; }
	public long Count { get; init; }
	public long Senders { get; init; }
	public long PctPdf { get; init; }
	public long PctRead { get; init; }
	public long PctBulk { get; init; }
	public required string Last { get; init; }
}

public static partial class Groups
{
	/// <summary>
	/// Full-screen table of message groups, by subject template or by sender. The pane below lists the
	/// selected group's messages; <c>c</c> copies a Gmail search that pulls them up, <c>m</c> switches mode.
	/// </summary>
	public static void Run(string dbPath, int minCount)
	{
		using var conn = Db.Open(dbPath);

		// Databases fetched before the template columns existed, or migrated since, have them empty.
		if (Scalar(conn, "SELECT count(*) FROM messages WHERE group_key IS NULL") > 0) {
			Templates.Apply(conn);
		}

		var bySender = false;
		var rows = Load(conn, bySender, minCount);
		if (rows.Count == 0) {
			Console.Error.WriteLine($"No groups with at least {minCount} messages in {dbPath}; run `fetch` first.");
			return;
		}

		using IApplication app = Application.Create().Init();

		var window = new Window();
		var table = new TableView {
			X = 0, Y = 0, Width = Dim.Fill(), Height = Dim.Percent(60),
			FullRowSelect = true,
			MultiSelect   = false,
		};
		var pane = new ListView {
			X = 0, Y = Pos.Bottom(table), Width = Dim.Fill(), Height = Dim.Fill(1),
			CanFocus = false,
		};
		const string shortcuts = "c copy Gmail search   m switch template/sender   Esc quit";
		var help = new Label {
			X = 0, Y = Pos.AnchorEnd(1), Width = Dim.Fill(),
			Text = shortcuts,
		};
		object? restoreHelp = null;

		GroupRow? Selected() => table.Value is { } sel && sel.SelectedCell.Y < rows.Count ? rows[sel.SelectedCell.Y] : null;

		void ShowDetail()
		{
			if (Selected() is { } row) {
				pane.SetSource(new ObservableCollection<string>(Detail(conn, bySender, row)));
			}
		}

		void Show()
		{
			window.Title = $"{(bySender ? "Senders" : "Templates")}: {rows.Count} groups with >= {minCount} messages";
			table.Table = new EnumerableTableSource<GroupRow>(rows, new() {
				["count"]                            = r => r.Count,
				["snd"]                              = r => r.Senders,
				["pdf%"]                             = r => r.PctPdf,
				["read%"]                            = r => r.PctRead,
				["bulk%"]                            = r => r.PctBulk,
				["last"]                             = r => r.Last,
				["domain"]                           = r => r.Domain,
				[bySender ? "sender" : "template"]   = r => r.Name,
			});
			table.MoveCursorToStartOfTable(false, null);
			table.Update();
			ShowDetail();
		}

		table.ValueChanged += (_, _) => ShowDetail();

		table.KeyDown += (_, key) => {
			if (key == Key.C) {
				if (Selected() is { } row) {
					var query = GmailQuery(conn, bySender, row);
					help.Text = app.Clipboard?.TrySetClipboardData(query) == true
						? $"Copied: {query}"
						: $"Clipboard unavailable: {query}";

					// Restart the countdown on each copy, so an earlier timer can't cut a newer message short.
					if (restoreHelp is not null) {
						app.RemoveTimeout(restoreHelp);
					}
					restoreHelp = app.AddTimeout(TimeSpan.FromSeconds(2), () => {
						help.Text   = shortcuts;
						restoreHelp = null;
						return false;  // one-shot
					});
				}
			} else if (key == Key.M) {
				bySender = !bySender;
				rows = Load(conn, bySender, minCount);
				Show();
			} else {
				return;
			}
			key.Handled = true;
		};

		window.Add(table, pane, help);
		Show();
		app.Run(window);
	}

	static List<GroupRow> Load(SqliteConnection conn, bool bySender, int minCount) => Query(conn,
		bySender
			? "SELECT address, domain, address, count, 1, pct_pdf, pct_read, pct_bulk, last FROM senders WHERE count >= $p ORDER BY count DESC, address"
			: "SELECT group_key, domain, template, count, senders, pct_pdf, pct_read, pct_bulk, last FROM groups WHERE count >= $p ORDER BY count DESC, group_key",
		minCount,
		r => new GroupRow {
			Key     = r.GetString(0),
			Domain  = Str(r, 1),
			Name    = Str(r, 2) is { Length: > 0 } n ? n : "(no subject)",
			Count   = r.GetInt64(3),
			Senders = r.GetInt64(4),
			PctPdf  = r.GetInt64(5),
			PctRead = r.GetInt64(6),
			PctBulk = r.GetInt64(7),
			Last    = Str(r, 8),
		});

	static List<string> Detail(SqliteConnection conn, bool bySender, GroupRow row) => Query(conn, $"""
		SELECT substr(internal_date, 1, 10), from_addr, subject, has_pdf
		FROM messages WHERE {(bySender ? "from_addr" : "group_key")} = $p ORDER BY internal_date DESC LIMIT 200
		""", row.Key, x => $"{Str(x, 0)}  {Str(x, 1),-32}  {Str(x, 2)}{(x.GetBoolean(3) ? " [pdf]" : "")}");

	/// <summary>
	/// A Gmail search for the row's messages. A template can't be searched directly, so a template
	/// group becomes its senders plus the literal runs of the template as subject phrases; that can
	/// also match other subjects from those senders that share the phrases. A group with no subject
	/// is one thread, searched by Message-ID.
	/// </summary>
	public static string GmailQuery(SqliteConnection conn, bool bySender, GroupRow row)
	{
		if (bySender) {
			return $"in:inbox from:{row.Key}";
		}

		var template = Query(conn, "SELECT subject_template FROM messages WHERE group_key = $p LIMIT 1", row.Key, r => Str(r, 0)).FirstOrDefault() ?? "";
		if (template.Length == 0) {
			var ids = Query(conn, "SELECT message_id FROM messages WHERE group_key = $p AND message_id IS NOT NULL", row.Key, r => r.GetString(0));
			return $"in:inbox ({string.Join(" OR ", ids.Select(id => $"rfc822msgid:{id}"))})";
		}

		var senders = Query(conn, "SELECT DISTINCT from_addr FROM messages WHERE group_key = $p ORDER BY 1", row.Key, r => r.GetString(0));
		var phrases = Placeholder().Split(template)
			.Select(p => p.Replace("\"", "").Trim())
			.Where(p => p.Any(char.IsLetterOrDigit))  // "case # [ # ]" leaves bare brackets
			.Select(p => $"\"{p}\"")
			.ToList();

		var query = $"in:inbox from:({string.Join(" OR ", senders)})";
		return phrases.Count == 0 ? query : $"{query} subject:({string.Join(" ", phrases)})";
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

	static long Scalar(SqliteConnection conn, string sql)
	{
		using var cmd = conn.CreateCommand();
		cmd.CommandText = sql;
		return (long)cmd.ExecuteScalar()!;
	}

	static string Str(SqliteDataReader r, int i) => r.IsDBNull(i) ? "" : r.GetString(i);

	// The placeholders Templates.Normalize substitutes for the parts that vary between messages.
	[GeneratedRegex(@"<(email|url|amt|month|day)>|#")]
	private static partial Regex Placeholder();
}
