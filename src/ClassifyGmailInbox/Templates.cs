using System.Text.RegularExpressions;

using Microsoft.Data.Sqlite;

public static partial class Templates
{
	/// <summary>
	/// Reduces a subject to a template so that automated mail ("Your March 2026 statement is ready",
	/// "Order #A12-554 has shipped") groups together: reply prefixes are stripped, case is folded,
	/// and the parts that vary between otherwise-identical messages become placeholders.
	/// </summary>
	public static string Normalize(string? subject)
	{
		var s = (subject ?? "").Trim();

		// Reply/forward prefixes can stack ("Re: Fwd: RE[2]: ...").
		while (ReplyPrefix().Match(s) is { Success: true } m) {
			s = s[m.Length..];
		}

		s = s.ToLowerInvariant();
		s = Email().Replace(s, "<email>");
		s = Url().Replace(s, "<url>");
		s = Money().Replace(s, "<amt>");
		s = Month().Replace(s, "<month>");
		s = Weekday().Replace(s, "<day>");
		// Any remaining token containing a digit: years, counts, dates, order/tracking IDs.
		s = DigitToken().Replace(s, "#");
		s = Whitespace().Replace(s, " ").Trim();
		return s;
	}

	/// <summary>
	/// The registrable part of a domain, so a sender's mail groups together whichever subdomain
	/// it came from (emailff.att-mail.com and emaildl.att-mail.com are both att-mail.com).
	/// </summary>
	// ponytail: last two labels, wrong for multi-part suffixes (example.co.uk -> co.uk); use a public-suffix list if that matters.
	public static string BaseDomain(string domain)
	{
		var labels = domain.Split('.');
		return labels.Length <= 2 ? domain : string.Join('.', labels[^2..]);
	}

	/// <summary>
	/// What a message groups by: base domain plus subject template. A message with no subject has
	/// nothing to group on, so it groups with its own thread instead of every other blank subject.
	/// </summary>
	public static string GroupKey(string baseDomain, string template, long threadId) =>
		template.Length == 0 ? $"thread:{threadId}" : $"{baseDomain}|{template}";

	/// <summary>Recomputes subject_template, base_domain and group_key for every message.</summary>
	public static int Apply(SqliteConnection conn)
	{
		var rows = new List<(long Id, string? Subject, string Domain, long Thread)>();
		using (var read = conn.CreateCommand()) {
			read.CommandText = "SELECT gm_msgid, subject, from_domain, gm_thrid FROM messages";
			using var r = read.ExecuteReader();
			while (r.Read()) {
				rows.Add((r.GetInt64(0), r.IsDBNull(1) ? null : r.GetString(1), r.GetString(2), r.GetInt64(3)));
			}
		}

		using var tx = conn.BeginTransaction();
		using var cmd = conn.CreateCommand();
		cmd.Transaction = tx;
		cmd.CommandText = "UPDATE messages SET subject_template = $t, base_domain = $b, group_key = $k WHERE gm_msgid = $id";
		var t  = cmd.Parameters.Add(new SqliteParameter { ParameterName = "$t" });
		var b  = cmd.Parameters.Add(new SqliteParameter { ParameterName = "$b" });
		var k  = cmd.Parameters.Add(new SqliteParameter { ParameterName = "$k" });
		var id = cmd.Parameters.Add(new SqliteParameter { ParameterName = "$id" });
		foreach (var row in rows) {
			var template = Normalize(row.Subject);
			var baseDomain = BaseDomain(row.Domain);
			t.Value  = template;
			b.Value  = baseDomain;
			k.Value  = GroupKey(baseDomain, template, row.Thread);
			id.Value = row.Id;
			cmd.ExecuteNonQuery();
		}
		tx.Commit();
		return rows.Count;
	}

	/// <summary>Prints how far grouping collapses the inbox, and the largest groups.</summary>
	public static void Report(SqliteConnection conn, int top)
	{
		long Scalar(string sql)
		{
			using var cmd = conn.CreateCommand();
			cmd.CommandText = sql;
			return (long)cmd.ExecuteScalar()!;
		}

		var messages   = Scalar("SELECT count(*) FROM messages");
		var groups     = Scalar("SELECT count(*) FROM groups");
		var singletons = Scalar("SELECT count(*) FROM groups WHERE count = 1");
		Console.WriteLine($"{messages} messages -> {groups} groups ({singletons} singletons).");

		foreach (var min in new[] { 2, 5, 10, 25 }) {
			var g = Scalar($"SELECT count(*) FROM groups WHERE count >= {min}");
			var m = Scalar($"SELECT coalesce(sum(count), 0) FROM groups WHERE count >= {min}");
			Console.WriteLine($"  groups with >= {min,2} messages: {g,5} groups covering {m,5} messages ({(messages == 0 ? 0 : 100 * m / messages)}%)");
		}

		Console.WriteLine();
		Console.WriteLine($"{"count",5} {"snd",3} {"pdf%",4} {"read%",5} {"bulk%",5}  {"domain",-28} template");
		using var list = conn.CreateCommand();
		list.CommandText = "SELECT count, senders, pct_pdf, pct_read, pct_bulk, domain, CASE template WHEN '' THEN '(no subject)' ELSE template END FROM groups ORDER BY count DESC LIMIT $n";
		list.Parameters.AddWithValue("$n", top);
		using var r = list.ExecuteReader();
		while (r.Read()) {
			var domain = r.GetString(5);
			Console.WriteLine($"{r.GetInt64(0),5} {r.GetInt64(1),3} {r.GetInt64(2),4} {r.GetInt64(3),5} {r.GetInt64(4),5}  {(domain.Length > 28 ? domain[..27] + "…" : domain),-28} {r.GetString(6)}");
		}
	}

	[GeneratedRegex(@"^\s*(re|fw|fwd|aw|sv)\s*(\[\d+\])?\s*:\s*", RegexOptions.IgnoreCase)]
	private static partial Regex ReplyPrefix();

	[GeneratedRegex(@"[\w.+-]+@[\w-]+(\.[\w-]+)+")]
	private static partial Regex Email();

	[GeneratedRegex(@"https?://\S+|www\.\S+")]
	private static partial Regex Url();

	[GeneratedRegex(@"[$€£¥]\s?\d[\d,]*(\.\d+)?|\d[\d,]*(\.\d+)?\s?(usd|eur|gbp)\b")]
	private static partial Regex Money();

	// "may" is also a verb; it's replaced consistently either way, so grouping still holds.
	[GeneratedRegex(@"\b(january|february|march|april|may|june|july|august|september|october|november|december|jan|feb|mar|apr|jun|jul|aug|sept?|oct|nov|dec)\b\.?")]
	private static partial Regex Month();

	[GeneratedRegex(@"\b(monday|tuesday|wednesday|thursday|friday|saturday|sunday|mon|tue|tues|wed|thu|thur|thurs|fri|sat|sun)\b\.?")]
	private static partial Regex Weekday();

	[GeneratedRegex(@"[#\w./:-]*\d[\w./:-]*")]
	private static partial Regex DigitToken();

	[GeneratedRegex(@"\s+")]
	private static partial Regex Whitespace();
}
