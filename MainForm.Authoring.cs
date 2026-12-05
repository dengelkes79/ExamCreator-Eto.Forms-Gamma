using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Eto.Drawing;
using Eto.Forms;

namespace ExamCreator_Eto.Forms;

public sealed partial class MainForm
{
    private int examSequence;

    private void NewExam()
    {
        if (!CanDiscardChanges()) return;
        var created = ExamDocument.CreateStandard($"Exam{++examSequence}");
        ShowExam(created, expandPracticeSets: true);
        status.Text = "Standard exam created (not yet saved)";
    }

    private Control CreateExamProperties(ExamDocument current)
    {
        var fields = new StackLayout { Padding = 14, Spacing = 6, HorizontalContentAlignment = HorizontalAlignment.Stretch };
        fields.Items.Add(new Label { Text = "Exam Properties", TextColor = Purple, Font = SystemFonts.Bold(17) });

        void Update(string key, JsonValue value)
        {
            current.SetProperty(key, value);
            RefreshExamTitle();
        }

        void AddField(string label, string key)
        {
            var input = new TextBox { Text = current.Property(key) };
            input.TextChanged += (_, _) => Update(key, JsonValue.Create(input.Text)!);
            fields.Items.Add(new Label { Text = label });
            fields.Items.Add(input);
        }

        AddField("Title", "Title");
        AddField("Exam Number", "Number");
        AddField("File Version", "Version");
        AddField("Passing Score", "PassingScore");
        AddField("Time Limit (minutes)", "TimeLimit");
        var templates = new List<(string Key, string Name)>
        {
            ("automatic", "Automatic"), ("general", "General certification"),
            ("comptia", "CompTIA"), ("microsoft", "Microsoft")
        };
        string currentTemplate = current.Property("ExamTemplate", "automatic");
        int templateIndex = templates.FindIndex(template =>
            string.Equals(template.Key, currentTemplate, StringComparison.OrdinalIgnoreCase));
        if (templateIndex < 0)
        {
            templateIndex = templates.Count;
            templates.Add((currentTemplate, currentTemplate));
        }
        var templatePicker = new DropDown
        {
            DataStore = templates.Select(template => template.Name).ToArray(), SelectedIndex = templateIndex
        };
        templatePicker.SelectedIndexChanged += (_, _) =>
        {
            if (templatePicker.SelectedIndex >= 0)
                Update("ExamTemplate", JsonValue.Create(templates[templatePicker.SelectedIndex].Key)!);
        };
        fields.Items.Add(new Label { Text = "Reporting Template" });
        fields.Items.Add(templatePicker);

        var showDescription = new CheckBox { Text = "Show description before the exam", Checked = current.ShowsDescription };
        showDescription.CheckedChanged += (_, _) =>
            Update("ShowDescription", JsonValue.Create(showDescription.Checked == true)!);
        fields.Items.Add(showDescription);

        var description = new TextArea { Text = current.Property("Description"), Height = 155 };
        description.TextChanged += (_, _) => Update("Description", JsonValue.Create(description.Text)!);
        fields.Items.Add(new Label { Text = "Description" });
        fields.Items.Add(description);

        return new TabControl
        {
            Pages =
            {
                new TabPage { Text = "Properties", Content = new Scrollable { Content = fields } },
                new TabPage { Text = "Sections", Content = CreateSectionsEditor(current) }
            }
        };
    }

