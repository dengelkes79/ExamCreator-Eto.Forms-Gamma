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
    private void OpenDropdownDesigner(JsonObject question)
    {
        if (exam is not { } current) return;
        DropdownData draft;
        try { draft = ExamDocument.ReadDropdown(question); }
        catch (JsonException error)
        {
            MessageBox.Show(this, error.Message, "Could Not Open Dropdown Designer");
            return;
        }

        var blanks = (draft.Blanks ?? []).OrderBy(blank => blank.Number).ToList();
        int[] markers = ExamDocument.DropdownMarkers(ExamDocument.Value(question, "Stem"));
        var undo = new Stack<DropdownBlank[]>();
        var redo = new Stack<DropdownBlank[]>();
        using var dialog = new Dialog
        {
            Title = "Fill in the Blank — Dropdown PBQ Designer",
            ClientSize = new Size(790, 570),
            MinimumSize = new Size(580, 440)
        };
        var picker = new ListBox { Width = 175 };
        var options = new TextArea { Height = 170, Wrap = false };
        var marker = new Label();
        var solutions = new StackLayout { Spacing = 8, HorizontalContentAlignment = HorizontalAlignment.Stretch };
        var pages = new TabControl();
        int active = -1;
        bool refreshing = false;
        var undoButton = new Button { Text = "Undo" };
        var redoButton = new Button { Text = "Redo" };
        var remove = new Button { Text = "Remove Selected" };

        void UpdateHistory()
        {
            undoButton.Enabled = undo.Count != 0;
            redoButton.Enabled = redo.Count != 0;
        }

        void Remember()
        {
            undo.Push(blanks.ToArray());
            redo.Clear();
            UpdateHistory();
        }

        void CommitOptions()
        {
            if (active < 0) return;
            var blank = blanks[active];
            var replacement = options.Text.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            var previous = blank.Options ?? [];
            if (previous.SequenceEqual(replacement, StringComparer.Ordinal)) return;
            string? correct = previous.ElementAtOrDefault(blank.CorrectIndex);
            Remember();
            blanks[active] = blank with { Options = replacement, CorrectIndex = Array.IndexOf(replacement, correct) };
        }

        void ShowOptions()
        {
            var blank = active >= 0 ? blanks[active] : null;
            options.Enabled = remove.Enabled = blank != null;
            options.Text = string.Join(Environment.NewLine, blank?.Options ?? []);
            marker.Text = blank == null ? "Add a blank to get started." : $"Use {{{{{blank.Number}}}}} in the question text.";
        }

        void ShowSolution()
        {
            solutions.Items.Clear();
            if (blanks.Count == 0) solutions.Items.Add(new Label { Text = "Add a blank in Question Design." });
            for (int i = 0; i < blanks.Count; i++)
            {
                int index = i;
                var blank = blanks[i];
                string[] choices = blank.Options ?? [];
                var answer = new DropDown
                {
                    DataStore = new[] { "Choose a correct answer" }.Concat(choices).ToArray(),
                    SelectedIndex = blank.CorrectIndex >= 0 && blank.CorrectIndex < choices.Length ? blank.CorrectIndex + 1 : 0
                };
                answer.SelectedIndexChanged += (_, _) =>
                {
                    if (answer.SelectedIndex < 0 || blanks[index].CorrectIndex == answer.SelectedIndex - 1) return;
                    Remember();
                    blanks[index] = blanks[index] with { CorrectIndex = answer.SelectedIndex - 1 };
                };
                solutions.Items.Add(Heading($"Blank {blank.Number}"));
                solutions.Items.Add(answer);
            }
        }

        void Refresh(int index)
        {
            refreshing = true;
            picker.DataStore = blanks.Select(blank => $"Blank {blank.Number}").ToArray();
            active = blanks.Count == 0 ? -1 : Math.Clamp(index, 0, blanks.Count - 1);
            picker.SelectedIndex = active;
            ShowOptions();
            if (pages.SelectedIndex == 1) ShowSolution();
            UpdateHistory();
            refreshing = false;
        }

        void Restore(Stack<DropdownBlank[]> from, Stack<DropdownBlank[]> to)
        {
            CommitOptions();
            if (from.Count == 0) return;
            to.Push(blanks.ToArray());
            blanks = from.Pop().ToList();
            Refresh(active);
        }

        picker.SelectedIndexChanged += (_, _) =>
        {
            if (refreshing) return;
            CommitOptions();
            active = picker.SelectedIndex;
            ShowOptions();
        };
        pages.SelectedIndexChanged += (_, _) =>
        {
            if (pages.SelectedIndex != 1) return;
            CommitOptions();
            ShowSolution();
        };
        undoButton.Click += (_, _) => Restore(undo, redo);
        redoButton.Click += (_, _) => Restore(redo, undo);
        var add = ActionButton("Add Blank", () =>
        {
            CommitOptions();
            int number = markers.FirstOrDefault(n => n > 0 && blanks.All(blank => blank.Number != n));
            if (number == 0)
            {
                number = 1;
                while (blanks.Any(blank => blank.Number == number)) number++;
            }
            Remember();
            var blank = new DropdownBlank(number, [], -1);
            blanks.Add(blank);
            blanks.Sort((left, right) => left.Number.CompareTo(right.Number));
            Refresh(blanks.IndexOf(blank));
        });
        remove.Click += (_, _) =>
        {
            if (active < 0) return;
            CommitOptions();
            Remember();
            blanks.RemoveAt(active);
            Refresh(active);
        };
        var save = ActionButton("Save PBQ", () =>
        {
            CommitOptions();
            try
            {
                current.UpdateDropdown(question, new DropdownData(blanks.ToArray()));
                dialog.Close();
                RefreshExamTitle();
                InvalidateQuestionPreview();
                status.Text = "Dropdown changes applied. Save the exam to keep them.";
            }
            catch (InvalidDataException error)
            {
                MessageBox.Show(dialog, error.Message, "Dropdown Configuration Incomplete");
            }
        });
        var cancel = ActionButton("Cancel", dialog.Close);
        dialog.AbortButton = cancel;
        var toolbar = new StackLayout { Orientation = Orientation.Horizontal, Spacing = 6, Items = { undoButton, redoButton, add, remove } };
        var choicesPanel = new StackLayout
        {
            HorizontalContentAlignment = HorizontalAlignment.Stretch, Spacing = 8,
            Items = { Heading("Choices (one per line)"), options, ActionButton("Apply Choices", CommitOptions), marker }
        };
        pages.Pages.Add(new TabPage
        {
            Text = "1. Question Design",
            Content = new TableLayout
            {
                Padding = 12, Spacing = new Size(10, 8),
                Rows =
                {
                    new TableRow(new Label { Text = "Put numbered markers such as {{1}} in the question text.", Wrap = WrapMode.Word }),
                    new TableRow(toolbar),
                    new TableRow(new TableLayout
                    {
                        Spacing = new Size(12, 0),
                        Rows = { new TableRow(picker, new TableCell(choicesPanel, true)) { ScaleHeight = true } }
                    }) { ScaleHeight = true }
                }
            }
        });
        pages.Pages.Add(new TabPage
        {
            Text = "2. Solution",
            Content = new Scrollable { Content = new Panel { Padding = 12, Content = solutions } }
        });
        dialog.Content = new TableLayout
        {
            Padding = 10, Spacing = new Size(0, 8),
            Rows = { new TableRow(new TableCell(pages, true)) { ScaleHeight = true }, new TableRow(ButtonRow(save, cancel)) }
        };
        Refresh(0);
        dialog.ShowModal(this);
    }
}
