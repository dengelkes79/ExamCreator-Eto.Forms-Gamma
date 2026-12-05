using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using Eto.Drawing;
using Eto.Forms;

namespace ExamCreator_Eto.Forms;

public sealed partial class MainForm
{
    private sealed record ExplorerCopy(bool IsPracticeSet, string Name, JsonObject[] Questions);
    private static ExplorerCopy? explorerCopy;

    private void ConfigureExplorerContextMenu()
    {
        explorer.MouseDown += (_, args) =>
        {
            if (args.Buttons != MouseButtons.Alternate || examRoot is not { } root) return;
            var node = explorer.GetCellAt(args.Location)?.Item as ExamNode ?? root;
            if (node.Kind != "Exam" && (node.Data is null || node.Kind is not ("Question" or "Practice Set" or "Case Study"))) return;
            explorer.SelectedItem = node;
            ShowExplorerContextMenu(node, args.Location);
            args.Handled = true;
        };
        explorer.KeyDown += (_, args) =>
        {
            if (selected is not { } node || args.Modifiers != Application.Instance.CommonModifier) return;
            if (args.Key == Keys.C && node is { Data: not null, Kind: "Question" or "Practice Set" })
                CopyExplorerNode(node);
            else if (args.Key == Keys.V && explorerCopy != null)
                PasteExplorerNode(node);
            else return;
            args.Handled = true;
        };
    }

    private void ShowExplorerContextMenu(ExamNode node, PointF location)
    {
        if (exam is not { } current) return;
        var menu = new ContextMenu();
        void Add(string text, Action action, bool enabled = true)
        {
            var item = new ButtonMenuItem { Text = text, Enabled = enabled };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }

        if (node is { Kind: "Practice Set", Data: { } set })
        {
            Add("New Question...", AddQuestion);
            Add("Copy Exam", () => CopyExplorerNode(node));
            Add("Paste", () => PasteExplorerNode(node), explorerCopy != null);
            menu.Items.Add(new SeparatorMenuItem());
            Add("Move Up", () => MoveExplorerItem(-1), AdjacentExplorerItem(-1) != null);
            Add("Move Down", () => MoveExplorerItem(1), AdjacentExplorerItem(1) != null);
            Add("Rename...", () => RenameExplorerSet(current, set));
            Add("Delete", () => DeleteExplorerSet(current, set));
        }
        else if (node is { Kind: "Question", Data: not null })
        {
            Add("Copy Question", () => CopyExplorerNode(node));
            Add("Paste", () => PasteExplorerNode(node), explorerCopy != null);
            menu.Items.Add(new SeparatorMenuItem());
            Add("Move Up", () => MoveExplorerItem(-1), AdjacentExplorerItem(-1) != null);
            Add("Move Down", () => MoveExplorerItem(1), AdjacentExplorerItem(1) != null);
            Add("Move To...", () => MoveExplorerQuestionTo(current, node), (node.Parent as ExamNode)?.Children.Count > 1);
            menu.Items.Add(new SeparatorMenuItem());
            Add("Delete", () => DeleteExplorerQuestion(current, node));
            Add("Properties", () =>
            {
                if (selected != node) explorer.SelectedItem = node;
                ShowSelection(node);
                if (properties.ParentWindow is Form owner) owner.BringToFront();
            });
        }
        else if (node.Kind == "Case Study")
        {
            Add("New Question...", AddQuestion);
            Add("Paste", () => PasteExplorerNode(node), explorerCopy != null);
            Add("Delete Case Study...", DeleteSelectedCaseStudy);
        }
        else
        {
            Add("New Practice Set...", AddPracticeSet);
            Add("Paste", () => PasteExplorerNode(node), explorerCopy != null);
        }
        menu.Show(explorer, location);
    }

    private void CopyExplorerNode(ExamNode node)
    {
        if (exam is not { } current || node.Data is not { } data) return;
        bool isSet = node.Kind == "Practice Set";
        var questions = isSet ? current.PracticeSetQuestions(data) : [data];
        string name = isSet ? ExamDocument.Value(data, "Title", "Practice set") : node.Name;
        explorerCopy = new ExplorerCopy(isSet, name, questions.Select(item => item.DeepClone().AsObject()).ToArray());
        status.Text = $"{name} copied.";
    }

