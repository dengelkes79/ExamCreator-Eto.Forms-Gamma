using System;
using System.Linq;
using System.Text.Json.Nodes;
using Eto.Drawing;
using Eto.Forms;

namespace ExamCreator_Eto.Forms;

public sealed partial class MainForm
{
    private Control CreateSectionsEditor(ExamDocument current)
    {
        var summary = new Label { TextColor = Ink };
        var grid = new GridView();
        grid.Columns.Add(new GridColumn { HeaderText = "Name", DataCell = new TextBoxCell(0), AutoSize = true });
        grid.Columns.Add(new GridColumn { HeaderText = "Questions", DataCell = new TextBoxCell(1), Width = 95 });
        JsonObject[] rows = [];
        JsonObject? Selected() => grid.SelectedRow >= 0 && grid.SelectedRow < rows.Length ? rows[grid.SelectedRow] : null;
        var actions = new StackLayout { Spacing = 6, HorizontalContentAlignment = HorizontalAlignment.Stretch };
        var rename = new Button { Text = "Rename" };
        var delete = new Button { Text = "Delete" };
        var up = new Button { Text = "Move Up" };
        var down = new Button { Text = "Move Down" };
        rename.Click += (_, _) => EditSection(Selected());
        delete.Click += (_, _) =>
        {
            if (Selected() is not { } section) return;
            int count = current.ObjectivesIn(section).Count();
            if (MessageBox.Show(this, $"Delete this section and its {count} objective(s)? Associated question assignments will be removed.",
                "Delete Section", MessageBoxButtons.YesNo) != DialogResult.Yes) return;
            current.DeleteSection(section);
            Reload();
        };
        up.Click += (_, _) => Move(-1);
        down.Click += (_, _) => Move(1);
        actions.Items.Add(ActionButton("New", () => EditSection(null)));
        actions.Items.Add(rename);
        actions.Items.Add(delete);
        actions.Items.Add(up);
        actions.Items.Add(down);
        actions.Items.Add(ActionButton("Manage Objectives…", () =>
        {
            var section = Selected();
            EditObjectiveCatalog(current, section);
            Reload(section);
        }));

        void UpdateButtons()
        {
            int index = grid.SelectedRow;
            rename.Enabled = delete.Enabled = index >= 0;
            up.Enabled = index > 0;
            down.Enabled = index >= 0 && index < rows.Length - 1;
        }

        void Reload(JsonObject? selection = null)
        {
            rows = current.Sections;
            grid.DataStore = rows.Select(section => new[]
            {
                ExamDocument.Value(section, "Title"), current.SectionQuestionCount(section).ToString()
            }).ToArray();
            int index = Array.IndexOf(rows, selection);
            if (index >= 0) grid.SelectRow(index);
            summary.Text = $"{rows.Length} section(s), {current.Objectives.Length} objective(s).";
            UpdateButtons();
            RefreshExamTitle();
            ShowExamSummary(current);
        }

        void Move(int offset)
        {
            if (Selected() is not { } section) return;
            current.MoveSection(section, offset);
            Reload(section);
        }

        void EditSection(JsonObject? section)
        {
            using var dialog = new Dialog { Title = section == null ? "New Section" : "Rename Section", ClientSize = new Size(380, 125) };
            var name = new TextBox { Text = section == null ? "" : ExamDocument.Value(section, "Title") };
            var save = ActionButton("Save", () =>
            {
                try
                {
                    var updated = current.SaveSection(section, name.Text);
                    dialog.Close();
                    Reload(updated);
                }
                catch (System.IO.InvalidDataException error) { MessageBox.Show(dialog, error.Message); }
            });
            var cancel = ActionButton("Cancel", dialog.Close);
            dialog.DefaultButton = save;
            dialog.AbortButton = cancel;
            dialog.Content = new StackLayout
            {
                Padding = 12, Spacing = 7, HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Items = { Heading("Section name"), name, ButtonRow(save, cancel) }
            };
            dialog.ShowModal(this);
        }

        grid.SelectionChanged += (_, _) => UpdateButtons();
        Reload();
        return new TableLayout
        {
            Padding = 12, Spacing = new Size(10, 8),
            Rows =
            {
                new TableRow(new Label { Text = "Sections organize questions by topic. Each question is counted once per section.", Wrap = WrapMode.Word }),
                new TableRow(summary),
                new TableRow(new TableCell(grid, true), actions) { ScaleHeight = true }
            }
        };
    }

