using System.Collections.ObjectModel;

using Terminal.Gui.App;
using Terminal.Gui.Input;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;

static class Tui
{
	/// <summary>
	/// Full-screen table where each key in <paramref name="keys"/> sets the selected row's decision
	/// (Del/Backspace clears it) and moves to the next row. <paramref name="setDecision"/> is called
	/// on every keypress, so callers write through to the database; there's no save step to forget.
	/// The pane below the table shows <paramref name="detail"/> for the selected row.
	/// </summary>
	public static void Run<T>(
		string what,
		List<T> rows,
		Dictionary<string, Func<T, object>> columns,
		(Key Key, string Label, string Decision)[] keys,
		Func<T, string?> getDecision,
		Action<T, string?> setDecision,
		Func<T, IEnumerable<string>> detail)
	{
		using IApplication app = Application.Create().Init();

		string Title() => $"{what}: {rows.Count(r => getDecision(r) is not null)}/{rows.Count} decided";

		var window = new Window { Title = Title() };

		var table = new TableView {
			X = 0, Y = 0, Width = Dim.Fill(), Height = Dim.Percent(60),
			FullRowSelect = true,
			MultiSelect   = false,
			Table         = new EnumerableTableSource<T>(rows, columns),
		};

		var pane = new ListView {
			X = 0, Y = Pos.Bottom(table), Width = Dim.Fill(), Height = Dim.Fill(1),
			CanFocus = false,
		};

		var help = new Label {
			X = 0, Y = Pos.AnchorEnd(1),
			Text = string.Join("   ", keys.Select(k => $"{k.Label} {k.Decision}")) + "   Del clear   Esc quit",
		};

		T? Selected() => table.Value is { } sel && sel.SelectedCell.Y < rows.Count ? rows[sel.SelectedCell.Y] : default;

		void ShowDetail()
		{
			if (Selected() is { } row) {
				pane.SetSource(new ObservableCollection<string>(detail(row)));
			}
		}

		table.ValueChanged += (_, _) => ShowDetail();

		table.KeyDown += (_, key) => {
			string? decision;
			if (key == Key.Delete || key == Key.Backspace) {
				decision = null;
			} else if (keys.FirstOrDefault(k => key == k.Key) is { Decision: { } d }) {
				decision = d;
			} else {
				return;
			}

			if (Selected() is { } row) {
				setDecision(row, decision);
				window.Title = Title();
				table.MoveCursorByOffset(0, 1, false, null);
				table.SetNeedsDraw();
			}
			key.Handled = true;
		};

		window.Add(table, pane, help);
		ShowDetail();
		app.Run(window);
	}
}