    private void PasteExplorerNode(ExamNode node)
    {
        if (exam is not { } current || explorerCopy is not { } copy) return;
        if (copy.IsPracticeSet)
        {
            var set = current.PastePracticeSet(copy.Questions);
            ShowExam(current, set);
            status.Text = $"Pasted {copy.Name} as {ExamDocument.Value(set, "Title")}.";
            return;
        }

        var group = node.Kind == "Question" ? node.Parent as ExamNode : node;
        var question = current.PasteQuestion(copy.Questions[0],
            group?.Kind == "Practice Set" ? group.Data : null,
            group?.Kind == "Case Study" ? group.Data : null,
            node.Kind == "Question" ? node.Data : null);
        ShowExam(current, question);
        status.Text = "Question pasted as an independent copy.";
    }

    private void RenameExplorerSet(ExamDocument current, JsonObject set)
    {
        PromptExplorerValue("Rename Practice Set", "Practice set name", ExamDocument.Value(set, "Title"), "Rename", title =>
        {
            current.RenamePracticeSet(set, title);
            ShowExam(current, set);
        });
    }

    private void MoveExplorerQuestionTo(ExamDocument current, ExamNode node)
    {
        if (node.Parent is not ExamNode parent || node.Data is not { } question) return;
        var siblings = parent.Children.OfType<ExamNode>().Where(item => item.Kind == "Question" && item.Data != null).ToArray();
        if (siblings.Length < 2) return;
        PromptExplorerValue("Move Question To", $"New position in this group (1–{siblings.Length})",
            (Array.IndexOf(siblings, node) + 1).ToString(), "Move", text =>
            {
                if (!int.TryParse(text, out int position) || position < 1 || position > siblings.Length)
                    throw new InvalidDataException($"Enter a position from 1 to {siblings.Length}.");
                current.MoveQuestionTo(question, siblings[position - 1].Data!);
                ShowExam(current, question);
            });
    }

    private void PromptExplorerValue(string title, string label, string value, string action, Action<string> apply)
    {
        using var dialog = new Dialog { Title = title, ClientSize = new Size(390, 135) };
        var input = new TextBox { Text = value };
        var accept = ActionButton(action, () =>
        {
            try
            {
                apply(input.Text);
                dialog.Close();
            }
            catch (InvalidDataException error) { MessageBox.Show(dialog, error.Message, title); }
        });
        var cancel = ActionButton("Cancel", dialog.Close);
        dialog.DefaultButton = accept;
        dialog.AbortButton = cancel;
        dialog.Content = new StackLayout
        {
            Padding = 12, Spacing = 8, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Items = { Heading(label), input, ButtonRow(accept, cancel) }
        };
        dialog.ShowModal(explorer.ParentWindow ?? this);
    }

    private void DeleteExplorerSet(ExamDocument current, JsonObject set)
    {
        var owner = explorer.ParentWindow ?? this;
        if (current.Entries("PracticeSets").Length <= 1)
        {
            MessageBox.Show(owner, "At least one practice set must remain.", "Cannot Delete Practice Set");
            return;
        }
        string title = ExamDocument.Value(set, "Title", "Practice set");
        int count = current.PracticeSetQuestions(set).Length;
        if (MessageBox.Show(owner, $"Delete “{title}” and its {count} question(s), including their exhibits and PBQ data?",
            "Delete Practice Set", MessageBoxButtons.YesNo, MessageBoxType.Warning, MessageBoxDefaultButton.No) != DialogResult.Yes) return;
        current.DeletePracticeSet(set);
        ShowExam(current);
        status.Text = "Practice set deleted (not yet saved).";
    }

    private void DeleteExplorerQuestion(ExamDocument current, ExamNode node)
    {
        if (node.Data is not { } question) return;
        if (MessageBox.Show(explorer.ParentWindow ?? this, $"Delete “{node.Name}”, including its exhibits and PBQ data?",
            "Delete Question", MessageBoxButtons.YesNo, MessageBoxType.Warning, MessageBoxDefaultButton.No) != DialogResult.Yes) return;
        var next = AdjacentExplorerItem(1)?.Data ?? AdjacentExplorerItem(-1)?.Data ?? (node.Parent as ExamNode)?.Data;
        current.DeleteQuestion(question);
        ShowExam(current, next);
        status.Text = "Question deleted (not yet saved).";
    }
}
