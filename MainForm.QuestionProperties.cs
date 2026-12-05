using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using Eto.Drawing;
using Eto.Forms;

namespace ExamCreator_Eto.Forms;

public sealed partial class MainForm
{
    private Control CreateQuestionProperties(ExamDocument current, ExamNode node, JsonObject question)
    {
        var info = Details(("Question", node.Name));
        var body = (StackLayout)info.Content;

        void AddProperty(string title, Control control)
        {
            body.Items.Add(Heading(title));
            body.Items.Add(control);
        }

        void ApplyProperty(string key, JsonNode? value)
        {
            current.SetQuestionProperty(question, key, value);
            RefreshExamTitle();
            InvalidateQuestionPreview();
        }

        if (ExamDocument.HasChoiceAnswers(question))
        {
            bool multiple = ExamDocument.Flag(question, "MultipleSelect");
            int count = ExamDocument.ChoiceCount(question);
            var type = new DropDown { DataStore = new[] { "Single select", "Multiple select" }, SelectedIndex = multiple ? 1 : 0 };
            type.SelectedIndexChanged += (_, _) =>
            {
                if (type.SelectedIndex < 0) return;
                current.ConfigureChoiceAnswers(question, count, type.SelectedIndex == 1);
                ShowSelection(node);
                RefreshExamTitle();
            };
            AddProperty("Answer Type", type);

            var shuffle = new CheckBox { Text = "Shuffle choices", Checked = question["Shuffle"] == null || ExamDocument.Flag(question, "Shuffle") };
            shuffle.CheckedChanged += (_, _) => ApplyProperty("Shuffle", JsonValue.Create(shuffle.Checked == true));
            body.Items.Add(shuffle);

            char last = (char)('A' + Math.Min(count, 26) - 1);
            AddProperty("Last choice letter", new Label { Text = last.ToString() });
            var choiceCounts = Enumerable.Range(2, Math.Max(26, count) - 1).Select(value => value.ToString()).ToArray();
            var countPicker = new DropDown { DataStore = choiceCounts, SelectedIndex = count - 2 };
            bool restoringCount = false;
            countPicker.SelectedIndexChanged += (_, _) =>
            {
                if (restoringCount || countPicker.SelectedIndex < 0) return;
                int requested = countPicker.SelectedIndex + 2;
                if (requested < count && WouldRemoveAnswers(question, requested) &&
                    MessageBox.Show(properties.ParentWindow ?? this, "Remove the answer choices beyond the new count?",
                        "Reduce Number of Choices", MessageBoxButtons.YesNo) != DialogResult.Yes)
                {
                    restoringCount = true;
                    countPicker.SelectedIndex = count - 2;
                    restoringCount = false;
                    return;
                }
                current.ConfigureChoiceAnswers(question, requested, multiple);
                ShowSelection(node);
                RefreshExamTitle();
            };
            AddProperty("Number of choices", countPicker);
        }
        else AddProperty("Answer Type", new Label { Text = ExamDocument.AnswerType(question) });

        int complexity = question["Complexity"] is JsonValue value && value.TryGetValue<int>(out int saved)
            ? Math.Clamp(saved, 1, 10) : 5;
        var complexityPicker = new NumericStepper { MinValue = 1, MaxValue = 10, DecimalPlaces = 0, Value = complexity };
        complexityPicker.ValueChanged += (_, _) => ApplyProperty("Complexity", JsonValue.Create((int)complexityPicker.Value));
        AddProperty("Complexity (1–10)", complexityPicker);

        var studies = current.Entries("CaseStudies");
        string linkedId = ExamDocument.Value(question, "CaseStudyId");
        int studyIndex = Array.FindIndex(studies, study => ExamDocument.Value(study, "Id") == linkedId && linkedId.Length > 0);
        var casePicker = new DropDown
        {
            DataStore = studies.Select(study => ExamDocument.Value(study, "Title", "Case Study")).Prepend("(none)").ToArray(),
            SelectedIndex = studyIndex + 1
        };
        casePicker.SelectedIndexChanged += (_, _) =>
        {
            if (casePicker.SelectedIndex < 0) return;
            string? id = casePicker.SelectedIndex == 0 ? null : ExamDocument.Value(studies[casePicker.SelectedIndex - 1], "Id");
            current.SetQuestionProperty(question, "CaseStudyId", JsonValue.Create(id));
            ShowExam(current, question);
        };
        AddProperty("Linked Case Study", casePicker);

        var ids = ExamDocument.AssignedObjectives(question);
        var assigned = current.Objectives.Where(objective => ids.Contains(ExamDocument.Value(objective, "Id")))
            .Select(ExamDocument.ObjectiveLabel);
        AddProperty("Assigned objectives", new Label { Text = string.Join(Environment.NewLine, assigned.DefaultIfEmpty("(none)")), Wrap = WrapMode.Word });
        body.Items.Add(ActionButton("Assign Exam Objectives…", () =>
        {
            AssignObjectives(current, question);
            properties.Content = CreateQuestionProperties(current, node, question);
        }));
        body.Items.Add(ActionButton("Manage Sections / Objectives…", () =>
        {
            EditObjectiveCatalog(current, owner: properties.ParentWindow);
            properties.Content = CreateQuestionProperties(current, node, question);
        }));

        AddProperty("Exhibits", CreateQuestionExhibits(current, question));
        return info;
    }

