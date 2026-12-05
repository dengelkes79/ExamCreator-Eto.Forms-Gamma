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
    private void OpenSequencingDesigner(JsonObject question)
    {
        if (exam is not { } current) return;
        SequencingData draft;
        try { draft = ExamDocument.ReadSequence(question); }
        catch (JsonException error)
        {
            MessageBox.Show(this, error.Message, "Could Not Open Sequencing Designer");
            return;
        }

        var steps = (draft.Steps ?? []).Where(step => step is not null).ToList();
        var stepIds = steps.Select(step => step.Id).ToArray();
        var solution = (draft.SolutionOrder ?? []).Where(stepIds.Contains).Concat(stepIds).Distinct().ToList();
        var undo = new Stack<SequencingData>();
        var redo = new Stack<SequencingData>();
        using var dialog = new Dialog
        {
            Title = "Ordering / Sequencing — PBQ Designer",
            ClientSize = new Size(780, 565),
            MinimumSize = new Size(580, 420)
        };
        var designList = new ListBox();
        var solutionList = new ListBox();
        var stepText = new TextBox { PlaceholderText = "Step text" };
        var undoButton = new Button { Text = "Undo" };
        var redoButton = new Button { Text = "Redo" };
        var edit = new Button { Text = "Edit Step" };
        var remove = new Button { Text = "Remove" };
        var applyEdit = new Button { Text = "Apply Edit", Enabled = false };
        string? editingId = null;

        SequencingData Snapshot() => new(steps.ToArray(), solution.ToArray());

        void UpdateHistory()
        {
            undoButton.Enabled = undo.Count > 0;
            redoButton.Enabled = redo.Count > 0;
        }

        void Remember()
        {
            undo.Push(Snapshot());
            redo.Clear();
            UpdateHistory();
        }

        void Refresh(int designRow, int solutionRow)
        {
            designList.DataStore = steps.Select(step => step.Text).ToArray();
            solutionList.DataStore = solution.Select(id => steps.First(step => step.Id == id).Text).ToArray();
            designList.SelectedIndex = steps.Count == 0 ? -1 : Math.Clamp(designRow, 0, steps.Count - 1);
            solutionList.SelectedIndex = solution.Count == 0 ? -1 : Math.Clamp(solutionRow, 0, solution.Count - 1);
            UpdateHistory();
        }

        void ClearEditor()
        {
            editingId = null;
            stepText.Text = "";
            applyEdit.Enabled = false;
        }

        void Restore(Stack<SequencingData> from, Stack<SequencingData> to)
        {
            if (!from.TryPop(out var snapshot)) return;
            to.Push(Snapshot());
            steps = snapshot.Steps.ToList();
            solution = snapshot.SolutionOrder.ToList();
            ClearEditor();
            Refresh(designList.SelectedIndex, solutionList.SelectedIndex);
        }

        void Move<T>(IList<T> list, ListBox view, int offset)
        {
            int from = view.SelectedIndex, to = from + offset;
            if (from < 0 || to < 0 || to >= list.Count) return;
            Remember();
            (list[from], list[to]) = (list[to], list[from]);
            Refresh(view == designList ? to : designList.SelectedIndex,
                view == solutionList ? to : solutionList.SelectedIndex);
        }

        undoButton.Click += (_, _) => Restore(undo, redo);
        redoButton.Click += (_, _) => Restore(redo, undo);
        var add = ActionButton("Add Step", () =>
        {
            string text = stepText.Text.Trim();
            if (text.Length == 0) return;
            Remember();
            var step = new SequenceStep(Guid.NewGuid().ToString("N"), text);
            steps.Add(step);
            solution.Add(step.Id);
            ClearEditor();
            Refresh(steps.Count - 1, solutionList.SelectedIndex);
        });
        edit.Click += (_, _) =>
        {
            if (designList.SelectedIndex < 0) return;
            var step = steps[designList.SelectedIndex];
            editingId = step.Id;
            stepText.Text = step.Text;
            applyEdit.Enabled = true;
            stepText.Focus();
            stepText.SelectAll();
        };
        applyEdit.Click += (_, _) =>
        {
            int index = steps.FindIndex(step => step.Id == editingId);
            string text = stepText.Text.Trim();
            if (index < 0 || text.Length == 0) return;
            if (steps[index].Text != text)
            {
                Remember();
                steps[index] = steps[index] with { Text = text };
            }
            ClearEditor();
            Refresh(index, solutionList.SelectedIndex);
        };
        remove.Click += (_, _) =>
        {
            int index = designList.SelectedIndex;
            if (index < 0) return;
            Remember();
            solution.Remove(steps[index].Id);
            steps.RemoveAt(index);
            ClearEditor();
            Refresh(index, solutionList.SelectedIndex);
        };

        var pages = new TabControl();
        pages.Pages.Add(new TabPage
        {
            Text = "1. Question Design",
            Content = new TableLayout
            {
                Padding = 12, Spacing = new Size(0, 8),
                Rows =
                {
                    new TableRow(new Label { Text = "Add the steps and arrange them in the order students will see first.", Wrap = WrapMode.Word }),
                    new TableRow(new TableLayout { Spacing = new Size(6, 0), Rows = { new TableRow(new TableCell(stepText, true), add, applyEdit) } }),
                    new TableRow(new TableCell(designList, true)) { ScaleHeight = true },
                    new TableRow(SequenceActions(edit, remove,
                        ActionButton("Move Up", () => Move(steps, designList, -1)),
                        ActionButton("Move Down", () => Move(steps, designList, 1))))
                }
            }
        });
        pages.Pages.Add(new TabPage
        {
            Text = "2. Solution",
            Content = new TableLayout
            {
                Padding = 12, Spacing = new Size(0, 8),
                Rows =
                {
                    new TableRow(new Label { Text = "Arrange every step in the correct order.", Wrap = WrapMode.Word }),
                    new TableRow(new TableCell(solutionList, true)) { ScaleHeight = true },
                    new TableRow(SequenceActions(
                        ActionButton("Move Up", () => Move(solution, solutionList, -1)),
                        ActionButton("Move Down", () => Move(solution, solutionList, 1))))
                }
            }
        });

        var save = ActionButton("Save PBQ", () =>
        {
            try
            {
                current.UpdateSequence(question, Snapshot());
                dialog.Close();
                RefreshExamTitle();
                InvalidateQuestionPreview();
                status.Text = "Sequencing changes applied. Save the exam to keep them.";
            }
            catch (InvalidDataException error)
            {
                MessageBox.Show(dialog, error.Message, "Incomplete Ordering Question");
            }
        });
        var cancel = ActionButton("Cancel", dialog.Close);
        dialog.AbortButton = cancel;
        dialog.Content = new TableLayout
        {
            Padding = 10, Spacing = new Size(0, 8),
            Rows =
            {
                new TableRow(SequenceActions(undoButton, redoButton)),
                new TableRow(new TableCell(pages, true)) { ScaleHeight = true },
                new TableRow(ButtonRow(save, cancel))
            }
        };
        Refresh(0, 0);
        dialog.ShowModal(this);
    }

    private static StackLayout SequenceActions(params Button[] buttons)
    {
        var row = new StackLayout { Orientation = Orientation.Horizontal, Spacing = 6 };
        foreach (var button in buttons) row.Items.Add(button);
        return row;
    }
}
