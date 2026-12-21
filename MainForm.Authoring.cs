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

        using var dialog = new Dialog { Title = "New Question", ClientSize = new Size(520, 530) };
        var types = new RadioButtonList
        {
            Orientation = Orientation.Vertical,
            DataStore = new[] { "Multiple Choice (Single Select)", "Multiple Choice (Multiple Select)", "Select and Place", "Hotspot / Hot Area", "Fill in the Blank (Dropdown)", "Ordering / Sequencing", "Table / Matrix Completion", "Free Text / Short Answer", "Command-Line Simulation", "Network Topology", "Log Analysis PBQ", "Vulnerability Management Review PBQ", "Reporting and Communication Review PBQ" },
            SelectedIndex = 0
        };
        var create = ActionButton("Create Question", () =>
        {
            var type = types.SelectedIndex switch
            {
                1 => NewQuestionType.MultipleChoice,
                2 => NewQuestionType.SelectAndPlace,
                3 => NewQuestionType.Hotspot,
                4 => NewQuestionType.Dropdown,
                5 => NewQuestionType.Sequencing,
                6 => NewQuestionType.Matrix,
                7 => NewQuestionType.FreeText,
                8 => NewQuestionType.CommandLine,
                9 => NewQuestionType.NetworkTopology,
                10 => NewQuestionType.LogAnalysis,
                11 => NewQuestionType.VulnerabilityReview,
                12 => NewQuestionType.CommunicationReview,
                _ => NewQuestionType.SingleChoice
            };
            var question = current.AddQuestionDraft(setId, caseId, type);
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

}
