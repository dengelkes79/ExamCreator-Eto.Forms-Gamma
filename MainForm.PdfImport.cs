using System;
using System.Linq;
using Eto.Drawing;
using Eto.Forms;

namespace ExamCreator_Eto.Forms;

public sealed partial class MainForm
{
    private readonly Command importPdf = new() { MenuText = "Import PDF Questions…", Enabled = false };

    private async void ImportPdfQuestions()
    {
        if (exam is not { } current) return;
        using var picker = new OpenFileDialog { Title = "Import PDF questions" };
        picker.Filters.Add(new FileFilter("PDF documents", ".pdf"));
        if (picker.ShowDialog(this) != DialogResult.Ok) return;
        string file = picker.FileName;

        using var range = new Dialog { Title = "PDF page range", ClientSize = new Size(400, 170) };
        var first = new TextBox { Text = "1" };
        var last = new TextBox { PlaceholderText = "All remaining pages" };
        var group = new CheckBox { Text = "Group by PDF headings" };
        bool accepted = false;
        int startPage = 1, endPage = 0;
        var read = new Button { Text = "Read PDF" };
        var cancel = new Button { Text = "Cancel" };
        read.Click += (_, _) =>
        {
            if (!int.TryParse(first.Text, out startPage) || startPage < 1 ||
                (!string.IsNullOrWhiteSpace(last.Text) && (!int.TryParse(last.Text, out endPage) || endPage < startPage)))
            {
                MessageBox.Show(range, "Enter a valid first and last PDF page.");
                return;
            }
            if (string.IsNullOrWhiteSpace(last.Text)) endPage = 0;
            accepted = true;
            range.Close();
        };
        cancel.Click += (_, _) => range.Close();
        range.DefaultButton = read;
        range.AbortButton = cancel;
        var fields = new DynamicLayout { Padding = new Padding(12), Spacing = new Size(8, 8) };
        fields.AddRow(new Label { Text = "First page" }, first);
        fields.AddRow(new Label { Text = "Last page" }, last);
        fields.AddRow(group);
        fields.AddRow(null, cancel, read);
        range.Content = fields;
        range.ShowModal(this);
        if (!accepted) return;

        string? destination = selected is { Data: { } data } node
            ? ExamDocument.Value(data, node.Kind == "Practice Set" ? "Id" : "PracticeSetId") : null;
        importPdf.Enabled = false;
        status.Text = "Reading PDF questions…";
        try
        {
            var imported = await PdfExamImport.ReadAsync(file, startPage, endPage);
            if (!ReferenceEquals(exam, current) || closingWorkspace) return;
            if (imported.Questions.Count == 0)
            {
                MessageBox.Show(this, "No numbered questions were found. Scanned PDFs need a text layer.", "PDF import");
                return;
            }
            var included = ReviewPdfImport(imported);
            if (included.Length == 0 || !ReferenceEquals(exam, current)) return;
            var result = current.ImportPdf(imported, included, file, destination, group.Checked == true);
            ShowExam(current, result.First);
            status.Text = $"Imported {included.Length} PDF questions. {result.Linked} linked to objectives.";
        }
        catch (Exception error)
        {
            if (!closingWorkspace)
                MessageBox.Show(this, error.Message, "Could not import PDF questions", MessageBoxButtons.OK, MessageBoxType.Warning);
        }
        finally
        {
            if (!closingWorkspace)
            {
                importPdf.Enabled = exam != null;
                if (status.Text == "Reading PDF questions…") status.Text = "PDF import finished.";
            }
        }
    }

    private PdfExamImport.Question[] ReviewPdfImport(PdfExamImport source)
    {
        using var dialog = new Dialog { Title = "Review PDF questions", ClientSize = new Size(1000, 590) };
        var rows = source.Questions.Select(question => new object[]
        {
            true, question.Number.ToString(), question.Page.ToString(), question.PracticeSet ?? "",
            question.Section, string.Join(" ", question.Stem.Select(part => part.Text).Where(text => text != null)),
            string.Join(" ", question.Warnings)
        }).ToArray();
        var grid = new GridView { DataStore = rows };
        grid.Columns.Add(new GridColumn { HeaderText = "Import", DataCell = new CheckBoxCell(0), Editable = true, Width = 65 });
        grid.Columns.Add(new GridColumn { HeaderText = "Question", DataCell = new TextBoxCell(1), Width = 85 });
        grid.Columns.Add(new GridColumn { HeaderText = "PDF page", DataCell = new TextBoxCell(2), Width = 75 });
        grid.Columns.Add(new GridColumn { HeaderText = "Practice set", DataCell = new TextBoxCell(3), Width = 120 });
        grid.Columns.Add(new GridColumn { HeaderText = "Objective", DataCell = new TextBoxCell(4), Width = 175 });
        grid.Columns.Add(new GridColumn { HeaderText = "Question text", DataCell = new TextBoxCell(5), Width = 250 });
        grid.Columns.Add(new GridColumn { HeaderText = "Review notes", DataCell = new TextBoxCell(6), Width = 220 });
        var details = new TextArea { ReadOnly = true, Height = 130 };
        grid.SelectionChanged += (_, _) =>
        {
            int index = grid.SelectedRow;
            if (index < 0) { details.Text = ""; return; }
            var question = source.Questions[index];
            details.Text = string.Join(Environment.NewLine, question.Stem.Select(part => part.Text ?? "[Image]")
                .Concat(question.Choices.Select(choice => $"{choice.Key}. " +
                    string.Join(" ", choice.Value.Select(part => part.Text ?? "[Image]"))))
                .Concat(question.Warnings));
        };
        var selectAll = new Button { Text = "Select &All", AlwaysShowMnemonic = true };
        var clear = new Button { Text = "Cl&ear Selection", AlwaysShowMnemonic = true };
        var import = new Button { Text = "&Import Selection", AlwaysShowMnemonic = true };
        var cancel = new Button { Text = "&Cancel", AlwaysShowMnemonic = true };
        bool accepted = false;
        void UpdateImport() => import.Enabled = rows.Any(row => row[0] is true);
        void SetIncluded(bool included)
        {
            foreach (var row in rows) row[0] = included;
            grid.ReloadData(Enumerable.Range(0, rows.Length));
            UpdateImport();
        }
        selectAll.Click += (_, _) => SetIncluded(true);
        clear.Click += (_, _) => SetIncluded(false);
        grid.CellEdited += (_, _) => UpdateImport();
        UpdateImport();
        import.Click += (_, _) =>
        {
            if (!rows.Any(row => row[0] is true)) return;
            accepted = true;
            dialog.Close();
        };
        cancel.Click += (_, _) => dialog.Close();
        dialog.DefaultButton = import;
        dialog.AbortButton = cancel;
        var actions = new StackLayout
        {
            Orientation = Orientation.Horizontal, HorizontalContentAlignment = HorizontalAlignment.Left,
            Spacing = 8, Items = { selectAll, clear, import, cancel }
        };
        var layout = new DynamicLayout { Padding = new Padding(12), Spacing = new Size(8, 8) };
        layout.Add(grid, yscale: true);
        layout.AddRow(details);
        layout.AddRow(actions);
        dialog.Content = layout;
        dialog.ShowModal(this);
        return accepted ? source.Questions.Where((_, index) => rows[index][0] is true).ToArray() : [];
    }
}
