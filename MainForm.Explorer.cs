using System;
using System.Linq;
using System.Text.Json.Nodes;
using Eto.Drawing;
using Eto.Forms;

namespace ExamCreator_Eto.Forms;

public sealed partial class MainForm
{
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
