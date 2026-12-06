#if !ETO_WPF
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Eto.Drawing;
using Eto.Forms;

namespace ExamCreator_Eto.Forms;

internal sealed partial class GtkDeviceSettings
{
    private const string Wireless = "TopologyWireless";
    private const string Controller = "TopologyWirelessController";

    private void AddWirelessInfrastructure(JsonObject snapshot, string kind)
    {
        bool controller = kind == "WirelessLANController";
        Title = Value(snapshot, "Name") + (controller ? " — Wireless LAN Controller" : " — Wireless Access Point");
        if (controller)
        {
            ClientSize = new Size(840, 610);
            MinimumSize = new Size(550, 450);
            tabs.Pages.Add(new TabPage { Text = "Controller", Content = ControllerPage(snapshot) });
            tabs.Pages.Add(new TabPage { Text = "Console", Content = ControllerConsole() });
        }
        else
        {
            tabs.Pages.Add(new TabPage { Text = "Access Point", Content = AccessPointPage(snapshot) });
        }
    }

    private static string WirelessAddress(JsonNode? cli, string port)
    {
        string address = Value(cli?["Running"]?[port], "Address");
        return address == "unassigned" ? "" : address;
    }

    private Control AccessPointPage(JsonObject snapshot)
    {
        var cli = snapshot["Cli"];
        var controllerIp = Text(Value(cli, "WirelessControllerAddress"));
        var address = Text(WirelessAddress(cli, "Ethernet0"));
        var mask = Text(Value(cli?["Running"]?["Ethernet0"], "Mask", "255.255.255.0"));
        if (string.IsNullOrWhiteSpace(mask.Text)) mask.Text = "255.255.255.0";
        var lightweight = Check("Lightweight AP", controllerIp.Text.Length > 0);
        var linkState = new Label { Wrap = WrapMode.Word };
        var enabled = Check("Enable wireless radio", (bool?)cli?["Wireless"]?["Enabled"] == true);
        var ssid = Text(Value(cli?["Wireless"], "Ssid"));
        var password = new PasswordBox();
        var autonomous = new DynamicLayout { Padding = new Padding(0, 10, 0, 0), Spacing = new Size(8, 7) };

        void RefreshMode()
        {
            var (_, topology, device) = HostContext();
            string configured = Value(Settings()["Cli"], "WirelessControllerAddress");
            autonomous.Visible = configured.Length == 0;
            var joined = HostStatic(device, Controller, "JoinedController", topology, device);
            linkState.Text = configured.Length == 0 ? "Mode: Autonomous" : joined != null
                ? $"Joined {WirelessName(joined)}. Configure the WLAN on the controller."
                : $"Waiting to join {configured}. Check the management addresses and cable path.";
        }
        var applyMode = Button("Apply AP mode", () => RunHostAction(() =>
        {
            string target = lightweight.Checked == true ? controllerIp.Text.Trim() : "";
            if (lightweight.Checked == true && target.Length == 0)
            {
                linkState.Text = "Enter the controller management IPv4 address.";
                return;
            }
            var (_, topology, ap) = HostContext();
            string? error = (string?)HostStatic(ap, Controller, "SetAccessPointMode", topology, ap,
                target, address.Text.Trim(), mask.Text.Trim());
            if (error != null) { linkState.Text = error; return; }
            RefreshMode();
            changed();
        }));
        var applyRadio = Button("Apply", () => RunHostAction(() =>
        {
            var (_, topology, ap) = HostContext();
            string? error = (string?)HostStatic(ap, Wireless, "Configure", topology, ap, enabled.Checked == true,
                ssid.Text, password.Text);
            status.Text = error ?? "Wireless settings saved.";
            if (error != null) return;
            password.Text = "";
            changed();
        }));
        autonomous.AddRow(enabled, null);
        autonomous.AddRow(new Label { Text = "SSID" }, ssid);
        autonomous.AddRow(new Label { Text = "WPA2-PSK passphrase" }, password);
        autonomous.AddRow(new Label { Text = "Leave the passphrase blank to keep the existing key for the same SSID.", Wrap = WrapMode.Word });
        autonomous.AddRow(applyRadio, null);
        var page = new DynamicLayout { Padding = 12, Spacing = new Size(8, 8) };
        page.AddRow(lightweight, null);
        page.AddRow(new Label { Text = "Controller management IPv4" }, controllerIp);
        page.AddRow(new Label { Text = "AP management IPv4" }, address);
        page.AddRow(new Label { Text = "Management subnet mask" }, mask);
        page.AddRow(applyMode, Button("Refresh join status", () => RunHostAction(RefreshMode)), null);
        page.AddRow(linkState);
        page.Add(autonomous);
        page.Add(null, yscale: true);
        RunHostAction(RefreshMode);
        return new Scrollable { Content = page, ExpandContentWidth = true };
    }

