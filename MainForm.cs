using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using Eto.Drawing;
using Eto.Forms;

namespace ExamCreator_Eto.Forms;

public sealed partial class MainForm : Form
{
    private static readonly Color Purple = Color.FromRgb(0x30206e);
    private static readonly Color Lavender = Color.FromRgb(0xe9e1f9);
    private static readonly Color Surface = Color.FromRgb(0xf5f1fb);
    private static readonly Color Ink = Color.FromRgb(0x242037);
    private readonly TreeGridView explorer = new() { ShowHeader = false };
    private readonly Panel properties = new() { BackgroundColor = Colors.White };
    private readonly Panel questionView = new() { BackgroundColor = Colors.White };
    private readonly Panel candidateView = new() { BackgroundColor = Colors.White };
    private readonly Label status = new() { Text = "Ready" };
    private readonly Label selectionScope = new() { Visible = false };
    private readonly Panel editorHost = new();
    private readonly Panel explorerHost = new();
    private readonly Label questionCount = new() { Text = "Questions: 0" };
    private readonly TabControl tabs = new();
    private readonly Command closeExam = new() { MenuText = "Close Exam", Enabled = false };
    private readonly Command saveCopy = new() { MenuText = "Save Exam Copy...", Enabled = false };
    private readonly Command addChoice = new() { MenuText = "Add Question...", Enabled = false };
    private readonly Command addCase = new() { MenuText = "New Case Study...", Enabled = false };
    private readonly Command deleteCase = new() { MenuText = "Delete Case Study...", Enabled = false };
    private readonly Command preview = new() { MenuText = "Preview", Enabled = false };
    private readonly Control welcome;
    private readonly TextBox questionSearch = new() { PlaceholderText = "Find a question", Enabled = false };
    private readonly Command addPracticeSet = new() { MenuText = "Add Practice Set", Enabled = false };
    private readonly Command moveUp = new() { MenuText = "Move up", Enabled = false };
    private readonly Command moveDown = new() { MenuText = "Move down", Enabled = false };
    private readonly Command findNext = new() { MenuText = "Find next", Enabled = false };
    private ExamNode? examRoot;
    private ExamDocument? exam;
    private ExamNode? selected;
    private bool previewLoaded;

    private sealed class ExamNode(string text, JsonObject? data = null, string kind = "Exam") : TreeGridItem(text)
    {
        internal JsonObject? Data { get; } = data;
        internal string Kind { get; } = kind;
        internal string Name { get; } = text;
    }

    public MainForm()
    {
        Title = "CertExam Studio 2.0";
        ClientSize = new Size(1180, 780);
        MinimumSize = new Size(820, 530);
        BackgroundColor = Surface;

        var create = new Command { MenuText = "New Exam...", Shortcut = Application.Instance.CommonModifier | Keys.N };
        create.Executed += (_, _) => NewExam();
        addCase.Executed += (_, _) => AddCaseStudy();
        deleteCase.Executed += (_, _) => DeleteSelectedCaseStudy();
        addChoice.Executed += (_, _) => AddQuestion();
        var open = new Command { MenuText = "Open Exam...", Shortcut = Application.Instance.CommonModifier | Keys.O };
        open.Executed += (_, _) => OpenExam();
        closeExam.Executed += (_, _) => { if (CanDiscardChanges()) ClearExam(); };
        ConfigureFileCommands();
        importPdf.Executed += (_, _) => ImportPdfQuestions();
        Closed += (_, _) =>
        {
            ReleaseQuestionBrowser();
            ReleaseStudentPreview();
        };
        Closing += (_, eventArgs) =>
        {
            if (!CanDiscardChanges())
            {
                eventArgs.Cancel = true;
                return;
            }
            closingWorkspace = true;
        };
        var exit = new Command { MenuText = "Exit" };
        exit.Executed += (_, _) => Close();
        preview.Executed += (_, _) => tabs.SelectedIndex = 1;
        var about = new Command { MenuText = "About CertExam Studio" };
        about.Executed += (_, _) => MessageBox.Show(this, "CertExam Studio 2.0 · Gamma");
        welcome = CreateWelcome(create);
        explorerHost.Content = CreateExplorer();

        explorer.Columns.Add(new GridColumn { DataCell = new TextBoxCell(0), AutoSize = true, Expand = true });
        ConfigureExplorerContextMenu();
        explorer.SelectedItemChanged += (_, _) => ShowSelection(explorer.SelectedItem as ExamNode);
        explorer.CellDoubleClick += (_, args) =>
        {
            if (exam is not { } current || args.Item is not ExamNode { Kind: "Exam" } root) return;
            int page = (editorHost.Content as TabControl)?.SelectedIndex ?? 0;
            EditObjectiveCatalog(current, owner: explorer.ParentWindow);
            ShowSelection(root);
            if (editorHost.Content is TabControl examTabs)
                examTabs.SelectedIndex = page;
        };
        tabs.Pages.Add(new TabPage { Text = "Question and Answer", Content = questionView });
        tabs.Pages.Add(new TabPage { Text = "Student Preview", Content = candidateView });
        tabs.SelectedIndexChanged += (_, _) => LoadPreview();
        Content = CreateDockingWorkspace(create, open, exit, about);
        ClearExam();
    }

