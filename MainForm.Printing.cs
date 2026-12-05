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
        using var dialog = new Dialog
        {
            Title = "Print / Export PDF — CertExam Studio", ClientSize = new Size(650, 600),
            MinimumSize = new Size(540, 430), Resizable = true
        };
        var body = new TableLayout { Padding = 12, Spacing = new Size(0, 10) };
        void AddRow(Control control) => body.Rows.Add(new TableRow(new TableCell(control, true)));
        string pdfHint = OperatingSystem.IsWindows()
            ? "Choose Microsoft Print to PDF in the printer dialog to export a PDF."
            : "Choose a PDF destination in the print dialog to export a PDF.";
        AddRow(new Label
        {
            Text = $"Choose a printer from the print preview. {pdfHint} Answers and explanations are excluded by default.",
            Wrap = WrapMode.Word, TextColor = Ink
        });

        var sources = new StackLayout { Padding = 8, Spacing = 4, HorizontalContentAlignment = HorizontalAlignment.Stretch };
        var sourceGroup = new GroupBox { Text = "Practice sets and case studies" };
        AddRow(sourceGroup);

        (string Id, CheckBox Box)[] Sources(string key, string prefix) =>
            current.Entries(key).Where(item => ExamPrintDocument.Id(item).Length > 0)
                .Select(item =>
                {
                    var box = Flag(prefix + ExamDocument.Value(item, "Title", "Untitled"));
                    sources.Items.Add(box);
                    return (ExamPrintDocument.Id(item), box);
                }).ToArray();

        static CheckBox Flag(string label, bool value = true) => new() { Text = label, Checked = value };

        var sets = Sources("PracticeSets", "");
        var cases = Sources("CaseStudies", "Case study: ");
        var others = document.HasOtherQuestions ? Flag("Other questions") : null;
        if (others != null) sources.Items.Add(others);
        if (sources.Items.Count == 0)
            sources.Items.Add(new Label { Text = "No practice sets or case studies." });
        sourceGroup.Content = sources.Items.Count > 3
            ? new Scrollable { Content = sources, Height = 100, Border = BorderType.None, ExpandContentWidth = true }
            : sources;

        var selectedOnly = Flag("Current selected question only", false);
        AddRow(selectedOnly);
        selectedOnly.Enabled = question != null;
        selectedOnly.CheckedChanged += (_, _) =>
        {
            foreach (var source in sets.Concat(cases)) source.Box.Enabled = selectedOnly.Checked != true;
            if (others != null) others.Enabled = selectedOnly.Checked != true;
        };

        var properties = Flag("Exam file properties");
        var description = Flag("Description");
        var sections = Flag("Section list");
        var overview = Flag("Case study overview");
        var scenario = Flag("Case study");
        var questions = Flag("Question");
        var domains = Flag("Question section");
        var exhibits = Flag("Exhibits");
        var answers = Flag("Answer", false);
        var explanation = Flag("Explanation", false);
        AddRow(new GroupBox
        {
            Text = "Output settings",
            Content = new TableLayout
            {
                Padding = 8, Spacing = new Size(12, 6),
                Rows =
                {
                    new TableRow(new TableCell(properties, true), new TableCell(overview, true), new TableCell(domains, true)),
                    new TableRow(description, scenario, answers),
                    new TableRow(sections, questions, explanation),
                    new TableRow(exhibits, null, null)
                }
            }
        });
        AddRow(new Label { Text = "Page footer (text printed at the end of the document):" });
        var footer = new TextBox();
        AddRow(footer);
        var previewButton = ActionButton("Print / Export PDF…", () =>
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
        var cancel = ActionButton("Cancel", dialog.Close);
        dialog.DefaultButton = previewButton;
        dialog.AbortButton = cancel;
        dialog.Content = new TableLayout
        {
            Padding = 6, Spacing = new Size(8, 8),
            Rows =
            {
                new TableRow(new TableCell(body, true)),
                new TableRow(new Panel()) { ScaleHeight = true },
                new TableRow(new TableCell(new TableLayout
                {
                    Spacing = new Size(8, 0),
                    Rows = { new TableRow(new TableCell(null, true), previewButton, cancel) }
                }, true))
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
