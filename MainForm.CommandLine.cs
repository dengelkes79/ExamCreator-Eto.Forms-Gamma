using System;
using System.IO;
using System.Collections.Generic;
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
            ClientSize = new Size(930, 820), MinimumSize = new Size(620, 470), Resizable = true
        };
        var profiles = CommandLineData.Profiles.Contains(source.Profile)
            ? CommandLineData.Profiles : CommandLineData.Profiles.Append(source.Profile).ToArray();
        var profile = new DropDown { DataStore = profiles, SelectedIndex = Array.IndexOf(profiles, source.Profile) };
        var welcome = new TextArea { Text = source.Welcome, Height = 62 };
        var unknown = new TextBox { Text = source.UnknownResponse };
        var caseSensitive = new CheckBox { Text = "Case-sensitive command matching", Checked = source.CaseSensitive };
        var ordered = new CheckBox { Text = "Require commands in author-defined order", Checked = source.EnforceOrder };

        var rules = source.Rules.ToList();
        var network = source.Network;
        var ruleList = new ListBox { Height = 130 };
        var command = new TextBox();
        var aliases = new TextBox();
        var output = new TextArea { Height = 112 };
        var required = new CheckBox { Text = "Required for a correct solution" };
        int active = -1;
        bool refreshing = false;

        var undo = new List<CommandLineData>();
        var redo = new Stack<CommandLineData>();
        CommandLineData? last = null;
        var undoButton = new Button { Text = "Undo", Enabled = false };
        var redoButton = new Button { Text = "Redo", Enabled = false };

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
            TrackChange();
        }

        var addRule = ActionButton("Add Rule", () =>
        {
            if (PromptForCommandRule(dialog) is not { } rule) return;
            Commit();
            rules.Add(rule);
            RefreshRules(rules.Count - 1);
            TrackChange();
        });
        var removeRule = ActionButton("Remove Rule", () =>
        {
            if (active < 0) return;
            rules.RemoveAt(active);
            RefreshRules(active);
            TrackChange();
        });
        var ruleFields = new StackLayout
        {
            Spacing = 6, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Items = { Heading("Exact command"), command, Heading("Aliases (separate with |)"), aliases,
                Heading("Simulated output"), output, required }
        };
        var networkList = new GridView { Height = 115 };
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
                TrackChange();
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
            TrackChange();
        });
        void EditHost(int index)
        {
            var existing = index < 0 ? null : network.Hosts[index];
            using var editor = new Dialog
            {
                Title = existing is null ? "Add Virtual Host" : "Edit Virtual Host",
                ClientSize = new Size(485, 335)
            };
            var host = new TextBox { Text = existing?.Hostname ?? "" };
            var address = new TextBox { Text = existing?.IPv4 ?? "" };
            var subnet = new TextBox { Text = existing?.SubnetMask ?? "", PlaceholderText = "Subnet mask or CIDR (default /24)" };
            var gateway = new TextBox { Text = existing?.DefaultGateway ?? "" };
            var role = new TextBox { Text = existing?.Role ?? "" };
            var reachable = new CheckBox { Text = "Reachable", Checked = existing?.Reachable ?? true };
            var apply = ActionButton("Save Host", () =>
            {
                try
                {
                    var value = VirtualNetworkProfile.CreateHost(host.Text, address.Text, subnet.Text, "", gateway.Text, role.Text, reachable.Checked == true);
                    if (network.Hosts.Where((_, row) => row != index).Any(other =>
                        string.Equals(other.Hostname, value.Hostname, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(other.IPv4, value.IPv4, StringComparison.Ordinal)))
                        throw new InvalidDataException("A virtual host already uses that hostname or IPv4 address.");
                    var hosts = network.Hosts.ToList();
                    if (index < 0) hosts.Add(value);
                    else hosts[index] = value;
                    network = new VirtualNetworkProfile { Hosts = hosts };
                    RefreshHosts();
                    TrackChange();
                    editor.Close();
                }
                catch (InvalidDataException error) { MessageBox.Show(editor, error.Message, "Invalid Virtual Host"); }
            });
            var cancel = ActionButton("Cancel", editor.Close);
            editor.AbortButton = cancel;
            editor.DefaultButton = apply;
            editor.Content = new TableLayout
            {
                Padding = 12, Spacing = new Size(10, 8),
                Rows =
                {
                    new TableRow(Heading("Hostname"), new TableCell(host, true)),
                    new TableRow(Heading("IPv4 address"), address),
                    new TableRow(Heading("Subnet"), subnet),
                    new TableRow(Heading("Default gateway"), gateway),
                    new TableRow(Heading("Role"), role),
                    new TableRow(null, reachable),
                    new TableRow(null, ButtonRow(apply, cancel))
                }
            };
            editor.ShowModal(dialog);
        }

        var addHost = ActionButton("Add Host", () => EditHost(-1));
        var editHost = ActionButton("Edit Host", () =>
        {
            if (networkList.SelectedRow >= 0) EditHost(networkList.SelectedRow);
        });
        networkList.CellDoubleClick += (_, args) => { if (args.Row >= 0) EditHost(args.Row); };
        var clearHosts = ActionButton("Clear Hosts", () =>
        {
            if (network.Hosts.Count == 0 || MessageBox.Show(dialog, "Remove every virtual host?",
                "Clear Hosts", MessageBoxButtons.YesNo, MessageBoxType.Warning) != DialogResult.Yes) return;
            network = new VirtualNetworkProfile();
            RefreshHosts();
            TrackChange();
        });

        CommandLineData Snapshot()
        {
            Commit();
            return source with
            {
                Profile = profiles[profile.SelectedIndex], Welcome = welcome.Text, UnknownResponse = unknown.Text,
                CaseSensitive = caseSensitive.Checked == true, EnforceOrder = ordered.Checked == true,
                Rules = rules.ToArray(), Network = network
            };
        }

        void TrackChange()
        {
            if (refreshing || last is null) return;
            var next = Snapshot();
            if (next.Profile == last.Profile && next.Welcome == last.Welcome && next.UnknownResponse == last.UnknownResponse &&
                next.CaseSensitive == last.CaseSensitive && next.EnforceOrder == last.EnforceOrder &&
                next.Network == last.Network && next.Rules.SequenceEqual(last.Rules)) return;
            undo.Add(last);
            if (undo.Count > 50) undo.RemoveAt(0);
            redo.Clear();
            last = next;
            undoButton.Enabled = true;
            redoButton.Enabled = false;
        }

        void Restore(CommandLineData state)
        {
            refreshing = true;
            profile.SelectedIndex = Array.IndexOf(profiles, state.Profile);
            welcome.Text = state.Welcome;
            unknown.Text = state.UnknownResponse;
            caseSensitive.Checked = state.CaseSensitive;
            ordered.Checked = state.EnforceOrder;
            rules = state.Rules.ToList();
            network = state.Network;
            RefreshRules(active);
            RefreshHosts();
            last = state;
            undoButton.Enabled = undo.Count != 0;
            redoButton.Enabled = redo.Count != 0;
        }

        undoButton.Click += (_, _) =>
        {
            if (undo.Count == 0 || last is null) return;
            var previous = undo[^1];
            undo.RemoveAt(undo.Count - 1);
            redo.Push(last);
            Restore(previous);
        };
        redoButton.Click += (_, _) =>
        {
            if (last is null || !redo.TryPop(out var next)) return;
            undo.Add(last);
            Restore(next);
        };
        foreach (var field in new TextControl[] { welcome, unknown, command, aliases, output })
            field.TextChanged += (_, _) => TrackChange();
        foreach (var check in new[] { caseSensitive, ordered, required })
            check.CheckedChanged += (_, _) => TrackChange();
        profile.SelectedIndexChanged += (_, _) => TrackChange();

        var validate = ActionButton("Validate Commands", () =>
        {
            var data = Snapshot();
            var duplicates = data.Rules.SelectMany(rule => rule.Tokens()).GroupBy(token => token, data.Comparer)
                .Where(group => group.Count() > 1).Select(group => group.Key).ToArray();
            var errors = new List<string>();
            if (!data.Rules.Any(rule => rule.Required)) errors.Add("Mark at least one rule as required.");
            if (data.Rules.Any(rule => string.IsNullOrWhiteSpace(rule.Command))) errors.Add("Enter an exact command for every rule.");
            if (duplicates.Length != 0) errors.Add("Duplicate commands or aliases: " + string.Join(", ", duplicates));
            var warnings = CommandProfileWarnings(data);
            if (warnings.Length > 0)
                errors.Add("Possible profile mismatches:" + Environment.NewLine + string.Join(Environment.NewLine, warnings));
            MessageBox.Show(dialog, errors.Count == 0 ? "Command rules are ready to save." : string.Join(Environment.NewLine, errors),
                "Validate Commands");
        });
        var heading = Heading("Command-Line Simulation");
        heading.Font = SystemFonts.Bold(16);
        var settings = new StackLayout
        {
            Padding = 12, Spacing = 7, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Items =
            {
                heading,
                new Label { Text = "Author commands, aliases, and simulated output.", Wrap = WrapMode.Word },
                SequenceActions(undoButton, redoButton),
                Heading("Terminal profile"), profile, Heading("Welcome text"), welcome,
                Heading("Unknown-command response"), unknown, caseSensitive, ordered,
                Heading("Command rules (select to edit)"), ruleList, SequenceActions(validate),
                SequenceActions(addRule, removeRule, ActionButton("Move Up", () => Move(-1)), ActionButton("Move Down", () => Move(1))),
                Heading("Virtual Network Profile (simulated ping targets)"), networkList,
                SequenceActions(addHost, editHost, removeHost),
                SequenceActions(import, template, clearHosts),
                ruleFields
            }
        };
        var save = ActionButton("Save PBQ", () =>
        {
            Commit();
            try
            {
                var data = Snapshot();
                if (data.Valid)
                {
                    var warnings = CommandProfileWarnings(data);
                    if (warnings.Length > 0 && MessageBox.Show(dialog,
                        "Possible command profile mismatches:" + Environment.NewLine +
                        string.Join(Environment.NewLine, warnings) + Environment.NewLine + Environment.NewLine + "Save anyway?",
                        "Validate Commands", MessageBoxButtons.YesNo, MessageBoxType.Warning,
                        MessageBoxDefaultButton.No) != DialogResult.Yes) return;
                }
                current.UpdateCommandLine(question, data);
                dialog.Close();
                RefreshExamTitle();
                InvalidateQuestionPreview();
                status.Text = "Command-Line changes applied. Save the exam to keep them.";
            }
            catch (InvalidDataException error)
            {
                MessageBox.Show(dialog, error.Message, "Command-Line Configuration Incomplete");
                ruleList.Focus();
            }
        });
        var cancel = ActionButton("Cancel", dialog.Close);
        dialog.AbortButton = cancel;
        dialog.Content = new TableLayout
        {
            Padding = 10, Spacing = new Size(0, 8),
            Rows = { new TableRow(new TableCell(new Scrollable { Content = settings }, true)) { ScaleHeight = true }, new TableRow(ButtonRow(save, cancel)) }
        };
        RefreshRules(0);
        RefreshHosts();
        last = Snapshot();
        dialog.ShowModal(this);
    }

    private static CommandRule? PromptForCommandRule(Window owner)
    {
        using var dialog = new Dialog
        {
            Title = "Add Command Rule",
            ClientSize = new Size(600, 405),
            MinimumSize = new Size(430, 310),
            Resizable = true
        };
        var command = new TextBox();
        var aliases = new TextBox();
        var output = new TextArea { Height = 120, Wrap = false };
        var required = new CheckBox { Text = "Required for a correct solution", Checked = true };
        CommandRule? result = null;
        var add = ActionButton("Add Rule", () =>
        {
            string text = command.Text.Trim();
            if (text.Length == 0) return;
            result = new CommandRule(text, aliases.Text.Trim(), output.Text, required.Checked == true);
            dialog.Close();
        });
        add.Enabled = false;
        command.TextChanged += (_, _) => add.Enabled = !string.IsNullOrWhiteSpace(command.Text);
        var cancel = ActionButton("Cancel", dialog.Close);
        dialog.AbortButton = cancel;
        dialog.Content = new TableLayout
        {
            Padding = 12, Spacing = new Size(0, 6),
            Rows =
            {
                new TableRow(Heading("Exact command")),
                new TableRow(new TableCell(command, true)),
                new TableRow(Heading("Aliases (separate with |)")),
                new TableRow(aliases),
                new TableRow(Heading("Simulated output")),
                new TableRow(new TableCell(output, true)) { ScaleHeight = true },
                new TableRow(required),
                new TableRow(ButtonRow(add, cancel))
            }
        };
        dialog.Shown += (_, _) => command.Focus();
        dialog.ShowModal(owner);
        return result;
    }

    private static string[] CommandProfileWarnings(CommandLineData data) =>
        data.Rules.SelectMany((rule, index) => rule.Tokens().Select(token =>
            (Number: index + 1, Token: token, Profiles: DetectCommandProfiles(token))))
            .Where(item => item.Profiles.Length > 0 && !item.Profiles.Contains(data.Profile))
            .Select(item => $"Rule {item.Number}: {item.Token} (likely {string.Join(" / ", item.Profiles)})")
            .Take(12).ToArray();

    private static string[] DetectCommandProfiles(string command)
    {
        string c = (command ?? "").Trim().ToLowerInvariant();
        if (c.Length == 0) return Array.Empty<string>();
        string verb = c.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries)[0];
        // Rules with unique command grammar: not broad keyword guesses.
        if (c.StartsWith("get-", StringComparison.Ordinal) || c.StartsWith("set-", StringComparison.Ordinal) ||
            c.StartsWith("new-", StringComparison.Ordinal) || c.StartsWith("remove-", StringComparison.Ordinal) ||
            c.StartsWith("test-", StringComparison.Ordinal) || c.StartsWith("select-", StringComparison.Ordinal) ||
            c.StartsWith("where-object", StringComparison.Ordinal) || c.StartsWith("invoke-", StringComparison.Ordinal))
            return new[] { "PowerShell" };
        if (c.StartsWith("show ip ", StringComparison.Ordinal) || c.StartsWith("show running-config", StringComparison.Ordinal) ||
            c == "show run" || c.StartsWith("show version", StringComparison.Ordinal) || c == "sh ver" ||
            c.StartsWith("sh ip ", StringComparison.Ordinal) || c.StartsWith("configure terminal", StringComparison.Ordinal) ||
            c == "conf t" || c.StartsWith("interface gigabitethernet", StringComparison.Ordinal) ||
            c.StartsWith("interface fastethernet", StringComparison.Ordinal) || c == "write memory")
            return new[] { "Cisco IOS" };
        if (c == "ip addr" || c == "ip a" || c.StartsWith("ip addr ", StringComparison.Ordinal) ||
            c == "ss -tuln" || c == "ss -lntu" || verb == "ss" || verb == "journalctl" ||
            verb == "systemctl" || verb == "apt" || verb == "apt-get" || verb == "dnf" ||
            verb == "yum" || verb == "chmod" || verb == "chown" || verb == "sudo")
            return new[] { "Bash" };
        if (verb == "ipconfig" || verb == "netsh" || verb == "tracert" || verb == "tasklist" ||
            verb == "taskkill" || verb == "reg" || verb == "wmic")
            return new[] { "Windows CMD", "PowerShell" };
        // Common commands have too many legitimate uses to classify safely.
        return Array.Empty<string>();
    }
}