    private void ShowExamSummary(ExamDocument current) =>
        properties.Content = Details(("Selected", "Standard Exam"), ("Exam", current.Name),
            ("Questions", current.Questions.Length.ToString()), ("Exam objectives", current.Objectives.Length.ToString()));

    private Control CreateQuestionProperties(ExamDocument current, ExamNode node, JsonObject question)
    {
        var ids = ExamDocument.AssignedObjectives(question);
        var assigned = current.Objectives.Where(objective => ids.Contains(ExamDocument.Value(objective, "Id")))
            .Select(ExamDocument.ObjectiveLabel);
        var info = Details(("Question", node.Name), ("Answer type", ExamDocument.AnswerType(question)),
            ("Assigned objectives", string.Join(Environment.NewLine, assigned.DefaultIfEmpty("(none)"))));
        var body = (StackLayout)info.Content;
        body.Items.Add(ActionButton("Assign Exam Objectives…", () =>
        {
            AssignObjectives(current, question);
            properties.Content = CreateQuestionProperties(current, node, question);
        }));
        body.Items.Add(ActionButton("Manage Sections / Objectives…", () =>
        {
            EditObjectiveCatalog(current);
            properties.Content = CreateQuestionProperties(current, node, question);
        }));
        return info;
    }

    private void EditObjectiveCatalog(ExamDocument current, JsonObject? initialSection = null, Window? owner = null)
    {
        using var dialog = new Dialog { Title = "Manage Exam Sections and Objectives", ClientSize = new Size(810, 490) };
        var draft = current.Objectives.Select(objective => objective.DeepClone().AsObject()).ToList();
        var tree = new TreeGridView { ShowHeader = false };
        tree.Columns.Add(new GridColumn { DataCell = new TextBoxCell(0), AutoSize = true });
        var domain = new TextBox { ReadOnly = true };
        var code = new TextBox();
        var description = new TextBox();
        var add = ActionButton("Add Objective", () => Apply(false));
        var update = ActionButton("Update Selected", () => Apply(true));
        var delete = ActionButton("Delete Selected", () =>
        {
            if (tree.SelectedItem is not ExamNode { Kind: "Objective", Data: { } objective }) return;
            if (MessageBox.Show(dialog, "Delete this objective and remove its question assignments when you save?",
                "Delete Objective", MessageBoxButtons.YesNo) != DialogResult.Yes) return;
            draft.Remove(objective);
            Reload(domain.Text);
        });

        void Reload(string sectionName, JsonObject? focus = null)
        {
            var nodes = new TreeGridItemCollection();
            ExamNode? selectedNode = null;
            foreach (var section in current.Sections)
            {
                string title = ExamDocument.Value(section, "Title");
                var root = new ExamNode(title, section, "Section") { Expanded = true };
                nodes.Add(root);
                if (title == sectionName) selectedNode = root;
                foreach (var objective in draft.Where(item =>
                    string.Equals(ExamDocument.ObjectiveDomain(item), title, StringComparison.OrdinalIgnoreCase)))
                {
                    var child = new ExamNode(ExamDocument.ObjectiveLabel(objective), objective, "Objective");
                    root.Children.Add(child);
                    if (objective == focus) selectedNode = child;
                }
            }
            tree.DataStore = nodes;
            tree.SelectedItem = selectedNode;
        }

        void Apply(bool editing)
        {
            if (tree.SelectedItem is not ExamNode { Data: { } selectedItem } || description.Text.Trim().Length == 0)
            {
                MessageBox.Show(dialog, "Select a section and enter an objective description.");
                return;
            }
            var item = editing ? selectedItem : new JsonObject { ["Id"] = Guid.NewGuid().ToString("N") };
            item["Section"] = domain.Text;
            item["Code"] = code.Text.Trim();
            item["Title"] = description.Text.Trim();
            if (!editing) draft.Add(item);
            Reload(domain.Text, item);
        }

        void ShowObjective()
        {
            var node = tree.SelectedItem as ExamNode;
            var objective = node is { Kind: "Objective" } ? node.Data : null;
            domain.Text = objective != null ? ExamDocument.ObjectiveDomain(objective) : node?.Name ?? "";
            code.Text = objective == null ? "" : ExamDocument.Value(objective, "Code");
            description.Text = objective == null ? "" : ExamDocument.Value(objective, "Title");
            add.Enabled = node != null;
            update.Enabled = delete.Enabled = objective != null;
        }
        tree.SelectedItemChanged += (_, _) => ShowObjective();
        var sectionToSelect = initialSection ?? current.Sections.FirstOrDefault();
        Reload(sectionToSelect == null ? "" : ExamDocument.Value(sectionToSelect, "Title"));
        ShowObjective();
        var save = ActionButton("Save Catalog", () =>
        {
            current.ReplaceObjectives(draft);
            RefreshExamTitle();
            dialog.Close();
        });
        var cancel = ActionButton("Cancel", dialog.Close);
        dialog.AbortButton = cancel;
        var editor = new StackLayout
        {
            Width = 300, Spacing = 7, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Items = { Heading("Section / domain"), domain, Heading("Objective code"), code,
                Heading("Objective description"), description, add, update, delete }
        };
        if (sectionToSelect == null)
            editor.Items.Add(new Label { Text = "Create a section in the exam’s Sections tab to add objectives.", Wrap = WrapMode.Word });
        dialog.Content = new TableLayout
        {
            Padding = 12, Spacing = new Size(10, 8),
            Rows = { new TableRow(Heading("Sections and objectives")),
                new TableRow(new TableCell(tree, true), editor) { ScaleHeight = true },
                new TableRow(ButtonRow(save, cancel)) }
        };
        dialog.ShowModal(owner ?? this);
    }

