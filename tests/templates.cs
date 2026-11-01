#:project ../src/ClassifyGmailInbox/ClassifyGmailInbox.csproj

// Self-check for Templates.Normalize: dotnet run tests/templates.cs

(string Subject, string Expected)[] cases = [
	("Your March 2026 statement is ready",       "your <month> # statement is ready"),
	("Your April 2026 statement is ready",       "your <month> # statement is ready"),
	("Re: Fwd: RE[2]: Lunch on Friday?",         "lunch on <day>?"),
	("Order #A12-554 has shipped",               "order # has shipped"),
	("Your payment of $1,234.56 was received",   "your payment of <amt> was received"),
	("Invoice 2026-10-31 for jane@example.com",  "invoice # for <email>"),
	("  Weekly   digest  ",                      "weekly digest"),
	("",                                         ""),
];

var failed = 0;
foreach (var (subject, expected) in cases) {
	var actual = Templates.Normalize(subject);
	if (actual != expected) {
		failed++;
		Console.WriteLine($"FAIL: \"{subject}\"\n  expected \"{expected}\"\n  actual   \"{actual}\"");
	}
}
(string Actual, string Expected)[] other = [
	(Templates.BaseDomain("emailff.att-mail.com"), "att-mail.com"),
	(Templates.BaseDomain("att-mail.com"),         "att-mail.com"),
	(Templates.BaseDomain("localhost"),            "localhost"),
	(Templates.GroupKey("gmail.com", "", 42),      "thread:42"),
	(Templates.GroupKey("att-mail.com", "bill is ready", 42), "att-mail.com|bill is ready"),
];
foreach (var (actual, expected) in other) {
	if (actual != expected) {
		failed++;
		Console.WriteLine($"FAIL: expected \"{expected}\", actual \"{actual}\"");
	}
}

var total = cases.Length + other.Length;
Console.WriteLine(failed == 0 ? $"All {total} cases passed." : $"{failed} of {total} failed.");
return failed == 0 ? 0 : 1;
