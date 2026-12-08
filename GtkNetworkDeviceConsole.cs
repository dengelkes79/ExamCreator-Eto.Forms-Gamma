#if !ETO_WPF
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json.Nodes;
using Eto.Drawing;
using Eto.Forms;

namespace ExamCreator_Eto.Forms;

internal sealed class GtkNetworkDeviceConsole : Form
{
    private const BindingFlags Members = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    private readonly GtkDeviceConsole terminal;
    private readonly Func<JsonObject?> current;
    private readonly Func<object?> getLab;
    private readonly string id;
    private readonly Action changed;
    private readonly TabControl tabs = new();
    private readonly Label identity = new();
    private readonly Label refreshWarning = new() { Wrap = WrapMode.Word };
    private readonly Panel refreshNotice = new() { Visible = false };
    private bool refreshPaused;
    private bool closing;
    private readonly Label physicalHeading = new() { Font = SystemFonts.Bold(19) };
    private readonly Label powerState = new();
    private readonly Button power = new();
    private readonly StackLayout jacks = new() { Orientation = Orientation.Horizontal, Spacing = 14, Padding = 12,
        BackgroundColor = Color.FromArgb(38, 44, 50) };
    private readonly TextArea mirror = new() { ReadOnly = true, Wrap = false, Height = 135,
        BackgroundColor = Color.FromArgb(19, 25, 32), TextColor = Color.FromArgb(178, 232, 189),
        Font = new Font(FontFamilies.Monospace, 11) };
    private readonly ListBox sections = new() { Width = 185 };
    private readonly Panel editor = new();
    private readonly Label readiness = new();
    private readonly Label result = new() { Wrap = WrapMode.Word };
    private string[] ports = [];
    private string[] physicalPorts = [];
    private readonly StackLayout serialCards = new() { Spacing = 6, HorizontalContentAlignment = HorizontalAlignment.Stretch };
    private readonly Label hardwareResult = new() { Wrap = WrapMode.Word };
    private readonly System.Collections.Generic.List<Button> cardActions = new();
    private readonly System.Collections.Generic.List<DropDown> cardChoices = new();
    private string? serialLayout;
    private string? configSignature;
    internal void ShowConfig() => tabs.SelectedIndex = 1;
    internal void ShowPhysical() => tabs.SelectedIndex = 0;
    internal void ShowCli() => tabs.SelectedIndex = 2;
    private Action updateEditor = () => { };

    internal static bool Supports(string? kind) => HasTopologyHostname(kind) || kind == "Firewall";

    internal GtkNetworkDeviceConsole(string id, GtkDeviceConsole terminal, Form owner, Func<JsonObject?> current,
        Func<object?> getLab, Func<Form[]> peers, Action changed, Action<string> rename)
    {
        this.id = id;
        this.terminal = terminal;
        this.current = current;
        this.getLab = getLab;
        this.changed = changed;
        Owner = owner;
        ClientSize = new Size(900, 620);
        MinimumSize = new Size(620, 410);
        Title = "Device Console — " + Text(current(), "name") + " (simulated)";
        terminal.AddWindowMenus(this, peers, ShowPhysical);
        power.Click += (_, _) => Apply(() =>
        {
            Invoke(getLab()!, "SetPower", id, Text(current(), "state") == "Off");
            changed();
            RefreshDevice();
        });
        var physical = new DynamicLayout { Padding = 18, Spacing = new Size(8, 10) };
        physical.AddRow(physicalHeading);
        physical.AddRow(new Scrollable { Content = jacks, Height = 80, ExpandContentWidth = true, Border = BorderType.None });
        physical.AddRow(powerState);
        physical.AddRow(power, null);
        physical.AddRow(new Label { Text = "Power-on loads the startup configuration. Save running configuration to NVRAM before powering off.", Wrap = WrapMode.Word });
        physical.AddRow(serialCards);
        physical.AddRow(hardwareResult);
        physical.Add(null, yscale: true);

        sections.SelectedIndexChanged += (_, _) => RebuildEditor(rename);
        var configBody = new StackLayout
        {
            Orientation = Orientation.Horizontal, VerticalContentAlignment = VerticalAlignment.Stretch, Spacing = 12,
            Items = { sections, new StackLayoutItem(new Scrollable { Content = editor, Border = BorderType.None, ExpandContentWidth = true }, true) }
        };
        var config = new StackLayout { Padding = 10, Spacing = 7, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Items = { readiness, new StackLayoutItem(configBody, true), result, new Label { Text = "CLI console (read-only)" }, mirror } };
        tabs.Pages.Add(new TabPage { Text = "Physical", Content = new Scrollable { Content = physical, ExpandContentWidth = true, Border = BorderType.None } });
        tabs.Pages.Add(new TabPage { Text = "Config", Content = config });
        tabs.Pages.Add(new TabPage { Text = "CLI", Content = terminal });
        tabs.SelectedIndex = 2;
        tabs.SelectedIndexChanged += (_, _) =>
        {
            RefreshDevice();
            if (tabs.SelectedIndex == 2) terminal.FocusInput();
        };
        terminal.DisplayChanged += SyncMirror;
        Closing += (_, _) => { closing = true; terminal.StopScrolling(); terminal.StopBootOutput(); };
        Closed += (_, _) => terminal.DisplayChanged -= SyncMirror;
        Shown += (_, _) => terminal.FocusInput();
        var retry = new Button { Text = "Retry refresh" };
        retry.Click += (_, _) =>
        {
            refreshPaused = false;
            refreshNotice.Visible = false;
            RefreshDevice();
        };
        refreshNotice.Content = new StackLayout
        {
            Orientation = Orientation.Horizontal, Spacing = 8, Padding = new Padding(8, 4),
            Items = { new StackLayoutItem(refreshWarning, true), retry }
        };
        Content = new StackLayout { Spacing = 4, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Items = { new Panel { Padding = new Padding(8, 4), Content = identity }, refreshNotice, new StackLayoutItem(tabs, true) } };
        RefreshDevice();
        if (sections.SelectedIndex < 0)
        {
            sections.DataStore = new[] { "Global Settings" }.Concat(ports).ToArray();
            sections.SelectedIndex = 0;
        }
    }

