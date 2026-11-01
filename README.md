# classify-gmail-inbox

Tools for sorting a Gmail inbox into documents for Paperless, notes for Obsidian, and junk.

The first pass works on senders, not messages: pull metadata for the whole inbox into a SQLite database, then mark whole senders as junk or keep. That clears out most of the junk before anything has to look at individual messages.

## Requirements

- .NET 10 SDK
- IMAP enabled on the Gmail account
- A Google **App password** (not your normal account password). Create one at <https://myaccount.google.com/apppasswords>; the page is only available once 2-Step Verification is turned on.

## Usage

Run from `src/ClassifyGmailInbox` (or pass `--project`):

```powershell
$env:GMAIL_APP_PASSWORD = '<app password>'
dotnet run -- fetch            # --account (default godefroi@gmail.com), --db (default inbox.db)
dotnet run -- triage           # --db
dotnet run -- groups           # --db, --min (default 2)
dotnet run -- templates        # --db, --top (default 40)
```

### fetch

Reads metadata for every inbox message into the `messages` table. Gmail is only read: the inbox is opened read-only and only headers and MIME structure are fetched, so no bodies are downloaded and nothing is marked as read.

Each run replaces the contents of `messages`. Decisions live in a separate table and are kept.

### triage

A full-screen table of senders, most messages first. The pane underneath lists the selected sender's recent subjects (`[pdf]` marks messages with a PDF attachment).

| Key | Action |
|---|---|
| `j` / `k` / `u` | Mark the sender junk / keep / unsure, then move to the next row |
| `Del` / `Backspace` | Clear the decision |
| `Esc` | Quit |

Each decision is written to the database as soon as you press the key; there's no save step.

Columns: `read%` is how many of the sender's messages you've opened, `bulk%` how many carry mailing-list headers (`List-Unsubscribe`, `List-Id`, bulk `Precedence`), `pdf%` how many have a PDF attachment, and `promo%` how many Gmail put in the Promotions tab. High volume alone doesn't mean junk: banks and utilities send every month too. Low `bulk%` with high `pdf%` usually means a sender worth keeping.

### groups

Like `triage`, but per message group instead of per sender. Messages group by sender base domain (`emailff.att-mail.com` and `emaildl.att-mail.com` are both `att-mail.com`) plus **subject template**: the subject lowercased with `Re:`/`Fwd:` stripped and the varying parts replaced (`<month>`, `<day>`, `<amt>`, `<email>`, `<url>`, and `#` for any token containing a digit). "Your March 2026 statement is ready" and "Your April 2026 statement is ready" both become `your <month> # statement is ready`. A message with no subject groups with its own Gmail thread.

| Key | Action |
|---|---|
| `p` / `o` / `j` / `k` | Route every message in the group to paperless / obsidian / junk / keep (leave in Gmail) |
| `Del` / `Backspace` | Clear the group's decisions |
| `Esc` | Quit |

The pane underneath lists the group's messages. The decision column shows `mixed` when only some of a group's messages are decided or they differ (for example after a refetch brings in new ones).

A big group means automated mail, not necessarily junk: statements and receipts are automated too. `pdf%` tells you whether there's anything to file; many "your bill is ready" notices are only a link.

### templates

Recomputes templates and groups from the stored subjects (no Gmail access, so tweaks to the normalization rules apply without a refetch), then prints how far grouping collapses the inbox and the largest groups.

## Database

| Object | Contents |
|---|---|
| `messages` | One row per inbox message, keyed on Gmail's `X-GM-MSGID`: sender, recipients, subject, dates (ISO-8601 UTC), size, read/starred/important flags, Gmail category and labels, list headers, attachment names and types, the full raw header block, and the derived `subject_template`, `base_domain` and `group_key` |
| `sender_decisions` | `address`, `decision` (`junk` / `keep` / `unsure`), `note` |
| `message_decisions` | `gm_msgid`, `route` (`paperless` / `obsidian` / `junk` / `keep`), `source` (`group` for now), `decided_at` |
| `senders` | View: per-sender aggregates of `messages`, joined to `sender_decisions` |
| `groups` | View: per-group aggregates of `messages`, joined to `message_decisions` |

Both decision tables survive `fetch`. Message decisions are keyed on Gmail's message ID, so they also survive changes to the template rules.

Any SQLite client works for ad-hoc queries, e.g. `sqlite3 -header -csv inbox.db "SELECT * FROM senders"`.

`dotnet run tests/templates.cs` (from the repo root) checks the subject normalization and grouping rules.

The database (and any CSV) contains real addresses and subject lines; `.gitignore` excludes `*.db` and `*.csv`.
