using System.CommandLine;

var dbOption = new Option<string>("--db") {
	Description         = "SQLite database file",
	DefaultValueFactory = _ => "inbox.db",
};

var accountOption = new Option<string>("--account") {
	Description         = "Gmail address to read",
	DefaultValueFactory = _ => "godefroi@gmail.com",
};

var fetch = new Command("fetch", "Read metadata for every inbox message into the database (read-only on Gmail). Needs GMAIL_APP_PASSWORD.") {
	accountOption, dbOption,
};
fetch.SetAction(parse => {
	var password = Environment.GetEnvironmentVariable("GMAIL_APP_PASSWORD");
	if (string.IsNullOrEmpty(password)) {
		Console.Error.WriteLine("Set GMAIL_APP_PASSWORD to a Google app password (https://myaccount.google.com/apppasswords).");
		return 1;
	}
	Fetch.Run(parse.GetValue(accountOption)!, password, parse.GetValue(dbOption)!);
	return 0;
});

var triage = new Command("triage", "Mark senders as junk / keep / unsure in a full-screen table.") {
	dbOption,
};
triage.SetAction(parse => Triage.Senders(parse.GetValue(dbOption)!));

var minOption = new Option<int>("--min") {
	Description         = "Only show groups with at least this many messages",
	DefaultValueFactory = _ => 2,
};

var groups = new Command("groups", "Route whole subject groups (same sender domain and subject template) to paperless / obsidian / junk / keep in a full-screen table.") {
	dbOption, minOption,
};
groups.SetAction(parse => Triage.Groups(parse.GetValue(dbOption)!, parse.GetValue(minOption)));

var topOption = new Option<int>("--top") {
	Description         = "Number of largest groups to list",
	DefaultValueFactory = _ => 40,
};

var templates = new Command("templates", "Recompute subject templates from the stored subjects and report how far grouping by (sender domain, template) collapses the inbox.") {
	dbOption, topOption,
};
templates.SetAction(parse => {
	using var conn = Db.Open(parse.GetValue(dbOption)!);
	Templates.Apply(conn);
	Templates.Report(conn, parse.GetValue(topOption));
});

var root = new RootCommand("Sort a Gmail inbox into Paperless documents, Obsidian notes, and junk.") {
	fetch, triage, groups, templates,
};

return root.Parse(args).Invoke();
