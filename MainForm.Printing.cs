using System;
using System.Linq;
using Eto.Drawing;
using Eto.Forms;

namespace ExamCreator_Eto.Forms;

public sealed partial class MainForm
{
    private readonly Command printExam = new() { MenuText = "Print / Export PDF…", Enabled = false };

    private void PrintExam()
    {
        if (exam is not { } current) return;
        var document = new ExamPrintDocument(current);
        var question = selected is { Kind: "Question" } node ? node.Data : null;
        using var dialog = new Dialog { Title = "Print / Export PDF", ClientSize = new Size(640, 615) };
        var body = new StackLayout { Padding = 12, Spacing = 7, HorizontalContentAlignment = HorizontalAlignment.Stretch };
        body.Items.Add(Heading("Practice sets and case studies"));
        (string Id, CheckBox Box)[] Sources(string key, string prefix) =>
            current.Entries(key).Where(item => ExamPrintDocument.Id(item).Length > 0)
                .Select(item => (ExamPrintDocument.Id(item), Flag(prefix + ExamDocument.Value(item, "Title", "Untitled")))).ToArray();

        CheckBox Flag(string label, bool value = true)
        {
            var check = new CheckBox { Text = label, Checked = value };
            body.Items.Add(check);
            return check;
        }

        var sets = Sources("PracticeSets", "");
        var cases = Sources("CaseStudies", "Case study: ");
        var others = document.HasOtherQuestions ? Flag("Other questions") : null;
        var selectedOnly = Flag("Current selected question only", false);
        selectedOnly.Enabled = question != null;
        selectedOnly.CheckedChanged += (_, _) =>
        {
            foreach (var source in sets.Concat(cases)) source.Box.Enabled = selectedOnly.Checked != true;
            if (others != null) others.Enabled = selectedOnly.Checked != true;
        };
        body.Items.Add(Heading("Output settings"));
        var properties = Flag("Exam properties");
        var description = Flag("Exam description");
        var sections = Flag("Section list");
        var overview = Flag("Case study overview");
        var scenario = Flag("Case study scenario");
        var questions = Flag("Question prompts and choices");
        var domains = Flag("Question sections");
        var exhibits = Flag("Exhibits");
        var answers = Flag("Answer key", false);
        var explanation = Flag("Explanations", false);
        body.Items.Add(Heading("Footer text"));
        var footer = new TextBox();
        body.Items.Add(footer);
        var previewButton = ActionButton("Open Print Preview", () =>
        {
            var options = new ExamPrintOptions
            {
                SelectedQuestion = selectedOnly.Checked == true ? question : null,
                OtherQuestions = others?.Checked == true,
                Properties = properties.Checked == true,
                Description = description.Checked == true,
                Sections = sections.Checked == true,
                CaseOverview = overview.Checked == true,
                CaseScenario = scenario.Checked == true,
                Questions = questions.Checked == true,
                QuestionSections = domains.Checked == true,
                Exhibits = exhibits.Checked == true,
                Answers = answers.Checked == true,
                Explanation = explanation.Checked == true,
                Footer = footer.Text
            };
            options.Sets.UnionWith(sets.Where(source => source.Box.Checked == true).Select(source => source.Id));
            options.Cases.UnionWith(cases.Where(source => source.Box.Checked == true).Select(source => source.Id));
            try { ShowPrintPreview(dialog, document.Build(options)); }
            catch (Exception error) { MessageBox.Show(dialog, error.Message, "Could Not Prepare Print Preview"); }
        });
        var cancel = ActionButton("Close", dialog.Close);
        dialog.AbortButton = cancel;
        dialog.Content = new TableLayout
        {
            Padding = 8, Spacing = new Size(0, 8),
            Rows =
            {
                new TableRow(new TableCell(new Scrollable { Content = body }, true)) { ScaleHeight = true },
                new TableRow(ButtonRow(previewButton, cancel))
            }
        };
        dialog.ShowModal(this);
    }

    private static void ShowPrintPreview(Window owner, string html)
    {
        using var dialog = new Dialog { Title = "Print Preview", ClientSize = new Size(880, 690) };
        var print = new Button { Text = "Print / Export PDF…", Enabled = false };
        var close = ActionButton("Close", dialog.Close);
        var browser = CreateHtmlView(html, onEdit: null, out var dispose, ready =>
        {
            print.Enabled = true;
            print.Click += (_, _) =>
            {
                try { ready(); }
                catch (Exception error) { MessageBox.Show(dialog, error.Message, "Could Not Print"); }
            };
        });
        dialog.AbortButton = close;
        dialog.Content = new TableLayout
        {
            Padding = 8, Spacing = new Size(0, 8),
            Rows =
            {
                new TableRow(ButtonRow(print, close)),
                new TableRow(new TableCell(browser, true)) { ScaleHeight = true }
            }
        };
        try { dialog.ShowModal(owner); }
        finally
        {
            dialog.Content = null;
            dispose();
        }
    }
}
