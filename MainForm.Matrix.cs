using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Eto.Drawing;
using Eto.Forms;

namespace ExamCreator_Eto.Forms;

public sealed partial class MainForm
{
    private void OpenMatrixDesigner(JsonObject question)
    {
        if (exam is not { } current) return;
        MatrixData draft;
        try { draft = ExamDocument.ReadMatrix(question); }
        catch (JsonException error)
        {
            MessageBox.Show(this, error.Message, "Could Not Open Matrix Designer");
            return;
        }

        using var dialog = new Dialog
        {
            Title = "Table / Matrix — PBQ Designer", ClientSize = new Size(900, 680), MinimumSize = new Size(620, 440)
        };
        var tabs = new TabControl();
        var rows = new TextArea { Height = 90 };
        var columns = new TextArea { Height = 72 };
        var defaults = new TextArea { Height = 90 };
        var columnFields = new List<TextArea>();
        var perColumn = new StackLayout { Spacing = 6, HorizontalContentAlignment = HorizontalAlignment.Stretch };
        var solutionPanel = new Scrollable();
        var undo = new Stack<MatrixData>();
        var redo = new Stack<MatrixData>();
        var undoButton = new Button { Text = "Undo" };
        var redoButton = new Button { Text = "Redo" };
        bool refreshing = false;

        static string[] Lines(string text) =>
            text.Split(['\r', '\n'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

        void UpdateHistory()
        {
            undoButton.Enabled = undo.Count > 0;
            redoButton.Enabled = redo.Count > 0;
        }

        void Remember()
        {
            undo.Push(draft);
            redo.Clear();
            UpdateHistory();
        }

        void ShowSolution()
        {
            if (!draft.HasValidDesign)
            {
                solutionPanel.Content = new Label { Text = "Apply a valid table design to set the solution." };
                return;
            }

            var grid = new TableLayout { Spacing = new Size(8, 6), Padding = 12 };
            var headings = new TableRow(new Label());
            foreach (string column in draft.Columns) headings.Cells.Add(new TableCell(Heading(column)));
            headings.Cells.Add(new TableCell(null, true));
            grid.Rows.Add(headings);
            for (int row = 0; row < draft.Rows.Length; row++)
            {
                var cells = new TableRow(Heading(draft.Rows[row]));
                for (int column = 0; column < draft.Columns.Length; column++)
                {
                    string key = MatrixData.CellKey(row, column);
                    var choice = new DropDown
                    {
                        Width = 160, DataStore = new[] { "(Not set)" }.Concat(draft.Choices(column)).ToArray(),
                        SelectedIndex = draft.CorrectIndex(row, column) + 1,
                        ToolTip = $"{draft.Rows[row]} — {draft.Columns[column]}"
                    };
                    choice.SelectedIndexChanged += (_, _) =>
                    {
                        if (choice.SelectedIndex < 0) return;
                        Remember();
                        var answers = new Dictionary<string, int>(draft.Correct);
                        if (choice.SelectedIndex == 0) answers.Remove(key);
                        else answers[key] = choice.SelectedIndex - 1;
                        draft = draft with { Correct = answers };
                    };
                    cells.Cells.Add(new TableCell(choice));
                }
                grid.Rows.Add(cells);
            }
            // Give the table's extra height to a spacer instead of the last answer row.
            grid.Rows.Add(new TableRow(new Panel()) { ScaleHeight = true });
            solutionPanel.Content = grid;
        }

        void LoadDesign()
        {
            rows.Text = string.Join(Environment.NewLine, draft.Rows);
            columns.Text = string.Join(Environment.NewLine, draft.Columns);
            defaults.Text = string.Join(Environment.NewLine, draft.Options);
            columnFields.Clear();
            perColumn.Items.Clear();
            for (int column = 0; column < draft.Columns.Length; column++)
            {
                var field = new TextArea { Height = 72 };
                if (draft.ColumnOptions.TryGetValue(column, out var choices) && choices is { Length: >= 2 })
                    field.Text = string.Join(Environment.NewLine, choices);
                columnFields.Add(field);
                perColumn.Items.Add(Heading(draft.Columns[column]));
                perColumn.Items.Add(field);
            }
        }

        bool ApplyDesign()
        {
            var nextRows = Lines(rows.Text);
            var nextColumns = Lines(columns.Text);
            var nextOptions = Lines(defaults.Text);
            if (nextRows.Length is < 1 or > 30 || nextColumns.Length is < 1 or > 10 || !MatrixData.IsValidPool(nextOptions))
            {
                MessageBox.Show(dialog, "Enter 1–30 rows, 1–10 columns, and at least two distinct default choices.", "Incomplete Table Design");
                return false;
            }

            var pools = new Dictionary<int, string[]>();
            for (int column = 0; column < nextColumns.Length; column++)
            {
                int prior = MatrixData.PriorIndex(draft.Columns, nextColumns, column);
                if (prior < 0) continue;
                string[] choices = Lines(columnFields[prior].Text);
                if (choices.Length == 0) continue;
                if (!MatrixData.IsValidPool(choices))
                {
                    MessageBox.Show(dialog, $"Column “{nextColumns[column]}” needs at least two distinct choices, or a blank override.", "Incomplete Table Design");
                    return false;
                }
                pools[column] = choices;
            }

            if (draft.Rows.SequenceEqual(nextRows) && draft.Columns.SequenceEqual(nextColumns) &&
                draft.Options.SequenceEqual(nextOptions) && draft.ColumnOptions.Count == pools.Count &&
                pools.All(pool => draft.ColumnOptions.TryGetValue(pool.Key, out var previous) && previous is not null && previous.SequenceEqual(pool.Value)))
                return true;

            Remember();
            draft = draft.CarryAnswersTo(new MatrixData { Rows = nextRows, Columns = nextColumns, Options = nextOptions, ColumnOptions = pools });
            LoadDesign();
            return true;
        }

        void Restore(Stack<MatrixData> from, Stack<MatrixData> to)
        {
            if (!from.TryPop(out var saved)) return;
            to.Push(draft);
            draft = saved;
            LoadDesign();
            ShowSolution();
            UpdateHistory();
        }

        undoButton.Click += (_, _) => Restore(undo, redo);
        redoButton.Click += (_, _) => Restore(redo, undo);
        var apply = ActionButton("Apply Table Design", () => ApplyDesign());
        var design = new StackLayout
        {
            Padding = 12, Spacing = 8, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Items =
            {
                Heading("Rows (one label per line)"), rows,
                Heading("Columns (one heading per line)"), columns,
                Heading("Default choices (one per line)"), defaults,
                Heading("Per-column choices"), new Label { Text = "Leave a column’s choices blank to use the defaults.", Wrap = WrapMode.Word },
                perColumn
            }
        };
        tabs.Pages.Add(new TabPage { Text = "1. Question Design", Content = new Scrollable { Content = design } });
        tabs.Pages.Add(new TabPage { Text = "2. Solution", Content = solutionPanel });
        tabs.SelectedIndexChanged += (_, _) =>
        {
            if (refreshing || tabs.SelectedIndex != 1) return;
            if (ApplyDesign()) ShowSolution();
            else
            {
                refreshing = true;
                tabs.SelectedIndex = 0;
                refreshing = false;
            }
        };

        var save = ActionButton("Save PBQ", () =>
        {
            if (!ApplyDesign()) return;
            try
            {
                current.UpdateMatrix(question, draft);
                dialog.Close();
                RefreshExamTitle();
                InvalidateQuestionPreview();
                status.Text = "Matrix changes applied. Save the exam to keep them.";
            }
            catch (InvalidDataException error)
            {
                MessageBox.Show(dialog, error.Message, "Matrix Configuration Incomplete");
                tabs.SelectedIndex = 1;
            }
        });
        var cancel = ActionButton("Cancel", dialog.Close);
        dialog.AbortButton = cancel;
        dialog.Content = new TableLayout
        {
            Padding = 10, Spacing = new Size(0, 8),
            Rows =
            {
                new TableRow(SequenceActions(undoButton, redoButton, apply)),
                new TableRow(new TableCell(tabs, true)) { ScaleHeight = true },
                new TableRow(ButtonRow(save, cancel))
            }
        };
        LoadDesign();
        UpdateHistory();
        dialog.ShowModal(this);
    }
}
