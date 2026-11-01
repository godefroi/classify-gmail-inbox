using System.Text.Json;

using MailKit;
using MailKit.Net.Imap;
using MailKit.Search;
using MailKit.Security;

using MimeKit;

static class Fetch
{
	/// <summary>
	/// Reads metadata for every inbox message into the messages table, replacing its contents.
	/// The inbox is opened read-only and only headers and MIME structure are fetched.
	/// </summary>
	public static void Run(string account, string password, string dbPath)
	{
		using var client = new ImapClient();
		client.Connect("imap.gmail.com", 993, SecureSocketOptions.SslOnConnect);
		client.Authenticate(account, password);

		var inbox = client.Inbox;
		inbox.Open(FolderAccess.ReadOnly);

		var uids = inbox.Search(SearchQuery.All);
		Console.WriteLine($"{uids.Count} messages in inbox.");

		// Gmail's category tabs aren't in X-GM-LABELS, only reachable through X-GM-RAW search.
		var categoryOf = new Dictionary<UniqueId, string>();
		foreach (var category in new[] { "promotions", "social", "updates", "forums" }) {
			foreach (var uid in inbox.Search(SearchQuery.GMailRawSearch($"category:{category}"))) {
				categoryOf[uid] = category;
			}
		}

		// Headers with no HeaderId list fetches the full header block (BODY.PEEK[HEADER]).
		var request = new FetchRequest(
			MessageSummaryItems.UniqueId | MessageSummaryItems.Envelope | MessageSummaryItems.InternalDate |
			MessageSummaryItems.Size | MessageSummaryItems.Flags | MessageSummaryItems.GMailLabels |
			MessageSummaryItems.GMailMessageId | MessageSummaryItems.GMailThreadId |
			MessageSummaryItems.BodyStructure | MessageSummaryItems.Headers);

		// Gmail can push unsolicited FETCH responses mid-request (e.g. FLAGS after the message is
		// read elsewhere), which MailKit returns as extra summaries carrying only the changed items.
		// Keep the complete ones, once per message.
		var summaries = new List<IMessageSummary>(uids.Count);
		var seen      = new HashSet<ulong>();
		foreach (var chunk in uids.Chunk(500)) {
			summaries.AddRange(inbox.Fetch(chunk, request)
				.Where(s => s.GMailMessageId is { } id && s.GMailThreadId is not null && s.Envelope is not null && seen.Add(id)));
			Console.WriteLine($"Fetched {summaries.Count}/{uids.Count}");
		}
		if (summaries.Count != uids.Count) {
			Console.Error.WriteLine($"Warning: {uids.Count - summaries.Count} messages had no complete fetch response and were skipped (moved or deleted during the fetch?).");
		}

		var uidValidity = inbox.UidValidity;
		client.Disconnect(true);

		using var conn = Db.Open(dbPath);
		using var tx = conn.BeginTransaction();
		Db.Exec(conn, "DELETE FROM messages", tx);

		string[] columns = [
			"gm_msgid", "gm_thrid", "uid", "uidvalidity", "message_id",
			"from_addr", "from_name", "from_domain", "reply_to", "to_addrs",
			"subject", "date", "internal_date", "size",
			"is_read", "starred", "important", "category", "labels",
			"list_unsubscribe", "list_id", "precedence", "is_bulk", "has_pdf", "attachments",
			"raw_headers",
		];

		using var cmd = conn.CreateCommand();
		cmd.Transaction = tx;
		cmd.CommandText = $"INSERT INTO messages ({string.Join(", ", columns)}) VALUES ({string.Join(", ", columns.Select(c => "$" + c))})";
		var p = columns.ToDictionary(c => c, c => cmd.Parameters.Add(new Microsoft.Data.Sqlite.SqliteParameter { ParameterName = "$" + c }));

		foreach (var s in summaries) {
			var from    = s.Envelope?.From.Mailboxes.FirstOrDefault();
			var address = from?.Address.ToLowerInvariant() ?? "";
			var headers = s.Headers;

			var listUnsubscribe = headers?[HeaderId.ListUnsubscribe];
			var listId          = headers?[HeaderId.ListId];
			var precedence      = headers?[HeaderId.Precedence]?.Trim().ToLowerInvariant();

			var attachments = s.BodyParts
				.Where(b => b.IsAttachment || b.FileName is not null)
				.Select(b => new { name = b.FileName, type = b.ContentType.MimeType.ToLowerInvariant() })
				.ToList();

			// X-GM-MSGID values fit in 63 bits; checked so an exception, not silent corruption, if that ever changes.
			p["gm_msgid"].Value         = checked((long)s.GMailMessageId!.Value);
			p["gm_thrid"].Value         = checked((long)s.GMailThreadId!.Value);
			p["uid"].Value              = (long)s.UniqueId.Id;
			p["uidvalidity"].Value      = (long)uidValidity;
			p["message_id"].Value       = (object?)s.Envelope?.MessageId ?? DBNull.Value;
			p["from_addr"].Value        = address;
			p["from_name"].Value        = (object?)from?.Name ?? DBNull.Value;
			p["from_domain"].Value      = address.Contains('@') ? address[(address.IndexOf('@') + 1)..] : "";
			p["reply_to"].Value         = (object?)s.Envelope?.ReplyTo.Mailboxes.FirstOrDefault()?.Address.ToLowerInvariant() ?? DBNull.Value;
			p["to_addrs"].Value         = (object?)s.Envelope?.To.ToString() ?? DBNull.Value;
			p["subject"].Value          = (object?)s.Envelope?.Subject ?? DBNull.Value;
			p["date"].Value             = Iso(s.Envelope?.Date);
			p["internal_date"].Value    = Iso(s.InternalDate);
			p["size"].Value             = (long)(s.Size ?? 0);
			p["is_read"].Value          = s.Flags?.HasFlag(MessageFlags.Seen) == true;
			p["starred"].Value          = s.Flags?.HasFlag(MessageFlags.Flagged) == true;
			p["important"].Value        = s.GMailLabels?.Contains("\\Important") == true;
			p["category"].Value         = categoryOf.GetValueOrDefault(s.UniqueId, "primary");
			p["labels"].Value           = JsonSerializer.Serialize(s.GMailLabels ?? []);
			p["list_unsubscribe"].Value = (object?)listUnsubscribe ?? DBNull.Value;
			p["list_id"].Value          = (object?)listId ?? DBNull.Value;
			p["precedence"].Value       = (object?)precedence ?? DBNull.Value;
			p["is_bulk"].Value          = listUnsubscribe is not null || listId is not null || precedence is "bulk" or "list" or "junk";
			// Some senders attach PDFs as application/octet-stream, so check the filename too.
			p["has_pdf"].Value          = attachments.Any(a => a.type == "application/pdf"
			                                                   || (a.name?.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase) ?? false));
			p["attachments"].Value      = JsonSerializer.Serialize(attachments);
			p["raw_headers"].Value      = headers?.ToString() ?? "";

			cmd.ExecuteNonQuery();
		}

		tx.Commit();
		Templates.Apply(conn);
		Console.WriteLine($"Stored {summaries.Count} messages in {dbPath}.");
	}

	static object Iso(DateTimeOffset? d) =>
		d is { } v ? v.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ") : DBNull.Value;
}
