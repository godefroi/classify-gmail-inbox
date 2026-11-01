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

var minOption = new Option<int>("--min") {
	Description         = "Only show groups with at least this many messages",
	DefaultValueFactory = _ => 2,
};

var groups = new Command("groups", "Browse message groups, by subject template (sender domain plus normalized subject) or by sender, and copy a Gmail search for each.") {
	dbOption, minOption,
};
groups.SetAction(parse => Groups.Run(parse.GetValue(dbOption)!, parse.GetValue(minOption)));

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
	fetch, groups, templates,
};

return root.Parse(args).Invoke();