    private static string Text(JsonNode? node, string key) => (string?)node?[key] ?? "";
    private static object? Invoke(object target, string method, params object?[] args) =>
        target.GetType().GetMethod(method, Members)!.Invoke(target, args);
    internal static void RenameDevice(object lab, string id, string name)
    {
        var device = Invoke(lab, "Device", id)!;
        device.GetType().GetProperty("Name")!.SetValue(device, name);
        device.GetType().GetProperty("UseDisplayName")?.SetValue(device, true);
    }

    private object Router()
    {
        var lab = getLab()!;
        return Invoke(lab, "Router", Invoke(lab, "Device", id))!;
    }

    private JsonObject? Configuration() => getLab() is { } lab &&
        Invoke(lab, "Configuration", id) is string json ? JsonNode.Parse(json)?.AsObject() : null;

    internal void RefreshDevice()
    {
        if (refreshPaused || closing || IsDisposed) return;
        try { RefreshDeviceCore(); }
        catch (Exception error)
        {
            refreshPaused = true;
            Console.Error.WriteLine($"GTK device {id} refresh failed: {error}");
            refreshWarning.Text = "Device refresh paused. " + error.GetBaseException().Message;
            refreshNotice.Visible = true;
        }
    }

    private void RefreshDeviceCore()
    {
        if (current() is not { } device || getLab() is not { } lab) return;
        string state = Text(device, "state");
        string name = Text(device, "name");
        string kind = Text(device, "kind");
        RefreshBootState(state, kind);
        var configuration = Configuration();
        string hostname = Text(configuration, "Hostname");
        SetText(identity, $"Topology: {name}    CLI: {hostname}");
        SetText(physicalHeading, "Physical — " + name);
        SetText(powerState, "State: " + (state == "Off" ? "Powered off" : state == "Starting" ? "Starting" : "Powered on"));
        SetText(readiness, state == "Off" ? "Device is powered off. Display Name remains available." :
            terminal.CliReady ? "" : "Wait for startup to finish, then press Return in the CLI.");
        string action = state == "Off" ? "Power On" : "Power Off";
        if (power.Text != action) power.Text = action;
        power.Enabled = (bool?)device["power"] == true;
        var model = Invoke(lab, "Device", id);
        RefreshSerialCards(model, state == "Off");
        var available = model?.GetType().GetProperty("Interfaces")?.GetValue(model) as System.Collections.Generic.IEnumerable<string>;
        var nextPhysical = available?.Where(port => !IsVirtualPort(port)).ToArray() ?? [];
        var nextPorts = (available ?? []).Concat((configuration?["Running"] as JsonObject)?.Select(entry => entry.Key) ?? [])
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (!ports.SequenceEqual(nextPorts))
        {
            string? selected = sections.SelectedValue as string;
            ports = nextPorts;
            var choices = new[] { "Global Settings" }.Concat(ports).ToArray();
            sections.DataStore = choices;
            sections.SelectedIndex = Math.Max(0, Array.IndexOf(choices, selected));
        }
        if (!physicalPorts.SequenceEqual(nextPhysical))
        {
            physicalPorts = nextPhysical;
            jacks.Items.Clear();
            foreach (string port in physicalPorts)
            {
                var jack = new StackLayout { Spacing = 4, HorizontalContentAlignment = HorizontalAlignment.Center };
                jack.Items.Add(new Panel { Width = 42, Height = 25, Padding = 3, BackgroundColor = Colors.Silver,
                    Content = new Panel { BackgroundColor = Colors.Black } });
                jack.Items.Add(new Label { Text = port, TextColor = Colors.White });
                jacks.Items.Add(jack);
            }
        }
        updateEditor();
        SyncMirror();
    }