    private Control ControllerPage(JsonObject snapshot)
    {
        var cli = snapshot["Cli"];
        var setup = cli?["WirelessController"];
        var wlan = setup?["Wlan"];
        var radius = wlan?["Radius"];
        var management = Text(WirelessAddress(cli, "Ethernet0"));
        var mask = Text(Value(cli?["Running"]?["Ethernet0"], "Mask", "255.255.255.0"));
        if (string.IsNullOrWhiteSpace(mask.Text)) mask.Text = "255.255.255.0";
        var gateway = Text(Value(cli, "DefaultGateway"));
        var vlan = new NumericStepper { MinValue = 1, MaxValue = 4094, Value = Math.Max(1, (int?)setup?["ClientVlan"] ?? 1) };
        var ssid = Text(Value(wlan, "Ssid"));
        var enabled = Check("Enable WLAN", (bool?)wlan?["Enabled"] == true);
        var security = Select(["WPA2-PSK", "WPA2-Enterprise (802.1X)"], radius == null ? 0 : 1);
        var passphrase = new PasswordBox();
        var radiusAddress = Text(Value(radius, "Address"));
        var radiusKey = new PasswordBox();
        void RefreshSecurity()
        {
            bool enterprise = security.SelectedIndex == 1;
            passphrase.Enabled = !enterprise;
            radiusAddress.Enabled = radiusKey.Enabled = enterprise;
        }
        security.SelectedIndexChanged += (_, _) => RefreshSecurity();
        RefreshSecurity();

        var summary = new Label { Wrap = WrapMode.Word };
        var aps = WirelessGrid(("AP", 180), ("Management IPv4", 150));
        var clients = WirelessGrid(("Client", 150), ("AP", 155), ("IPv4 address", 150));
        void RefreshMonitor()
        {
            var (_, topology, controller) = HostContext();
            var devices = ((IEnumerable)Member(topology, "Devices")!).Cast<object>().ToArray();
            var joined = devices.Where(item => ReferenceEquals(HostStatic(controller, Controller, "JoinedController", topology, item), controller)).ToArray();
            var associated = devices.Where(item => (bool)HostStatic(controller, Wireless, "Client", item)!)
                .Select(item => (Device: item, Ap: HostStatic(controller, Wireless, "ConnectedAccessPoint", topology, item)))
                .Where(item => item.Ap != null && joined.Contains(item.Ap)).ToArray();
            aps.DataStore = joined.Select(ap => new[] { WirelessName(ap), RuntimeAddress(ap, "Ethernet0") }).ToArray();
            clients.DataStore = associated.Select(item => new[] { WirelessName(item.Device), WirelessName(item.Ap!),
                RuntimeAddress(item.Device, "WiFi0") }).ToArray();
            var current = Settings()["Cli"];
            var config = current?["WirelessController"]?["Wlan"];
            string network = (bool?)config?["Enabled"] == true ? Value(config, "Ssid") : "Disabled";
            summary.Text = $"{WirelessName(controller)} · Management IPv4 {RuntimeAddress(controller, "Ethernet0")}\n" +
                $"WLAN {network} · Access points {joined.Length} · Clients {associated.Length}";
        }
        var monitor = new DynamicLayout { Padding = 12, Spacing = new Size(6, 8) };
        monitor.AddRow(summary);
        monitor.AddRow(Button("Refresh", () => RunHostAction(RefreshMonitor)), null);
        monitor.AddRow(new Label { Text = "Joined access points" });
        monitor.Add(aps, yscale: true);
        monitor.AddRow(new Label { Text = "Associated clients" });
        monitor.Add(clients, yscale: true);

        var wlanTabs = new TabControl
        {
            Pages =
            {
                new TabPage { Text = "General", Content = SettingsPage(("SSID", ssid), ("Tagged client VLAN", vlan),
                    ("", enabled), ("", new Label { Text = "Client traffic is centrally switched at the controller.", Wrap = WrapMode.Word })) },
                new TabPage { Text = "Security", Content = SettingsPage(("Security mode", security),
                    ("WPA2-PSK passphrase", passphrase), ("RADIUS server IPv4", radiusAddress), ("RADIUS shared secret", radiusKey),
                    ("", new Label { Text = "Leave the key blank to keep it for the same SSID or RADIUS server.", Wrap = WrapMode.Word })) }
            }
        };
        var sections = new TabControl
        {
            Pages =
            {
                new TabPage { Text = "Monitor", Content = monitor },
                new TabPage { Text = "WLAN", Content = wlanTabs },
                new TabPage { Text = "Interfaces", Content = SettingsPage(
                    ("", new Label { Text = "Ethernet0 carries untagged management and tagged client traffic.", Wrap = WrapMode.Word }),
                    ("Management IPv4", management), ("Management subnet mask", mask), ("Management default gateway", gateway)) }
            }
        };
        sections.SelectedIndexChanged += (_, _) => { if (sections.SelectedIndex == 0) RunHostAction(RefreshMonitor); };
        var apply = Button("Apply controller settings", () => RunHostAction(() =>
        {
            var (_, topology, controller) = HostContext();
            string? error = (string?)HostStatic(controller, Controller, "Configure", topology, controller, management.Text.Trim(),
                mask.Text.Trim(), (int)vlan.Value, enabled.Checked == true, ssid.Text, passphrase.Text, gateway.Text.Trim(),
                security.SelectedIndex == 1, radiusAddress.Text.Trim(), radiusKey.Text);
            status.Text = error ?? "Controller settings saved.";
            if (error != null) return;
            passphrase.Text = radiusKey.Text = "";
            changed();
            RefreshMonitor();
        }));
        var page = new DynamicLayout { Padding = 8, Spacing = new Size(6, 8) };
        page.Add(sections, yscale: true);
        page.AddRow(apply, null);
        RunHostAction(RefreshMonitor);
        return page;
    }