    private static Label Heading(string text) => new() { Text = text, TextColor = Purple, Font = SystemFonts.Bold() };

    private Control CreateExamToolbar(Command open)
    {
        var tools = new StackLayout
        {
            Orientation = Orientation.Horizontal,
            VerticalContentAlignment = VerticalAlignment.Center,
            Spacing = 5,
            Items =
            {
                ToolbarIcon(open, graphics =>
                {
                    graphics.DrawLines(Ink, [new(2, 15.5f), new(2, 4.5f), new(7, 4.5f),
                        new(9, 6.5f), new(16, 6.5f), new(16, 8.5f)]);
                    graphics.DrawLines(Ink, [new(2, 15.5f), new(15.5f, 15.5f), new(18, 8.5f),
                        new(5, 8.5f), new(2, 15.5f)]);
                }),
                ToolbarIcon(saveExam, graphics =>
                {
                    graphics.DrawLines(Ink, [new(4, 2.5f), new(13, 2.5f), new(15.5f, 5),
                        new(15.5f, 17.5f), new(4, 17.5f), new(4, 2.5f)]);
                    graphics.DrawRectangle(Ink, 6.5f, 2.5f, 6, 5);
                    graphics.DrawRectangle(Ink, 6.5f, 11.5f, 6.5f, 6);
                }),
                ToolbarIcon(printExam, graphics =>
                {
                    graphics.DrawRectangle(Ink, 5.5f, 2.5f, 9, 4.5f);
                    graphics.DrawLines(Ink, [new(5.5f, 15), new(2.5f, 15), new(2.5f, 7),
                        new(17.5f, 7), new(17.5f, 15), new(14.5f, 15)]);
                    graphics.DrawRectangle(Ink, 5.5f, 12, 9, 5.5f);
                    graphics.DrawLine(Ink, 14, 9.5f, 15.5f, 9.5f);
                }),
                new Panel { Width = 1, Height = 24, BackgroundColor = Color.FromRgb(0xe2ddeb) },
                new Button { Command = addCase, Text = "+ Case Study", Height = 30 }
            }
        };
        return new Panel
        {
            BackgroundColor = Color.FromRgb(0xfdfcfe), Padding = new Padding(14, 5),
            Content = tools
        };
    }

    private static Button ToolbarIcon(Command command, Action<Graphics> draw)
    {
        var image = new Bitmap(20, 20, PixelFormat.Format32bppRgba);
        using (var graphics = new Graphics(image))
            draw(graphics);
        return new Button
        {
            Command = command, Text = string.Empty, Image = image, ImagePosition = ButtonImagePosition.Overlay,
            ToolTip = command.MenuText.TrimEnd('.'), Width = 34, Height = 30
        };
    }

    private static Button ToolbarButton(string text, Command command)
    {
        var button = new Button { Command = command, Height = 34 };
        button.Text = text;
        return button;
    }