    internal static JsonNode? ReadDeviceHardware(object lab, string id, string property)
    {
        var device = Invoke(lab, "Device", id)!;
        var value = device.GetType().GetProperty(property, Members)!.GetValue(device);
        return System.Text.Json.JsonSerializer.SerializeToNode(value);
    }

    internal static bool HasTopologyHostname(string? kind) => kind is
        "Router" or "Switch" or "Layer3Switch" or "Cisco2811" or "Cisco2911" or
        "Catalyst2960" or "Catalyst3650" or "NexusSwitch";

    internal void RefreshBootState()
    {
        if (!closing && !IsDisposed && current() is { } device)
            RefreshBootState(Text(device, "state"), Text(device, "kind"));
    }

    private void RefreshBootState(string state, string kind)
    {
        if (getLab() is { } lab) RefreshConsolePower(terminal, lab, id, state, kind);
    }

    internal static void RefreshConsolePower(GtkDeviceConsole terminal, object lab, string id, string state, string kind)
    {
        terminal.SetPowerState(state, kind switch
        {
            "Router" or "Cisco2811" or "Cisco2911" => "router",
            "Firewall" => "Cisco ASA",
            _ => "switch"
        }, () =>
        {
            var engine = Invoke(lab, "Router", Invoke(lab, "Device", id))!;
            var type = engine.GetType();
            return ((bool)type.GetProperty("LastReloadHadStartup", Members)!.GetValue(engine)!,
                (string?)type.GetProperty("MotdBanner", Members)!.GetValue(engine) ?? "",
                ReadHostname(lab, id) ?? "");
        });
    }

    internal static string? ReadHostname(object lab, string id)
    {
        var device = Invoke(lab, "Device", id)!;
        var cli = device.GetType().GetProperty("Cli", Members)!.GetValue(device);
        return (string?)cli?.GetType().GetProperty("Hostname", Members)!.GetValue(cli);
    }