    private void AssignObjectives(ExamDocument current, JsonObject question)
    {
        using var dialog = new Dialog { Title = "Assign Exam Objectives", ClientSize = new Size(690, 440) };
        var objectives = current.Objectives;
        var ids = ExamDocument.AssignedObjectives(question);
        string Id(int row) => ExamDocument.Value(objectives[row], "Id");
        var grid = new GridView
        {
            AllowMultipleSelection = true,
            DataStore = objectives.Select(objective => new[]
            {
                ExamDocument.ObjectiveDomain(objective), ExamDocument.ObjectiveLabel(objective)
            }).ToArray()
        };
        grid.Columns.Add(new GridColumn { HeaderText = "Section", DataCell = new TextBoxCell(0), Width = 165 });
        grid.Columns.Add(new GridColumn { HeaderText = "Objective", DataCell = new TextBoxCell(1), AutoSize = true });
        var save = ActionButton("Save Assignments", () =>
        {
            current.SetObjectiveAssignments(question, grid.SelectedRows.Select(Id));
            RefreshExamTitle();
            dialog.Close();
        });
        var cancel = ActionButton("Cancel", dialog.Close);
        dialog.AbortButton = cancel;
        dialog.Content = new TableLayout
        {
            Padding = 12, Spacing = new Size(0, 8),
            Rows =
            {
                new TableRow(new Label { Text = "Use Ctrl or Shift to select multiple objectives.", Wrap = WrapMode.Word }),
                new TableRow(new TableCell(grid, true)) { ScaleHeight = true },
                new TableRow(ButtonRow(save, cancel))
            }
        };
        grid.SelectedRows = Enumerable.Range(0, objectives.Length).Where(row => ids.Contains(Id(row)));
        dialog.ShowModal(this);
    }

    private static Button ActionButton(string text, Action action)
    {
        var button = new Button { Text = text };
        button.Click += (_, _) => action();
        return button;
    }

    private static StackLayout ButtonRow(Button save, Button cancel) => new()
    {
        Orientation = Orientation.Horizontal, Spacing = 8, Items = { save, cancel }
    };
}