    private static GridView WirelessGrid(params (string Heading, int Width)[] columns)
    {
        var grid = new GridView { ShowHeader = true, Height = 105 };
        for (int i = 0; i < columns.Length; i++)
            grid.Columns.Add(new GridColumn { HeaderText = columns[i].Heading, Width = columns[i].Width,
                Expand = i == columns.Length - 1, DataCell = new TextBoxCell(i) });
        return grid;
    }

    private static string WirelessName(object device) => (string?)Member(device, "DisplayHostname") ??
        (string?)Member(device, "Name") ?? "";

    private static string RuntimeAddress(object device, string port) =>
        Member(device, "Cli") is { } cli && Member(cli, "Running") is IDictionary running && running[port] is { } entry
            ? (string?)Member(entry, "Address") ?? "unassigned" : "unassigned";

    private Control ControllerConsole()
    {
        var command = Text();
        var password = new PasswordBox();
        var output = HostOutput();
        output.Text = "Enter help to list controller commands." + Environment.NewLine;
        void Execute() => RunHostAction(() =>
        {
            string line = command.Text.Trim();
            if (line.Length == 0) return;
            var (_, topology, controller) = HostContext();
            string response = (string?)HostStatic(controller, Controller, "ConsoleCommand", topology, controller, line, password.Text) ?? "";
            Append(output, $"{WirelessName(controller)}> {line}{Environment.NewLine}{response}{Environment.NewLine}");
            command.Text = password.Text = "";
            if (response.EndsWith("settings saved.", StringComparison.Ordinal)) changed();
        });
        command.KeyDown += (_, e) => { if (e.Key == Keys.Enter) { e.Handled = true; Execute(); } };
        var layout = new DynamicLayout { Padding = 10, Spacing = new Size(6, 8) };
        layout.Add(output, yscale: true);
        layout.AddRow(new Label { Text = "Command" }, command, Button("Run", Execute));
        layout.AddRow(new Label { Text = "WPA2-PSK for the next set wlan command" }, password);
        return layout;
    }