    private void RefreshSerialCards(object? device, bool poweredOff)
    {
        if (device == null ||
            device.GetType().GetProperty("ComponentModel")?.GetValue(device) is not string model ||
            model is not ("Cisco2811" or "Cisco2911")) return;

        var rules = device.GetType().Assembly.GetType(device.GetType().Namespace + ".TopologyConnectionRules", true)!;
        const BindingFlags methods = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        var installed = (System.Collections.Generic.IDictionary<int, string>)device.GetType()
            .GetProperty("SerialCards")!.GetValue(device)!;
        string signature = model + ":" + string.Join(";", installed.OrderBy(card => card.Key));
        if (serialLayout != signature)
        {
            serialLayout = signature;
            serialCards.Items.Clear();
            cardActions.Clear();
            cardChoices.Clear();
            serialCards.Items.Add(new Label { Text = "Serial cards — power off to install or remove", Font = SystemFonts.Bold(12) });
            var compatible = rules.GetMethod("SerialCards", methods)!;
            var configure = rules.GetMethod("SetSerialCard", methods)!;
            for (int slot = 0; slot < 5; slot++)
            {
                int slotNumber = slot;
                var options = (string[])compatible.Invoke(null, [model, slotNumber])!;
                if (options.Length == 0) continue;

                string[] cards = ["Empty", .. options];
                string existing = installed.TryGetValue(slotNumber, out string? card) ? card : "Empty";
                var choice = new DropDown { DataStore = cards, SelectedIndex = Math.Max(0, Array.IndexOf(cards, existing)), Width = 115 };
                var apply = new Button { Text = "Apply card" };
                apply.Click += (_, _) =>
                {
                    try
                    {
                        if (Text(current(), "state") != "Off" || getLab() is not { } activeLab || RuntimeDevice() is not { } activeDevice) return;
                        var topology = activeLab.GetType().GetField("attempt", Members)!.GetValue(activeLab);
                        string selected = choice.SelectedIndex <= 0 ? "" : cards[choice.SelectedIndex];
                        string? error = (string?)configure.Invoke(null, [topology, activeDevice, slotNumber, selected]);
                        if (error != null) { hardwareResult.Text = error; return; }
                        hardwareResult.Text = selected.Length == 0 ? "Serial slot is empty." : selected + " installed.";
                        changed();
                        // Rebuild the slot controls only after GTK finishes dispatching this button click.
                        Application.Instance.AsyncInvoke(() => { if (!IsDisposed && Visible) RefreshDevice(); });
                    }
                    catch (Exception error) { hardwareResult.Text = error.GetBaseException().Message; }
                };
                cardActions.Add(apply);
                cardChoices.Add(choice);
                serialCards.Items.Add(new StackLayout { Orientation = Orientation.Horizontal, Spacing = 8,
                    Items = { new Label { Text = slot == 4 ? "NM slot 1" : $"WAN slot {slot + 1}", Width = 95 }, choice, apply } });
            }
        }
        foreach (var control in cardActions.Cast<Control>().Concat(cardChoices))
            if (control.Enabled != poweredOff) control.Enabled = poweredOff;
    }