    private static Control CreateWelcome(Command create)
    {
        var button = ToolbarButton("+ Create Standard Exam", create);
#if ETO_WPF
        button.BackgroundColor = Color.FromRgb(0x408e85);
        button.TextColor = Colors.White;
#endif
        var center = new StackLayout
        {
            Spacing = 14, HorizontalContentAlignment = HorizontalAlignment.Center,
            Items =
            {
                new Label { Text = "CertExam Studio", Font = SystemFonts.Bold(25), TextColor = Purple },
                new Label { Text = "Create or open an exam to begin authoring.", TextColor = Ink },
                button
            }
        };
        return Card(new TableLayout
        {
            Rows =
            {
                new TableRow(null, null, null) { ScaleHeight = true },
                new TableRow(new TableCell(null, true), new TableCell(center), new TableCell(null, true)),
                new TableRow(null, null, null) { ScaleHeight = true }
            }
        });
    }

    private Control CreateExplorer()
    {
        addPracticeSet.Executed += (_, _) => AddPracticeSet();
        moveUp.Executed += (_, _) => MoveExplorerItem(-1);
        moveDown.Executed += (_, _) => MoveExplorerItem(1);
        findNext.Executed += (_, _) => FindNextQuestion();
        questionSearch.TextChanged += (_, _) => UpdateExplorerCommands();
        questionSearch.KeyDown += (_, args) =>
        {
            if (args.KeyData != Keys.Enter || !findNext.Enabled) return;
            findNext.Execute();
            args.Handled = true;
        };

        return new TableLayout
        {
            Padding = new Padding(10, 7),
            Spacing = new Size(4, 5),
            Rows =
            {
                new TableRow(new StackLayout
                {
                    Orientation = Orientation.Horizontal, Spacing = 4,
                    Items =
                    {
                        ToolbarIcon(addPracticeSet, graphics =>
                        {
                            graphics.DrawLines(Ink, [new(3, 15), new(3, 5), new(7, 5), new(9, 7),
                                new(17, 7), new(17, 15), new(3, 15)]);
                            graphics.DrawLine(Ink, 8, 11, 13, 11);
                            graphics.DrawLine(Ink, 10.5f, 8.5f, 10.5f, 13.5f);
                        }),
                        ToolbarIcon(addChoice, graphics =>
                        {
                            graphics.DrawLines(Ink, [new(5, 2.5f), new(11, 2.5f), new(15, 6.5f),
                                new(15, 17.5f), new(5, 17.5f), new(5, 2.5f)]);
                            graphics.DrawLines(Ink, [new(11, 2.5f), new(11, 6.5f), new(15, 6.5f)]);
                            graphics.DrawLine(Ink, 7.5f, 11.5f, 12.5f, 11.5f);
                            graphics.DrawLine(Ink, 10, 9, 10, 14);
                        }),
                        new Button { Command = moveUp, Text = "↑", ToolTip = "Move up", Width = 34, Height = 30 },
                        new Button { Command = moveDown, Text = "↓", ToolTip = "Move down", Width = 34, Height = 30 }
                    }
                }),
                new TableRow(new TableCell(new TableLayout
                {
                    Spacing = new Size(4, 0),
                    Rows = { new TableRow(new TableCell(questionSearch, true),
                        new Button { Command = findNext, Text = "Find next", Height = 30 }) }
                }, true)),
                new TableRow(new TableCell(explorer, true)) { ScaleHeight = true }
            }
        };
    }

    private static Panel Card(Control body) => new()
    {
        Padding = 1, BackgroundColor = Color.FromRgb(0xe2ddeb),
        Content = new Panel { BackgroundColor = Colors.White, Content = body }
    };

    private static Panel Section(Control title, Control body) => Card(new TableLayout
    {
        Rows =
        {
            new TableRow(new TableCell(new Panel { BackgroundColor = Lavender, Padding = 10, Content = title }, true)),
            new TableRow(new TableCell(body, true)) { ScaleHeight = true }
        }
    });

    private void OpenExam()
    {
        if (!CanDiscardChanges()) return;
        using var dialog = new OpenFileDialog();
        dialog.Filters.Add(new FileFilter("CertExam Studio exam", ".cesx"));
        if (dialog.ShowDialog(this) != DialogResult.Ok) return;
        try { LoadExam(dialog.FileName); }
        catch (Exception error) { MessageBox.Show(this, error.Message, "Could not open exam"); }
    }