    private static bool WouldRemoveAnswers(JsonObject question, int count) =>
        new[] { "Choices", "ChoiceRich" }.Any(key => (question[key] as JsonArray)?.Skip(count)
            .Any(value => !string.IsNullOrWhiteSpace((string?)value)) == true) ||
        (question["Correct"] as JsonArray)?.OfType<JsonValue>()
            .Any(value => value.TryGetValue<int>(out int index) && index >= count) == true;

    private Control CreateQuestionExhibits(ExamDocument current, JsonObject question)
    {
        var section = new Panel();
        void Refresh()
        {
            var entries = ExamDocument.QuestionExhibits(question);
            var items = new StackLayout { Spacing = 5, HorizontalContentAlignment = HorizontalAlignment.Stretch };
            if (entries.Length == 0) items.Items.Add(new Label { Text = "(none)" });
            foreach (var exhibit in entries)
            {
                string name = ExamDocument.Value(exhibit, "Name", "Exhibit");
                items.Items.Add(ActionButton(name, () => ViewQuestionExhibit(exhibit, properties.ParentWindow ?? this)));
                items.Items.Add(ActionButton("Remove " + name, () =>
                {
                    if (MessageBox.Show(properties.ParentWindow ?? this, $"Remove “{name}” from this question?",
                        "Remove Exhibit", MessageBoxButtons.YesNo) != DialogResult.Yes) return;
                    current.RemoveQuestionExhibit(question, exhibit);
                    Refresh();
                }));
            }
            items.Items.Add(ActionButton("Attach Image…", () =>
            {
                if (AttachQuestionImage(current, question)) Refresh();
            }));
            section.Content = items;
            RefreshExamTitle();
            InvalidateQuestionPreview();
        }

        Refresh();
        return section;
    }

    private bool AttachQuestionImage(ExamDocument current, JsonObject question)
    {
        var owner = properties.ParentWindow ?? this;
        using var picker = new OpenFileDialog { Title = "Attach Image Exhibit" };
        picker.Filters.Add(new FileFilter("Images", ".png", ".jpg", ".jpeg", ".gif", ".bmp"));
        if (picker.ShowDialog(owner) != DialogResult.Ok) return false;
        try
        {
            using var file = File.OpenRead(picker.FileName);
            if (file.Length is <= 0 or > 16 * 1024 * 1024)
                throw new InvalidDataException("Choose an image up to 16 MB.");
            var bytes = new byte[(int)file.Length];
            file.ReadExactly(bytes);
            var signature = bytes.AsSpan();
            string mediaType = signature.StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }) ? "image/png" :
                signature.StartsWith(new byte[] { 255, 216, 255 }) ? "image/jpeg" :
                signature.StartsWith("GIF87a"u8) || signature.StartsWith("GIF89a"u8) ? "image/gif" :
                signature.StartsWith("BM"u8) ? "image/bmp" :
                throw new InvalidDataException("Choose a PNG, JPEG, GIF, or BMP image.");
            current.AddQuestionExhibit(question, Path.GetFileName(picker.FileName), mediaType, bytes);
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            MessageBox.Show(owner, error.Message, "Could Not Attach Image");
            return false;
        }
    }

    private static void ViewQuestionExhibit(JsonObject exhibit, Window owner)
    {
        try
        {
            using var stream = new MemoryStream(Convert.FromBase64String(ExamDocument.Value(exhibit, "Content")));
            using var image = new Bitmap(stream);
            double scale = Math.Min(1, Math.Min(740.0 / image.Width, 520.0 / image.Height));
            int width = Math.Max(1, (int)(image.Width * scale));
            int height = Math.Max(1, (int)(image.Height * scale));
            using var scaled = scale < 1 ? new Bitmap(image, width, height) : null;
            using var dialog = new Dialog
            {
                Title = ExamDocument.Value(exhibit, "Name", "Exhibit"),
                ClientSize = new Size(Math.Max(260, width + 24), height + 66)
            };
            var close = ActionButton("Close", dialog.Close);
            dialog.AbortButton = close;
            dialog.Content = new StackLayout
            {
                Padding = 12, Spacing = 8, HorizontalContentAlignment = HorizontalAlignment.Center,
                Items = { new ImageView { Image = scaled ?? image }, close }
            };
            dialog.ShowModal(owner);
        }
        catch (Exception error)
        {
            MessageBox.Show(owner, error.Message, "Could Not Open Exhibit");
        }
    }

    private void InvalidateQuestionPreview()
    {
        ReleaseStudentPreview();
        LoadPreview();
    }

    private Control WithStudentPreviewActions(JsonObject question, Control preview)
    {
        var reset = ActionButton("Reset Question", InvalidateQuestionPreview);
        var exhibits = ExamDocument.QuestionExhibits(question);
        Control? exhibitList = null;
        if (exhibits.Length > 0)
        {
            var buttons = new StackLayout { Spacing = 6, Orientation = Orientation.Horizontal,
                VerticalContentAlignment = VerticalAlignment.Center };
            buttons.Items.Add(Heading("Exhibits"));
            foreach (var exhibit in exhibits)
                buttons.Items.Add(ActionButton(ExamDocument.Value(exhibit, "Name", "Exhibit"), () => ViewQuestionExhibit(exhibit, this)));
            exhibitList = new Scrollable { Content = buttons, Border = BorderType.None, Height = 42 };
        }
        var actions = new TableLayout
        {
            Padding = new Padding(8, 4), Spacing = new Size(8, 0),
            Rows = { new TableRow(reset, new TableCell(exhibitList, true)) }
        };
        return new TableLayout
        {
            Rows = { new TableRow(new TableCell(actions, true)),
                new TableRow(new TableCell(preview, true)) { ScaleHeight = true } }
        };
    }
}
