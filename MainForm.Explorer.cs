using System;
using System.Linq;
using System.Text.Json.Nodes;
using Eto.Drawing;
using Eto.Forms;

namespace ExamCreator_Eto.Forms;

public sealed partial class MainForm
{
    private static string ExplorerGroupTitle(ExamNode node) =>
        node.Data is { } data ? ExamDocument.Value(data, "Title", node.Kind) : "Other questions";

    private static string ExplorerQuestionType(JsonObject question) => ExamDocument.AnswerType(question) switch
    {
        "Single select" => "Multiple Choice (Single Select)",
        "Multiple select" => "Multiple Choice (Multiple Select)",
        "Dropdown" => "Fill in the Blank (Dropdown)",
        var type => type
    };

    private Control CreatePracticeSetQuestionList(ExamDocument current, ExamNode group)
    {
        var questions = group.Children.OfType<ExamNode>().Where(node => node.Data != null).ToArray();
        var grid = new GridView
        {
            DataStore = questions.Select(node =>
            {
                var question = node.Data!;
                int objectives = ExamDocument.AssignedObjectives(question).Count;
                return new[] { node.Name, ExplorerQuestionType(question), objectives == 0 ? "(none)" : $"{objectives} objective(s)" };
            }).ToArray()
        };
        grid.Columns.Add(new GridColumn { HeaderText = "Item", DataCell = new TextBoxCell(0), Width = 180 });
        grid.Columns.Add(new GridColumn { HeaderText = "Type", DataCell = new TextBoxCell(1), Width = 250 });
        grid.Columns.Add(new GridColumn { HeaderText = "Section", DataCell = new TextBoxCell(2), AutoSize = true });

        void OpenQuestion(int row)
        {
            if (row < 0 || row >= questions.Length) return;
            ShowExam(current, questions[row].Data);
            if (explorer.SelectedRow >= 0) explorer.ScrollToRow(explorer.SelectedRow);
        }

        grid.CellDoubleClick += (_, args) => OpenQuestion(args.Row);
        grid.KeyDown += (_, args) =>
        {
            if (args.Key != Keys.Enter || grid.SelectedRow < 0) return;
            OpenQuestion(grid.SelectedRow);
            args.Handled = true;
        };
        var title = Heading($"{ExplorerGroupTitle(group)} — Questions");
        title.Font = SystemFonts.Bold(16);
        return new TableLayout
        {
            Padding = 12, Spacing = new Size(0, 10),
            Rows =
            {
                new TableRow(new TableLayout
                {
                    Rows = { new TableRow(new TableCell(title, true), ActionButton("+ Add Question", AddQuestion)) }
                }),
                new TableRow(new TableCell(grid, true)) { ScaleHeight = true }
            }
        };
    }

    private void UpdateExplorerCommands()
    {
        questionSearch.Enabled = addPracticeSet.Enabled = exam != null;
        findNext.Enabled = exam != null && !string.IsNullOrWhiteSpace(questionSearch.Text);
        moveUp.Enabled = AdjacentExplorerItem(-1) != null;
        moveDown.Enabled = AdjacentExplorerItem(1) != null;
    }

    private ExamNode? AdjacentExplorerItem(int offset)
    {
        if (exam == null || selected is not { Data: not null, Parent: ExamNode parent } ||
            selected.Kind is not ("Question" or "Practice Set")) return null;

        var siblings = parent.Children.OfType<ExamNode>()
            .Where(node => node.Kind == selected.Kind && node.Data != null).ToArray();
        int index = Array.IndexOf(siblings, selected);
        int target = index + offset;
        return index >= 0 && target >= 0 && target < siblings.Length ? siblings[target] : null;
    }

    private void MoveExplorerItem(int offset)
    {
        if (exam is not { } current || selected is not { Data: { } item } ||
            AdjacentExplorerItem(offset)?.Data is not { } other) return;

        string collection = selected.Kind == "Question" ? "Questions" : "PracticeSets";
        current.SwapExplorerEntries(collection, item, other);
        ShowExam(current, item);
    }

    private void AddPracticeSet()
    {
        if (exam is not { } current) return;
        using var dialog = new Dialog { Title = "New Practice Set", ClientSize = new Size(380, 125) };
        var name = new TextBox();
        var add = ActionButton("Add Practice Set", () =>
        {
            try
            {
                var set = current.AddPracticeSet(name.Text);
                dialog.Close();
                ShowExam(current, set);
            }
            catch (System.IO.InvalidDataException error) { MessageBox.Show(dialog, error.Message); }
        });
        var cancel = ActionButton("Cancel", dialog.Close);
        dialog.DefaultButton = add;
        dialog.AbortButton = cancel;
        dialog.Content = new StackLayout
        {
            Padding = 12, Spacing = 7, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Items = { Heading("Practice set name"), name, ButtonRow(add, cancel) }
        };
        dialog.ShowModal(explorer.ParentWindow ?? this);
    }

    private void FindNextQuestion()
    {
        if (exam is not { } current || examRoot == null) return;
        string query = questionSearch.Text.Trim();
        if (query.Length == 0) return;
        string number = query.TrimStart('Q', 'q');
        string? numberedName = int.TryParse(number, out int index) && index > 0 ? $"Question {index}" : null;
        var questions = examRoot.Children.OfType<ExamNode>()
            .SelectMany(group => group.Children.OfType<ExamNode>()).ToArray();
        int start = Array.IndexOf(questions, selected) + 1;
        var match = questions.Skip(start).Concat(questions.Take(start)).FirstOrDefault(node =>
            node.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            node.Name.Equals(numberedName, StringComparison.OrdinalIgnoreCase) ||
            ExamDocument.Value(node.Data!, "Stem").Contains(query, StringComparison.OrdinalIgnoreCase));
        if (match?.Data is not { } question)
        {
            status.Text = "No matching question";
            return;
        }

        ShowExam(current, question);
        if (explorer.SelectedRow >= 0) explorer.ScrollToRow(explorer.SelectedRow);
        questionSearch.Focus();
    }
}