    private bool CanDiscardChanges() => exam?.IsDirty != true ||
        MessageBox.Show(this, "Discard unsaved changes to this exam?", "Unsaved changes",
            MessageBoxButtons.YesNo) == DialogResult.Yes;

    private void SaveExamCopy()
    {
        if (exam is not { } current) return;
        using var dialog = new SaveFileDialog
        {
            FileName = current.Path is { } source ? Path.GetFileNameWithoutExtension(source) + " - Eto copy.cesx" : "New Exam.cesx"
        };
        dialog.Filters.Add(new FileFilter("CertExam Studio exam", ".cesx"));
        if (dialog.ShowDialog(this) != DialogResult.Ok) return;
        string path = dialog.FileName;
        if (!path.EndsWith(".cesx", StringComparison.OrdinalIgnoreCase)) path += ".cesx";
        try
        {
            current.SaveCopy(path);
            RefreshExamTitle();
            status.Text = "Saved copy: " + Path.GetFileName(path);
            RememberRecentExam(path);
        }
        catch (Exception error) { MessageBox.Show(this, error.Message, "Could not save exam copy"); }
    }

    private void RefreshExamTitle()
    {
        if (exam is { } current)
            Title = current.Title + (current.IsDirty ? "*" : "") + " | CertExam Studio";
    }

    private void ClearExam()
    {
        exam = null;
        explorer.DataStore = null;
        importPdf.Enabled = closeExam.Enabled = saveExam.Enabled = saveAs.Enabled = saveCopy.Enabled = printExam.Enabled = addChoice.Enabled = addCase.Enabled = false;
        Title = "CertExam Studio 2.0";
        ShowSelection(null);
        editorHost.Content = welcome;
        examRoot = null;
        explorer.Visible = false;
        questionSearch.Text = "";
        status.Text = "Ready";
        questionCount.Text = "Questions: 0";
    }

    internal void LoadExam(string path)
    {
        string fullPath = Path.GetFullPath(path);
        ShowExam(ExamDocument.Open(fullPath));
        RememberRecentExam(fullPath);
    }

    private void ShowExam(ExamDocument opened, JsonObject? focus = null, bool expandPracticeSets = false)
    {
        var root = new ExamNode(opened.Name) { Expanded = true };
        var questions = opened.Questions;
        var cases = opened.Entries("CaseStudies");
        var sets = opened.Entries("PracticeSets");
        string Id(JsonObject item) => ExamDocument.Value(item, "Id");
        var caseIds = cases.Select(Id).ToHashSet();
        var setIds = sets.Select(Id).ToHashSet();

        void AddGroup(string name, string kind, JsonObject? data, JsonObject[] members)
        {
            var branch = new ExamNode($"{name} ({members.Length})", data, kind);
            branch.Expanded = (expandPracticeSets && kind == "Practice Set") ||
                (focus != null && (data == focus || members.Contains(focus)));
            foreach (var item in members)
            {
                string label = ExamDocument.Value(item, "Name", "Question");
                branch.Children.Add(new ExamNode(label, item, "Question"));
            }
            root.Children.Add(branch);
        }

        string CaseId(JsonObject item) => ExamDocument.Value(item, "CaseStudyId");
        string SetId(JsonObject item) => ExamDocument.Value(item, "PracticeSetId");
        foreach (var set in sets)
            AddGroup(ExamDocument.Value(set, "Title", "Practice set"), "Practice Set", set,
                questions.Where(item => !caseIds.Contains(CaseId(item)) && SetId(item) == Id(set)).ToArray());
        foreach (var study in cases)
            AddGroup(ExamDocument.Value(study, "Title", "Case study"), "Case Study", study,
                questions.Where(item => CaseId(item) == Id(study)).ToArray());
        var other = questions.Where(item => !caseIds.Contains(CaseId(item)) && !setIds.Contains(SetId(item))).ToArray();
        if (other.Length > 0) AddGroup("Other questions", "Practice Set", null, other);

        if (exam != opened)
        {
            questionSearch.Text = "";
            ConfigureAutoSaveTimer();
        }
        exam = opened;
        examRoot = root;
        explorer.Visible = true;
        explorer.DataStore = new TreeGridItemCollection { root };
        var active = focus == null ? root : root.Children.OfType<ExamNode>()
            .SelectMany(branch => branch.Children.OfType<ExamNode>().Prepend(branch)).FirstOrDefault(node => node.Data == focus) ?? root;
        explorer.SelectedItem = active;
        if (!ReferenceEquals(selected, active)) ShowSelection(active);
        RefreshExamTitle();
        importPdf.Enabled = closeExam.Enabled = saveExam.Enabled = saveAs.Enabled = saveCopy.Enabled = printExam.Enabled = addChoice.Enabled = addCase.Enabled = true;
        status.Text = System.IO.Path.GetFileName(opened.Path) ?? "New exam";
        questionCount.Text = $"Questions: {questions.Length}";
    }