    private Control WifiPage()
    {
        var networks = new DropDown();
        var username = Text();
        var password = new PasswordBox();
        var connection = new Label { Wrap = WrapMode.Word };
        (string Id, string Ssid, string Name, bool Enterprise)[] options = [];
        var join = new Button { Text = "Join", Enabled = false };
        var disconnect = new Button { Text = "Disconnect", Enabled = false };

        void UpdateSelection()
        {
            int index = networks.SelectedIndex;
            join.Enabled = index >= 0 && index < options.Length;
            username.Enabled = join.Enabled && options[index].Enterprise;
        }
        void RefreshConnection()
        {
            var (_, topology, client) = HostContext();
            var ap = HostStatic(client, Wireless, "ConnectedAccessPoint", topology, client);
            disconnect.Enabled = ap != null;
            if (ap == null)
            {
                connection.Text = options.Length == 0 ? "No enabled wireless networks found." : "WiFi0 is disconnected.";
                return;
            }
            var ssid = HostStatic(client, Wireless, "Ssid", topology, ap);
            string address = RuntimeAddress(client, "WiFi0");
            connection.Text = $"Connected to {ssid} on WiFi0. IPv4 address: {address}.";
        }
        void Scan()
        {
            string? selected = networks.SelectedIndex >= 0 && networks.SelectedIndex < options.Length
                ? options[networks.SelectedIndex].Id : null;
            var (_, topology, client) = HostContext();
            var connected = HostStatic(client, Wireless, "ConnectedAccessPoint", topology, client);
            selected ??= connected == null ? null : (string?)Member(connected, "Id");
            var available = ((IEnumerable)HostStatic(client, Wireless, "Scan", topology)!).Cast<object>();
            options = available.Select(ap => ((string)Member(ap, "Id")!,
                (string)HostStatic(client, Wireless, "Ssid", topology, ap)!, WirelessName(ap),
                (bool)HostStatic(client, Wireless, "Enterprise", topology, ap)!)).ToArray();
            networks.DataStore = options.Select(item =>
                $"{item.Ssid} ({item.Name}, {(item.Enterprise ? "WPA2-Enterprise" : "WPA2-PSK")})").ToArray();
            networks.SelectedIndex = options.Length == 0 ? -1 : Math.Max(0, Array.FindIndex(options, item => item.Id == selected));
            UpdateSelection();
            RefreshConnection();
        }
        networks.SelectedIndexChanged += (_, _) => UpdateSelection();
        join.Click += (_, _) => RunHostAction(() =>
        {
            if (networks.SelectedIndex < 0 || networks.SelectedIndex >= options.Length) return;
            var (lab, topology, client) = HostContext();
            var ap = CallHost(lab, "Device", options[networks.SelectedIndex].Id)!;
            string? error = (string?)HostStatic(client, Wireless, "Join", topology, client, ap, password.Text, username.Text);
            password.Text = "";
            if (error != null) { connection.Text = error; return; }
            changed();
            Scan();
        });
        disconnect.Click += (_, _) => RunHostAction(() =>
        {
            var (_, topology, client) = HostContext();
            HostStatic(client, Wireless, "Disconnect", topology, client);
            changed();
            Scan();
        });
        RunHostAction(Scan);
        return SettingsPage(("Network", networks), ("802.1X username", username), ("Wireless password or PSK", password),
            ("", Buttons(Button("Scan", () => RunHostAction(Scan)), join, disconnect)), ("", connection));
    }
}
#endif