    private void AddCaseStudy()
    {
        if (exam is not { } current) return;
        using var dialog = new Dialog { Title = "New Case Study", ClientSize = new Size(520, 350) };
        var title = new TextBox { Text = "New Case Study" };
        var scenario = new TextArea { Height = 190 };
        var add = new Button { Text = "Create Case Study" };
        var cancel = new Button { Text = "Cancel" };
        dialog.DefaultButton = add;
        dialog.AbortButton = cancel;
        dialog.Content = new StackLayout
        {
            Padding = new Padding(12), Spacing = 8, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Items = { Heading("Title"), title, Heading("Scenario"), scenario,
                new StackLayout { Orientation = Orientation.Horizontal, Spacing = 8, Items = { add, cancel } } }
        };
        cancel.Click += (_, _) => dialog.Close();
        add.Click += (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(title.Text))
            {
                MessageBox.Show(dialog, "Enter a case study title.");
                return;
            }
            var study = current.AddCaseStudy(title.Text, scenario.Text);
            dialog.Close();
            ShowExam(current, study);
        };
        dialog.ShowModal(this);
    }

    private void DeleteSelectedCaseStudy()
    {
        if (exam is not { } current || selected is not { Kind: "Case Study", Data: { } study }) return;
        if (MessageBox.Show(this, "Delete this case study? Its questions will be kept.",
            "Delete Case Study", MessageBoxButtons.YesNo) != DialogResult.Yes) return;
        current.DeleteCaseStudy(study);
        ShowExam(current);
    }

    private void AddQuestion()
    {
        if (exam is not { } current) return;
        string? setId = selected?.Data is { } item ? ExamDocument.Value(item,
            selected.Kind == "Practice Set" ? "Id" : "PracticeSetId") : null;
        string? caseId = selected?.Data is { } caseItem ? ExamDocument.Value(caseItem,
            selected.Kind == "Case Study" ? "Id" : "CaseStudyId") : null;

        using var dialog = new Dialog { Title = "New Question", ClientSize = new Size(410, 180) };
        var types = new RadioButtonList
        {
            Orientation = Orientation.Vertical,
            DataStore = new[] { "Multiple Choice (Single Select)", "Multiple Choice (Multiple Select)" },
            SelectedIndex = 0
        };
        var create = ActionButton("Create Question", () =>
        {
            var question = current.AddChoiceDraft(setId, caseId, types.SelectedIndex == 1);
            dialog.Close();
            ShowExam(current, question);
            status.Text = "Question added (not yet saved)";
        });
        var cancel = ActionButton("Cancel", dialog.Close);
        dialog.DefaultButton = create;
        dialog.AbortButton = cancel;
        dialog.Content = new StackLayout
        {
            Padding = 14, Spacing = 10, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Items = { Heading("Choose a question type"), types, ButtonRow(create, cancel) }
        };
        dialog.ShowModal(explorer.ParentWindow ?? this);
    }

    private Control? CreateChoicePreview(JsonObject question)
    {
        string type = ExamDocument.AnswerType(question);
        if (type is not ("Single select" or "Multiple select") ||
            question["Choices"] is not JsonArray choices || choices.Count == 0) return null;
        bool multiple = type == "Multiple select";
        var key = (question["Correct"] as JsonArray)?.Select(value => (int?)value).ToHashSet() ?? [];
        var result = new Label { Wrap = WrapMode.Word };
        var explanation = new Label { Wrap = WrapMode.Word, Visible = false };
        var options = new List<CheckBox>();
        var body = new StackLayout { Padding = 16, Spacing = 8, HorizontalContentAlignment = HorizontalAlignment.Stretch };
        body.Items.Add(Heading("Student Preview"));
        body.Items.Add(new Label { Text = ExamDocument.Value(question, "Stem"), Wrap = WrapMode.Word });
        body.Items.Add(new Label { Text = multiple ? "Select all that apply." : "Select one answer." });
        var order = Enumerable.Range(0, choices.Count).ToArray();
        if (question["Shuffle"] == null || ExamDocument.Flag(question, "Shuffle")) Random.Shared.Shuffle(order);
        for (int i = 0; i < order.Length; i++)
        {
            var option = new CheckBox { Text = $"{(char)('A' + i)}. {(string?)choices[order[i]]}" };
            options.Add(option);
            body.Items.Add(option);
            option.CheckedChanged += (_, _) =>
            {
                if (option.Checked == true && !multiple)
                    foreach (var other in options.Where(other => other != option)) other.Checked = false;
            };
        }

        var reveal = new Button { Text = "Show Answer" };
        reveal.Click += (_, _) =>
        {
            bool show = !explanation.Visible;
            explanation.Visible = show;
            result.Text = show
                ? "Correct answer: " + string.Join(", ", Enumerable.Range(0, order.Length).Where(index => key.Contains(order[index])).Select(index => (char)('A' + index)))
                : "";
            explanation.Text = show ? ExamDocument.Value(question, "Explanation") : "";
            reveal.Text = show ? "Hide Answer" : "Show Answer";
        };
        body.Items.Add(reveal);
        body.Items.Add(result);
        body.Items.Add(explanation);
        return new Scrollable { Content = body };
    }
}