    private void ShowSelection(ExamNode? node)
    {
        ReleaseQuestionBrowser();
        selected = node;
        selectionScope.Text = exam is null ? "" : node switch
        {
            { Kind: "Practice Set" } => $"{ExplorerGroupTitle(node)} — question list",
            { Kind: "Case Study" } => $"Case study: {ExplorerGroupTitle(node)}",
            { Kind: "Question", Data: { } question } => $"{node.Name} — {ExplorerQuestionType(question)}",
            _ => "Exam properties"
        };
        selectionScope.Visible = selectionScope.Text.Length > 0;
        UpdateExplorerCommands();
        preview.Enabled = node?.Kind == "Question";
        deleteCase.Enabled = node is { Kind: "Case Study", Data: not null };
        ReleaseStudentPreview();
        tabs.SelectedIndex = 0;
        if (exam is not { } open)
        {
            properties.Content = null;
            questionView.Content = null;
            return;
        }
        if (node is { Kind: not "Exam" } && editorHost.Content != tabs)
            editorHost.Content = tabs;
        if (node is { Kind: "Question", Data: { } item })
        {
            properties.Content = CreateQuestionProperties(open, node, item);
            var questionContent = CreateRichQuestionEditor(open, item);
            if (CreateDesignerButton(item) is { } edit)
            {
                var toolbar = new Panel
                {
                    BackgroundColor = Surface, Padding = new Padding(12, 7),
                    Content = new StackLayout { Orientation = Orientation.Horizontal, Items = { edit } }
                };
                questionView.Content = new TableLayout
                {
                    Rows =
                    {
                        new TableRow(new TableCell(toolbar, true)),
                        new TableRow(new TableCell(questionContent, true)) { ScaleHeight = true }
                    }
                };
            }
            else questionView.Content = questionContent;
            return;
        }
        if (node is { Kind: not "Exam" })
        {
            properties.Content = Details(("Type", node.Kind), ("Name", node.Name), ("Questions", node.Children.Count.ToString()));
            if (node.Kind == "Practice Set")
            {
                questionView.Content = null;
                editorHost.Content = CreatePracticeSetQuestionList(open, node);
            }
            else
            {
                questionView.Content = Details((node.Name, node.Data is { } data ? ExamDocument.Value(data, "Scenario") : ""));
            }
            return;
        }
        ShowExamSummary(open);
        editorHost.Content = CreateExamProperties(open);
    }

    private static Scrollable Details(params (string Label, string Value)[] values)
    {
        var layout = new StackLayout { Padding = 12, Spacing = 7, HorizontalContentAlignment = HorizontalAlignment.Stretch };
        foreach (var (label, value) in values)
        {
            layout.Items.Add(Heading(label));
            if (!string.IsNullOrWhiteSpace(value)) layout.Items.Add(new Label { Text = value, TextColor = Ink, Wrap = WrapMode.Word });
        }
        return new Scrollable { Content = layout };
    }

    private void LoadPreview()
    {
        if (tabs.SelectedIndex != 1 || previewLoaded) return;
        previewLoaded = true;
        candidateView.Content = selected is { Kind: "Question", Data: { } question }
            ? WithStudentPreviewActions(question, CreateCandidate(question) ?? CreateStudentQuestionPreview(question))
            : Details(("Student Preview", "Select a question in Exam Explorer."));
    }
}
