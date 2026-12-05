using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using Eto.Drawing;
using Eto.Forms;

namespace ExamCreator_Eto.Forms;

public sealed partial class MainForm
{
    private sealed record FreeTextFields(string Answers, string Placeholder, bool CaseSensitive, bool TrimWhitespace);

    private void OpenFreeTextDesigner(JsonObject question)
    {
        if (exam is not { } current) return;
        FreeTextData source;
        try { source = ExamDocument.ReadFreeText(question); }
        catch (JsonException error)
        {
            MessageBox.Show(this, error.Message, "Could Not Open Free Text Designer");
            return;
        }

        using var dialog = new Dialog
        {
            Title = "Free Text / Short Answer — PBQ Designer",
            ClientSize = new Size(640, 485),
            MinimumSize = new Size(480, 410)
        };
        var answers = new TextArea { Text = string.Join(Environment.NewLine, source.AcceptedAnswers), Height = 160 };
        var placeholder = new TextBox { Text = source.Placeholder };
        var caseSensitive = new CheckBox { Text = "Case-sensitive grading", Checked = source.CaseSensitive };
        var trim = new CheckBox { Text = "Ignore leading and trailing spaces", Checked = source.TrimWhitespace };
        var undo = new List<FreeTextFields>();
        var redo = new Stack<FreeTextFields>();
        var undoButton = new Button { Text = "Undo", Enabled = false };
        var redoButton = new Button { Text = "Redo", Enabled = false };
        bool restoring = false;

        FreeTextFields ReadFields() => new(answers.Text, placeholder.Text, caseSensitive.Checked == true, trim.Checked == true);
        var last = ReadFields();

        void UpdateHistory()
        {
            undoButton.Enabled = undo.Count != 0;
            redoButton.Enabled = redo.Count != 0;
        }

        void FieldsChanged(object? sender, EventArgs args)
        {
            if (restoring) return;
            var next = ReadFields();
            if (next == last) return;
            undo.Add(last);
            if (undo.Count > 100) undo.RemoveAt(0);
            redo.Clear();
            last = next;
            UpdateHistory();
        }

        void Restore(FreeTextFields fields)
        {
            restoring = true;
            answers.Text = fields.Answers;
            placeholder.Text = fields.Placeholder;
            caseSensitive.Checked = fields.CaseSensitive;
            trim.Checked = fields.TrimWhitespace;
            last = fields;
            restoring = false;
            UpdateHistory();
        }

        answers.TextChanged += FieldsChanged;
        placeholder.TextChanged += FieldsChanged;
        caseSensitive.CheckedChanged += FieldsChanged;
        trim.CheckedChanged += FieldsChanged;
        undoButton.Click += (_, _) =>
        {
            if (undo.Count == 0) return;
            var previous = undo[^1];
            undo.RemoveAt(undo.Count - 1);
            redo.Push(last);
            Restore(previous);
        };
        redoButton.Click += (_, _) =>
        {
            if (!redo.TryPop(out var next)) return;
            undo.Add(last);
            Restore(next);
        };

        var save = ActionButton("Save PBQ", () =>
        {
            var fields = ReadFields();
            try
            {
                current.UpdateFreeText(question, source with
                {
                    AcceptedAnswers = fields.Answers.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries),
                    Placeholder = fields.Placeholder,
                    CaseSensitive = fields.CaseSensitive,
                    TrimWhitespace = fields.TrimWhitespace
                });
                dialog.Close();
                RefreshExamTitle();
                InvalidateQuestionPreview();
                status.Text = "Free Text changes applied. Save the exam to keep them.";
            }
            catch (InvalidDataException error)
            {
                MessageBox.Show(dialog, error.Message, "Free Text Configuration Incomplete");
            }
        });
        var cancel = ActionButton("Cancel", dialog.Close);
        dialog.AbortButton = cancel;
        var body = new StackLayout
        {
            Padding = 12, Spacing = 8, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Items =
            {
                SequenceActions(undoButton, redoButton),
                Heading("Accepted answers (one per line)"), answers,
                Heading("Student input hint"), placeholder, caseSensitive, trim,
                new Label { Text = "The response must exactly match one accepted answer under these settings.", Wrap = WrapMode.Word }
            }
        };
        dialog.Content = new TableLayout
        {
            Padding = 10, Spacing = new Size(0, 8),
            Rows =
            {
                new TableRow(new TableCell(new Scrollable { Content = body }, true)) { ScaleHeight = true },
                new TableRow(ButtonRow(save, cancel))
            }
        };
        dialog.ShowModal(this);
    }
}