    private static bool IsVirtualPort(string port) => new[] { "Loopback", "Vlan", "Tunnel", "Port-channel" }
        .Any(prefix => port.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));

    private object? RuntimeDevice() => getLab() is { } lab ? Invoke(lab, "Device", id) : null;
    private static object? DeviceCommand(object device, string method, params object?[] args) =>
        device.GetType().Assembly.GetType(device.GetType().Namespace + ".TopologyDeviceConfigCommands", true)!
            .GetMethod(method, BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)!.Invoke(null, args);

    private bool PortOperational(object device, string port)
    {
        var lab = getLab()!;
        var topology = lab.GetType().GetField("attempt", Members)!.GetValue(lab);
        return (bool)device.GetType().Assembly.GetType(device.GetType().Namespace + ".TopologyLinkRuntime", true)!
            .GetMethod("IsIpMapPortOperational", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)!
            .Invoke(null, [topology, device, port])!;
    }

    private static void SetText(Label label, string text) { if (label.Text != text) label.Text = text; }
    private void SyncMirror()
    {
        if (tabs.SelectedIndex != 1 || mirror.Text == terminal.DisplayText) return;
        mirror.Text = terminal.DisplayText;
        mirror.CaretIndex = mirror.Text.Length;
    }

    private void Apply(Action action)
    {
        try { action(); }
        catch (Exception error)
        {
            Console.Error.WriteLine($"GTK device {id} action failed: {error}");
            result.Text = error.GetBaseException().Message;
        }
    }

    private void RebuildEditor(Action<string> rename)
    {
        if (sections.SelectedIndex < 0) return;
        configSignature = null;
        var form = new DynamicLayout { Padding = 6, Spacing = new Size(8, 7) };
        var editable = new System.Collections.Generic.List<Control>();
        TextBox Field(string label, bool needsPower = true)
        {
            var box = new TextBox();
            form.AddRow(new Label { Text = label });
            form.Add(box);
            if (needsPower) editable.Add(box);
            return box;
        }
        Button Button(string label, Action action)
        {
            var button = new Button { Text = label };
            button.Click += (_, _) => Apply(() => { if (terminal.CliReady) action(); });
            editable.Add(button);
            return button;
        }
        void Bind(TextBox box, Action change)
        {
            box.KeyDown += (_, e) => { if (e.Key == Keys.Enter) { e.Handled = true; Apply(change); } };
            box.LostFocus += (_, _) => Apply(change);
        }
        void Fill(TextBox box, string value)
        {
            if (!box.HasFocus && box.Text != value) box.Text = value;
        }

        if (sections.SelectedIndex == 0)
        {
            form.AddRow(new Label { Text = "Global Settings", Font = SystemFonts.Bold(16) });
            form.AddRow(new Label { Text = "Press Enter or leave a field to apply. Display Name and CLI Hostname are independent.", Wrap = WrapMode.Word });
            var display = Field("Display Name", needsPower: false);
            var hostname = Field("CLI Hostname");
            Bind(display, () =>
            {
                string name = display.Text.Trim();
                if (name.Length == 0 || name == Text(current(), "name")) return;
                rename(name);
                changed();
                RefreshDevice();
            });
            Bind(hostname, () =>
            {
                string name = hostname.Text.Trim();
                if (!terminal.CliReady || name == Text(Configuration(), "Hostname")) return;
                if (name.Length is < 1 or > 63 || name.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_')))
                    throw new InvalidOperationException("Use 1 to 63 letters, digits, hyphens or underscores for the hostname.");
                ExecuteConfig(["hostname " + name], true);
            });
            form.AddRow(new Label { Text = "NVRAM" }, Button("Erase…", () =>
            {
                if (MessageBox.Show(this, "Erase this device’s startup configuration?", "Erase NVRAM", MessageBoxButtons.YesNo) != DialogResult.Yes) return;
                var args = new object?[] { null };
                var ok = (bool)Invoke(Router(), "EraseLocalStartup", args)!;
                ReportConfig(ok, args[0] as string);
            }), Button("Save Startup", () => ExecuteConfig(["copy running-config startup-config"], false)), null);
            form.AddRow(new Label { Text = "Startup Config" }, Button("Load…", () => ImportConfig(true)),
                Button("Export…", () => ExportConfig(true)), Button("View Startup", () => ViewConfig(true)), null);
            form.AddRow(new Label { Text = "Running Config" }, Button("Export…", () => ExportConfig(false)),
                Button("Merge…", () => ImportConfig(false)), Button("View Running", () => ViewConfig(false)), null);
            var model = RuntimeDevice();
            string? componentModel = model?.GetType().GetProperty("ComponentModel")?.GetValue(model) as string;
            form.AddRow(new Label { Text = $"Device: {Text(current(), "kind")}    Model: {componentModel}    ID: {id}", Wrap = WrapMode.Word });
            updateEditor = () =>
            {
                Fill(display, Text(current(), "name"));
                Fill(hostname, Text(Configuration(), "Hostname"));
                UpdateEnabled();
            };
        }
        else
        {
            string port = ports[sections.SelectedIndex - 1];
            form.AddRow(new Label { Text = port, Font = SystemFonts.Bold(16) });
            var link = new Label();
            form.AddRow(link);
            var enabled = new CheckBox { Text = "Port On" };
            form.AddRow(enabled, null);
            var runtime = RuntimeDevice();
            bool nexus = runtime != null && (bool)DeviceCommand(runtime, "NexusEthernet", runtime, port)!;
            var routed = new CheckBox { Text = "Routed Port (no switchport)" };
            if (nexus)
            {
                form.AddRow(routed, null);
                form.AddRow(new Label { Text = "Changing port mode clears IPv4 settings and interface routing bindings.", Wrap = WrapMode.Word });
            }
            var address = Field("IPv4 Address", needsPower: false);
            var mask = Field("Subnet Mask", needsPower: false);
            var description = Field("Description");
            var apply = Button("Apply Interface Settings", () =>
            {
                string ip = address.Text.Trim(), subnet = mask.Text.Trim(), label = description.Text.Trim();
                if ((ip.Length > 0 || subnet.Length > 0) && CanAddress() && (!IsIpv4(ip) || !IsIpv4(subnet)))
                    throw new InvalidOperationException("Enter a valid IPv4 address and subnet mask.");
                if (label.Any(char.IsControl)) throw new InvalidOperationException("Use a single-line description.");
                var commands = new System.Collections.Generic.List<string> { "interface " + port };
                if (CanAddress() && ip.Length > 0) commands.Add("ip address " + ip + " " + subnet);
                commands.Add(label.Length == 0 ? "no description" : "description " + label);
                ExecuteConfig(commands.ToArray(), true);
            });
            var removeIp = Button("Remove IPv4", () => ExecuteConfig(["interface " + port, "no ip address"], true));
            editable.Remove(removeIp);
            form.AddRow(apply, removeIp, null);
            if (Text(current(), "kind") == "Switch")
                form.AddRow(new Label { Text = "Layer 2 switch ports use VLAN interfaces for IP addressing.", Wrap = WrapMode.Word });
            bool CanAddress() => RuntimeDevice() is { } device &&
                (bool)DeviceCommand(device, "SupportsAddress", device, port)!;
            bool refreshingPort = false;
            enabled.CheckedChanged += (_, _) => Apply(() =>
            {
                if (!refreshingPort && terminal.CliReady)
                    ExecuteConfig(["interface " + port, enabled.Checked == true ? "no shutdown" : "shutdown"], true);
            });
            routed.CheckedChanged += (_, _) => Apply(() =>
            {
                if (!refreshingPort && terminal.CliReady)
                    ExecuteConfig(["interface " + port, routed.Checked == true ? "no switchport" : "switchport"], true);
            });
            updateEditor = () =>
            {
                var config = Configuration()?["Running"]?[port];
                bool adminUp = (bool?)config?["AdminUp"] == true;
                var device = RuntimeDevice();
                string mac = device == null ? "" : (string?)Invoke(device, "MacAddressFor", port) ?? "";
                bool operational = adminUp && Text(current(), "state") == "On" && device != null && PortOperational(device, port);
                SetText(link, $"Administrative: {(adminUp ? "On" : "Off")}   Link: {(operational ? "Up" : "Down")}\nMAC: {mac}");
                string signature = config?.ToJsonString() ?? "";
                if (signature != configSignature)
                {
                    configSignature = signature;
                    string ip = Text(config, "Address");
                    Fill(address, ip == "unassigned" ? "" : ip);
                    Fill(mask, Text(config, "Mask"));
                    Fill(description, Text(config, "Description"));
                    refreshingPort = true;
                    try
                    {
                        enabled.Checked = adminUp;
                        routed.Checked = (bool?)config?["RoutedPort"] == true;
                    }
                    finally { refreshingPort = false; }
                }
                UpdateEnabled();
                bool allowIp = terminal.CliReady && CanAddress();
                foreach (var control in new Control[] { address, mask, removeIp })
                    if (control.Enabled != allowIp) control.Enabled = allowIp;
                enabled.Enabled = routed.Enabled = terminal.CliReady;
            };
        }
        editor.Content = form;
        updateEditor();
        void UpdateEnabled()
        {
            foreach (var control in editable)
                if (control.Enabled != terminal.CliReady) control.Enabled = terminal.CliReady;
        }
    }

    private static bool IsIpv4(string text) => System.Net.IPAddress.TryParse(text, out var ip) &&
        ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork && text.Count(character => character == '.') == 3;

    private void ExecuteConfig(string[] commands, bool configuration)
    {
        var args = new object?[] { commands, configuration, null };
        var ok = (bool)Invoke(Router(), "ExecuteLocalConfigAction", args)!;
        ReportConfig(ok, args[2] as string);
    }

    private void ReportConfig(bool success, string? output)
    {
        terminal.RecordConfiguration(output ?? "");
        result.Text = success ? "Configuration updated." : output ?? "Configuration update failed.";
        changed();
        RefreshDevice();
    }

    private string ExportText(bool startup) => (string)Invoke(Router(), "ExportLocalConfiguration", startup)!;
    private void ViewConfig(bool startup)
    {
        var text = new TextArea { Text = ExportText(startup), ReadOnly = true, Wrap = false, Font = new Font(FontFamilies.Monospace, 11) };
        new Form { Title = startup ? "Startup Configuration" : "Running Configuration", Owner = this,
            ClientSize = new Size(680, 490), Content = text }.Show();
    }
    private void ExportConfig(bool startup)
    {
        using var dialog = new SaveFileDialog { FileName = startup ? "startup-config.txt" : "running-config.txt" };
        dialog.Filters.Add(new FileFilter("Configuration files", ".txt", ".cfg"));
        if (dialog.ShowDialog(this) == DialogResult.Ok) File.WriteAllText(dialog.FileName, ExportText(startup));
    }
    private void ImportConfig(bool startup)
    {
        using var dialog = new OpenFileDialog();
        dialog.Filters.Add(new FileFilter("Configuration files", ".txt", ".cfg"));
        if (dialog.ShowDialog(this) != DialogResult.Ok) return;
        var router = Router();
        var args = new object?[] { File.ReadAllText(dialog.FileName), null };
        if (startup)
        {
            bool ok = (bool)Invoke(router, "LoadLocalStartup", args)!;
            ReportConfig(ok, args[1] as string);
        }
        else
        {
            var commands = (string[]?)Invoke(router, "PrepareLocalConfigImport", args);
            if (commands == null || commands.Length == 0) { result.Text = args[1] as string ?? "No configuration commands."; return; }
            ExecuteConfig(commands, true);
        }
    }
}
#endif
