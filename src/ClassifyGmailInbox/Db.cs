using Microsoft.Data.Sqlite;

static class Db
{
	/// <summary>Opens (creating if needed) the database and ensures the schema exists.</summary>
	public static SqliteConnection Open(string path)
	{
		var conn = new SqliteConnection($"Data Source={path}");
		conn.Open();
		Exec(conn, Tables);

		// CREATE TABLE IF NOT EXISTS won't add columns introduced after a database was created,
		// and the views reference them.
		foreach (var column in new[] { "subject_template", "base_domain", "group_key" }) {
			using var cmd = conn.CreateCommand();
			cmd.CommandText = "SELECT count(*) FROM pragma_table_info('messages') WHERE name = $c";
			cmd.Parameters.AddWithValue("$c", column);
			if ((long)cmd.ExecuteScalar()! == 0) {
				Exec(conn, $"ALTER TABLE messages ADD COLUMN {column} TEXT");
			}
		}

		Exec(conn, Views);
		return conn;
	}

	public static void Exec(SqliteConnection conn, string sql, SqliteTransaction? tx = null)
	{
		using var cmd = conn.CreateCommand();
		cmd.Transaction = tx;
		cmd.CommandText = sql;
		cmd.ExecuteNonQuery();
	}

	public static void SetSenderDecision(SqliteConnection conn, string address, string? decision)
	{
		using var cmd = conn.CreateCommand();
		cmd.CommandText = decision is null
			? "DELETE FROM sender_decisions WHERE address = $a"
			: """
			  INSERT INTO sender_decisions (address, decision) VALUES ($a, $d)
			  ON CONFLICT (address) DO UPDATE SET decision = excluded.decision
			  """;
		cmd.Parameters.AddWithValue("$a", address);
		if (decision is not null) {
			cmd.Parameters.AddWithValue("$d", decision);
		}
		cmd.ExecuteNonQuery();
	}

	/// <summary>Sets (or with null, clears) the route of every message in a group.</summary>
	public static void SetGroupDecision(SqliteConnection conn, string groupKey, string? route)
	{
		using var cmd = conn.CreateCommand();
		// "WHERE true" disambiguates ON CONFLICT from a join clause in INSERT ... SELECT (SQLite parser quirk).
		cmd.CommandText = route is null
			? "DELETE FROM message_decisions WHERE gm_msgid IN (SELECT gm_msgid FROM messages WHERE group_key = $k)"
			: """
			  INSERT INTO message_decisions (gm_msgid, route, source, decided_at)
			  SELECT gm_msgid, $r, 'group', strftime('%Y-%m-%dT%H:%M:%SZ', 'now') FROM messages WHERE group_key = $k AND true
			  ON CONFLICT (gm_msgid) DO UPDATE SET route = excluded.route, source = excluded.source, decided_at = excluded.decided_at
			  """;
		cmd.Parameters.AddWithValue("$k", groupKey);
		if (route is not null) {
			cmd.Parameters.AddWithValue("$r", route);
		}
		cmd.ExecuteNonQuery();
	}

