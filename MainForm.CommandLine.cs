using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Eto.Drawing;
using Eto.Forms;

namespace ExamCreator_Eto.Forms;

public sealed partial class MainForm
{
    private void OpenCommandLineDesigner(JsonObject question)
    {
        if (exam is not { } current) return;
        CommandLineData source;
        try { source = ExamDocument.ReadCommandLine(question); }
        catch (JsonException error)
        {
            MessageBox.Show(this, error.Message, "Could Not Read Command-Line Rules");
            return;
        }

        using var dialog = new Dialog
        {
            Title = "Command-Line Simulation — PBQ Designer",
            ClientSize = new Size(790, 650), MinimumSize = new Size(620, 470)
        };
        var profiles = CommandLineData.Profiles.Contains(source.Profile)
            ? CommandLineData.Profiles : CommandLineData.Profiles.Append(source.Profile).ToArray();
        var profile = new DropDown { DataStore = profiles, SelectedIndex = Array.IndexOf(profiles, source.Profile) };
        var welcome = new TextArea { Text = source.Welcome, Height = 62 };
        var unknown = new TextBox { Text = source.UnknownResponse };
        var caseSensitive = new CheckBox { Text = "Case-sensitive command matching", Checked = source.CaseSensitive };
        var ordered = new CheckBox { Text = "Require commands in author-defined order", Checked = source.EnforceOrder };

        var rules = source.Rules.ToList();
        var ruleList = new ListBox { Width = 190 };
        var command = new TextBox();
        var aliases = new TextBox();
        var output = new TextArea { Height = 112 };
        var required = new CheckBox { Text = "Required for a correct solution" };
        int active = -1;
        bool refreshing = false;

        void Commit()
        {
            if (active >= 0)
                rules[active] = new CommandRule(command.Text.Trim(), aliases.Text.Trim(), output.Text, required.Checked == true);
        }

        void ShowRule()
        {
            var rule = active >= 0 ? rules[active] : null;
            command.Enabled = aliases.Enabled = output.Enabled = required.Enabled = rule is not null;
            command.Text = rule?.Command ?? "";
            aliases.Text = rule?.Aliases ?? "";
            output.Text = rule?.Output ?? "";
            required.Checked = rule?.Required ?? false;
        }

        void RefreshRules(int index)
        {
            refreshing = true;
            ruleList.DataStore = rules.Select((rule, row) =>
                $"{row + 1}. {(string.IsNullOrWhiteSpace(rule.Command) ? "(New rule)" : rule.Command)}").ToArray();
            active = rules.Count == 0 ? -1 : Math.Clamp(index, 0, rules.Count - 1);
            ruleList.SelectedIndex = active;
            ShowRule();
            refreshing = false;
        }

        ruleList.SelectedIndexChanged += (_, _) =>
        {
            if (refreshing) return;
            int index = ruleList.SelectedIndex;
            Commit();
            RefreshRules(index);
        };

        void Move(int offset)
        {
            int target = active + offset;
            if (active < 0 || target < 0 || target >= rules.Count) return;
            Commit();
            (rules[active], rules[target]) = (rules[target], rules[active]);
            RefreshRules(target);
        }

        var addRule = ActionButton("Add Rule", () =>
        {
            Commit();
            rules.Add(new CommandRule("", "", "", true));
            RefreshRules(rules.Count - 1);
            command.Focus();
        });
        var removeRule = ActionButton("Remove Rule", () =>
        {
            if (active < 0) return;
            rules.RemoveAt(active);
            RefreshRules(active);
        });
        var ruleFields = new StackLayout
        {
            Spacing = 6, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Items = { Heading("Exact command"), command, Heading("Aliases (separate with |)"), aliases,
                Heading("Simulated output"), output, required }
        };
        var ruleEditor = new TableLayout
        {
            Padding = 12, Spacing = new Size(0, 8),
            Rows =
            {
                new TableRow(SequenceActions(addRule, removeRule,
                    ActionButton("Move Up", () => Move(-1)), ActionButton("Move Down", () => Move(1)))),
                new TableRow(new TableLayout
                {
                    Spacing = new Size(12, 0),
                    Rows = { new TableRow(ruleList, new TableCell(ruleFields, true)) { ScaleHeight = true } }
                }) { ScaleHeight = true }
            }
        };

        var network = source.Network;
        var networkList = new GridView();
        networkList.Columns.Add(new GridColumn { HeaderText = "Host", DataCell = new TextBoxCell(0), AutoSize = true });
        networkList.Columns.Add(new GridColumn { HeaderText = "IPv4", DataCell = new TextBoxCell(1), Width = 130 });
        networkList.Columns.Add(new GridColumn { HeaderText = "Reachable", DataCell = new TextBoxCell(2), Width = 95 });
        void RefreshHosts() => networkList.DataStore = network.Hosts.Select(host =>
            new[] { host.Hostname, host.IPv4, host.Reachable ? "Yes" : "No" }).ToArray();
        var import = ActionButton("Import IP Table CSV...", () =>
        {
            using var picker = new OpenFileDialog { Title = "Import Virtual Network CSV" };
            picker.Filters.Add(new FileFilter("CSV files", ".csv"));
            if (picker.ShowDialog(dialog) != DialogResult.Ok) return;
            try
            {
                var imported = VirtualNetworkProfile.ImportCsv(picker.FileName);
                if (network.Hosts.Count != 0 && MessageBox.Show(dialog, "Replace the existing virtual hosts with this file?",
                    "Import Virtual Hosts", MessageBoxButtons.YesNo) != DialogResult.Yes) return;
                network = imported;
                RefreshHosts();
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                MessageBox.Show(dialog, error.Message, "Could Not Import Virtual Hosts");
            }
        });
        var template = ActionButton("Save CSV Template...", () =>
        {
            using var picker = new SaveFileDialog { Title = "Save Virtual Network Template", FileName = "virtual-network.csv" };
            picker.Filters.Add(new FileFilter("CSV files", ".csv"));
            if (picker.ShowDialog(dialog) != DialogResult.Ok) return;
            try { File.WriteAllText(picker.FileName, VirtualNetworkProfile.Template); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                MessageBox.Show(dialog, error.Message, "Could Not Save Template");
            }
        });
        var removeHost = ActionButton("Remove Host", () =>
        {
            int row = networkList.SelectedRow;
            if (row < 0 || row >= network.Hosts.Count) return;
            network = new VirtualNetworkProfile { Hosts = network.Hosts.Where((_, index) => index != row).ToList() };
            RefreshHosts();
        });
        var settings = new StackLayout
        {
            Padding = 12, Spacing = 8, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Items = { Heading("Terminal profile"), profile, Heading("Welcome text"), welcome,
                Heading("Unknown-command response"), unknown, caseSensitive, ordered,
                new Label { Text = "Commands match the configured rules and return simulated output.", Wrap = WrapMode.Word } }
        };
        var tabs = new TabControl();
        tabs.Pages.Add(new TabPage { Text = "1. Question Design", Content = new Scrollable { Content = settings } });
        tabs.Pages.Add(new TabPage { Text = "2. Command Rules", Content = ruleEditor });
        tabs.Pages.Add(new TabPage
        {
            Text = "Virtual Network",
            Content = new TableLayout
            {
                Padding = 12, Spacing = new Size(0, 8),
                Rows = { new TableRow(SequenceActions(import, template, removeHost)),
                    new TableRow(new TableCell(networkList, true)) { ScaleHeight = true } }
            }
        });
        var save = ActionButton("Save PBQ", () =>
        {
            Commit();
            try
            {
                current.UpdateCommandLine(question, source with
                {
                    Profile = profiles[profile.SelectedIndex], Welcome = welcome.Text, UnknownResponse = unknown.Text,
                    CaseSensitive = caseSensitive.Checked == true, EnforceOrder = ordered.Checked == true,
                    Rules = rules.ToArray(), Network = network
                });
                dialog.Close();
                RefreshExamTitle();
                InvalidateQuestionPreview();
                status.Text = "Command-Line changes applied. Save the exam to keep them.";
            }
            catch (InvalidDataException error)
            {
                MessageBox.Show(dialog, error.Message, "Command-Line Configuration Incomplete");
                tabs.SelectedIndex = 1;
            }
        });
        var cancel = ActionButton("Cancel", dialog.Close);
        dialog.AbortButton = cancel;
        dialog.Content = new TableLayout
        {
            Padding = 10, Spacing = new Size(0, 8),
            Rows = { new TableRow(new TableCell(tabs, true)) { ScaleHeight = true }, new TableRow(ButtonRow(save, cancel)) }
        };
        RefreshRules(0);
        RefreshHosts();
        dialog.ShowModal(this);
    }
}