	// messages is rebuilt wholesale by `fetch`. The decision tables are never dropped, so verdicts
	// survive a refetch; message_decisions is keyed on X-GM-MSGID, which Gmail keeps stable.
	const string Tables = """
		PRAGMA journal_mode = WAL;

		CREATE TABLE IF NOT EXISTS messages (
			gm_msgid         INTEGER PRIMARY KEY,  -- X-GM-MSGID: stable across folders and time, unlike UIDs
			gm_thrid         INTEGER NOT NULL,
			uid              INTEGER NOT NULL,     -- INBOX UID, valid while uidvalidity holds
			uidvalidity      INTEGER NOT NULL,
			message_id       TEXT,
			from_addr        TEXT NOT NULL,        -- lowercased
			from_name        TEXT,
			from_domain      TEXT NOT NULL,
			reply_to         TEXT,
			to_addrs         TEXT,
			subject          TEXT,
			date             TEXT,                 -- Date header, ISO-8601 UTC
			internal_date    TEXT,                 -- Gmail received time, ISO-8601 UTC
			size             INTEGER NOT NULL,
			is_read          INTEGER NOT NULL,
			starred          INTEGER NOT NULL,
			important        INTEGER NOT NULL,
			category         TEXT NOT NULL,        -- primary / promotions / social / updates / forums
			labels           TEXT NOT NULL,        -- JSON array of X-GM-LABELS
			list_unsubscribe TEXT,
			list_id          TEXT,
			precedence       TEXT,
			is_bulk          INTEGER NOT NULL,
			has_pdf          INTEGER NOT NULL,
			attachments      TEXT NOT NULL,        -- JSON array of {name, type}
			raw_headers      TEXT NOT NULL,
			subject_template TEXT,                 -- the rest are derived by Templates.Apply
			base_domain      TEXT,
			group_key        TEXT
		);
		CREATE INDEX IF NOT EXISTS messages_from ON messages (from_addr);

		CREATE TABLE IF NOT EXISTS sender_decisions (
			address  TEXT PRIMARY KEY,
			decision TEXT NOT NULL CHECK (decision IN ('junk', 'keep', 'unsure')),
			note     TEXT
		);

		CREATE TABLE IF NOT EXISTS message_decisions (
			gm_msgid   INTEGER PRIMARY KEY,
			route      TEXT NOT NULL CHECK (route IN ('paperless', 'obsidian', 'junk', 'keep')),
			source     TEXT NOT NULL,              -- how it was decided: 'group', later the LLM passes
			decided_at TEXT NOT NULL
		);
		""";

	// Recreated on every open so edits to them apply to existing databases.
	const string Views = """
		CREATE INDEX IF NOT EXISTS messages_group ON messages (group_key);

		DROP VIEW IF EXISTS senders;
		CREATE VIEW senders AS
		SELECT
			m.from_addr                                     AS address,
			m.from_domain                                   AS domain,
			d.decision                                      AS decision,
			count(*)                                        AS count,
			sum(m.size) / 1024                              AS size_kb,
			substr(min(m.internal_date), 1, 10)             AS first,
			substr(max(m.internal_date), 1, 10)             AS last,
			cast(round(100.0 * avg(m.is_read)) AS INTEGER)  AS pct_read,
			cast(round(100.0 * avg(m.is_bulk)) AS INTEGER)  AS pct_bulk,
			cast(round(100.0 * avg(m.has_pdf)) AS INTEGER)  AS pct_pdf,
			cast(round(100.0 * avg(m.category = 'promotions')) AS INTEGER) AS pct_promotions,
			cast(round(100.0 * avg(m.category = 'social'))     AS INTEGER) AS pct_social,
			cast(round(100.0 * avg(m.category = 'updates'))    AS INTEGER) AS pct_updates,
			cast(round(100.0 * avg(m.category = 'forums'))     AS INTEGER) AS pct_forums,
			sum(m.starred)                                  AS starred,
			sum(m.important)                                AS important
		FROM messages m
		LEFT JOIN sender_decisions d ON d.address = m.from_addr
		GROUP BY m.from_addr;

		DROP VIEW IF EXISTS templates;
		DROP VIEW IF EXISTS groups;
		CREATE VIEW groups AS
		SELECT
			m.group_key                                     AS group_key,
			min(m.base_domain)                              AS domain,
			min(m.subject_template)                         AS template,
			count(*)                                        AS count,
			count(DISTINCT m.from_addr)                     AS senders,
			substr(min(m.internal_date), 1, 10)             AS first,
			substr(max(m.internal_date), 1, 10)             AS last,
			cast(round(100.0 * avg(m.is_read)) AS INTEGER)  AS pct_read,
			cast(round(100.0 * avg(m.is_bulk)) AS INTEGER)  AS pct_bulk,
			cast(round(100.0 * avg(m.has_pdf)) AS INTEGER)  AS pct_pdf,
			max(m.subject)                                  AS example,
			-- One route if every message has the same one; 'mixed' if they differ or only some are decided.
			CASE
				WHEN count(d.route) = 0 THEN NULL
				WHEN count(d.route) = count(*) AND min(d.route) = max(d.route) THEN min(d.route)
				ELSE 'mixed'
			END                                             AS decision
		FROM messages m
		LEFT JOIN message_decisions d ON d.gm_msgid = m.gm_msgid
		GROUP BY m.group_key;
		""";
}
