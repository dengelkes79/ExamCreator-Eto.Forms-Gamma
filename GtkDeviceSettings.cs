#if !ETO_WPF
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Eto.Drawing;
using Eto.Forms;

namespace ExamCreator_Eto.Forms;

internal sealed partial class GtkDeviceSettings : Form
{
    private readonly string id;
    private readonly Func<string, object[], object?> run;
    private readonly Action changed;
    private readonly Func<object?>? getLab;
    private readonly Action<string>? changedDevice;
    private TabControl? addressTabs;
    private Panel? addressHost;
    private TabPage? configPage;
    private TextBox? hostName;
    private readonly CancellationTokenSource lifetime = new();
    private readonly TabControl tabs = new();
    private readonly Label status = new() { Wrap = WrapMode.Word };

    internal static bool HasHostWindow(string? kind) => kind is "PC" or "Workstation" or "Laptop" or "ThinClient"
        or "Server" or "DNSServer" or "DHCPServer" or "WebServer" or "MailServer" or "SyslogCollector" or "Printer";
    internal static bool HasDeviceWindow(string? kind) => HasHostWindow(kind) || IsWirelessInfrastructure(kind);
    private static bool IsWirelessInfrastructure(string? kind) => kind is "WirelessAP" or "WirelessLANController";
    private static bool IsPc(string kind) => kind is "PC" or "Workstation" or "Laptop" or "ThinClient";

    internal GtkDeviceSettings(string id, Func<string, object[], object?> run, Action changed, Func<object?>? getLab = null, Action<string>? changedDevice = null)
    {
        this.id = id;
        this.run = run;
        this.changed = changed;
        this.getLab = getLab;
        this.changedDevice = changedDevice;
        var snapshot = Settings();
        string kind = (string)snapshot["Kind"]!;
        bool hostWindow = HasHostWindow(kind) && getLab != null;
        SetDeviceTitle(snapshot, kind, hostWindow);
        ClientSize = hostWindow ? new Size(840, 610) : new Size(650, 500);
        if (hostWindow) MinimumSize = new Size(550, 450);
        Resizable = true;
        Closing += (_, _) => printersWindow?.Close();
        Closed += (_, _) =>
        {
            if (lifetime.IsCancellationRequested) return;
            lifetime.Cancel();
            lifetime.Dispose();
        };

        bool endpoint = kind is "PC" or "Workstation" or "Laptop" or "ThinClient" or "Server" or "Printer"
            or "DNSServer" or "DHCPServer" or "SyslogCollector" or "WebServer" or "MailServer" or "IPPhone" or "CallManager";
        if (hostWindow) CreateHostConfig(snapshot, kind);
        if (endpoint || kind == "Cloud") AddressTabs(snapshot, kind);
        if (hostWindow)
        {
            if (kind is "Printer" or "DHCPServer" or "SyslogCollector" && addressTabs?.Pages.Count == 1 &&
                addressHost != null)
            {
                var ipv4 = addressTabs.Pages[0].Content;
                addressTabs.Pages[0].Content = null;
                addressHost.Content = ipv4;
            }
            addressTabs = null;
        }
        if (kind == "Cloud") CloudTab(snapshot);
        if (kind == "DNSServer" && !hostWindow) DnsTab(snapshot);
        if (kind == "DHCPServer") DhcpTab(snapshot);
        if (kind == "WebServer") HttpTab(snapshot);
        if (kind == "Server") AaaTab(snapshot);
        if (kind == "MailServer" && !hostWindow) MailServerTab(snapshot);
        if (kind is "IPPhone" or "CallManager") VoiceTab(snapshot, kind == "CallManager");
        if (IsWirelessInfrastructure(kind)) AddWirelessInfrastructure(snapshot, kind);
        if (hostWindow)
        {
            if (kind is not ("DHCPServer" or "SyslogCollector" or "Printer")) AddHostDesktop(kind);
            if (kind == "DNSServer") DnsTab(snapshot);
            if (kind == "MailServer") MailServerTab(snapshot, "Services");
            if (kind == "SyslogCollector") AddHostSyslog();
            if (kind == "Printer") AddPrinterTabs();
            string initial = kind switch { "DHCPServer" or "Printer" => "Config", "MailServer" => "Services", "SyslogCollector" => "Syslog", _ => "Desktop" };
            Shown += (_, _) =>
            {
                var page = tabs.Pages.FirstOrDefault(item => item.Text == initial);
                if (page != null) tabs.SelectedIndex = tabs.Pages.IndexOf(page);
            };
        }
        else
        {
            if (kind == "Laptop") tabs.Pages.Add(new TabPage { Text = "Wi-Fi", Content = WifiPage() });
            if (IsPc(kind)) tabs.Pages.Add(new TabPage { Text = "Mail Client", Content = MailClientPage(snapshot) });
        }
        if (kind == "Printer" && !hostWindow)
        {
            var output = new TextArea { ReadOnly = true };
            var refresh = Button("Refresh", () => output.Text = Action("printer", [], false));
            output.Text = Action("printer", [], false);
            tabs.Pages.Add(new TabPage { Text = "Print Queue", Content = new TableLayout
            {
                Padding = 12, Spacing = new Size(6, 6), Rows =
                { new TableRow(new TableCell(output, true)) { ScaleHeight = true }, new TableRow(refresh, null) }
            } });
        }
        if (tabs.Pages.Count == 0)
            tabs.Pages.Add(new TabPage { Text = "Interfaces", Content = new Label
            {
                Text = string.Join(Environment.NewLine, snapshot["Interfaces"]!.AsArray().Select(port => (string?)port))
            } });

        var close = Button("Close", Close);
        KeyDown += (_, e) => { if (e.Key == Keys.Escape) Close(); };
        Content = new TableLayout
        {
            Padding = 12, Spacing = new Size(6, 8),
            Rows = { new TableRow(new TableCell(tabs, true)) { ScaleHeight = true },
                new TableRow(new TableCell(status, true), close) }
        };
    }

    private JsonObject Settings() => JsonNode.Parse((string)run("DeviceSettings", [id])!)!.AsObject();

    private static string Value(JsonNode? node, string key, string fallback = "") => (string?)node?[key] ?? fallback;
    private static TextBox Text(string value = "") => new() { Text = value };
    private static CheckBox Check(string label, bool value) => new() { Text = label, Checked = value };
    private static Button Button(string label, Action click)
    {
        var button = new Button { Text = label };
        button.Click += (_, _) => click();
        return button;
    }
    private static DropDown Select(string[] items, int index = 0) =>
        new() { DataStore = items, SelectedIndex = items.Length > 0 ? index : -1 };
    private static string Selected(DropDown drop) =>
        drop.SelectedIndex >= 0 && drop.DataStore is IEnumerable<string> options
            ? options.ElementAtOrDefault(drop.SelectedIndex) ?? "" : "";
    private void AddTab(string title, params (string Label, Control Control)[] rows) =>
        (addressTabs ?? tabs).Pages.Add(new TabPage { Text = title, Content = SettingsPage(rows) });

    private static Control SettingsPage(params (string Label, Control Control)[] rows)
    {
        var layout = new DynamicLayout { Padding = 12, Spacing = new Size(8, 8) };
        foreach (var (label, control) in rows)
            layout.AddRow(new Label { Text = label }, control);
        layout.Add(null, yscale: true);
        return new Scrollable { Content = layout, ExpandContentWidth = true };
    }

    private string Action(string operation, (string Key, JsonNode? Value)[] values, bool notify = true)
    {
        var data = new JsonObject(values.Select(item => new KeyValuePair<string, JsonNode?>(item.Key, item.Value)));
        try
        {
            string response = (string)run("DeviceAction", [id, operation, data.ToJsonString()])!;
            if (notify) changed();
            return response;
        }
        catch (Exception error) { return error.GetBaseException().Message; }
    }

    private void Apply(string operation, params (string Key, JsonNode? Value)[] values) =>
        status.Text = Action(operation, values);

    private void AddressTabs(JsonObject snapshot, string kind)
    {
        var cli = snapshot["Cli"];
        string[] ports = snapshot["Interfaces"]!.AsArray().Select(port => (string)port!).ToArray();
        var port = Select(ports);
        var address = Text();
        var mask = Text();
        var gateway = Text();
        var dns = Text();
        var enabled = Check("Interface enabled", true);
        var addressing = Select(kind is "Cloud" or "DHCPServer" ? ["Static"] : ["Static", "DHCP"]);
        void UpdateV4Fields(JsonNode config, JsonNode? nic)
        {
            address.Text = Value(nic, "Address").Replace("unassigned", "");
            mask.Text = Value(nic, "Mask", "255.255.255.0");
            gateway.Text = Value(config, "DefaultGateway");
            dns.Text = Value(config, "HostDnsServer");
        }

        void LoadV4()
        {
            var config = Settings()["Cli"]!;
            var nic = config["Running"]?[Selected(port)];
            UpdateV4Fields(config, nic);
            enabled.Checked = (bool?)nic?["AdminUp"] ?? true;
            addressing.SelectedIndex = (bool?)nic?["DhcpEnabled"] == true && kind is not ("Cloud" or "DHCPServer") ? 1 : 0;
        }

        port.SelectedIndexChanged += (_, _) => LoadV4();
        LoadV4();
        if (kind is not ("Cloud" or "DHCPServer"))
        {
            void RefreshLease()
            {
                if (addressing.SelectedIndex != 1 || port.SelectedIndex < 0) return;
                var config = Settings()["Cli"]!;
                var nic = config["Running"]?[Selected(port)];
                if ((bool?)nic?["DhcpEnabled"] == true) UpdateV4Fields(config, nic);
            }

            var leaseRefresh = new UITimer { Interval = 1 };
            leaseRefresh.Elapsed += (_, _) =>
            {
                if (configPage != null && tabs.SelectedPage != configPage) return;
                RefreshLease();
            };
            tabs.SelectedIndexChanged += (_, _) =>
            {
                if (tabs.SelectedPage == configPage) RefreshLease();
            };
            Shown += (_, _) => leaseRefresh.Start();
            Closed += (_, _) =>
            {
                leaseRefresh.Stop();
                leaseRefresh.Dispose();
            };
        }
        var apply = Button("Apply", () => Apply("ipv4", ("port", Selected(port)), ("address", address.Text),
            ("mask", mask.Text), ("gateway", gateway.Text), ("dns", dns.Text), ("enabled", enabled.Checked == true),
            ("dhcp", addressing.SelectedIndex == 1)));
        var actions = new StackLayout { Orientation = Orientation.Horizontal, Spacing = 6, Items = { apply } };
        if (kind is not ("Cloud" or "DHCPServer"))
        {
            var renew = new Button { Text = "Renew DHCP" };
            var release = new Button { Text = "Release DHCP" };
            async Task LeaseAction(bool request)
            {
                renew.Enabled = release.Enabled = apply.Enabled = port.Enabled = false;
                try
                {
                    status.Text = await (Task<string>)run("RenewDeviceDhcp", [id, Selected(port), request, lifetime.Token])!;
                    if (!IsDisposed && !lifetime.IsCancellationRequested) { changed(); LoadV4(); }
                }
                catch (OperationCanceledException) { }
                catch (Exception error) { if (!IsDisposed) status.Text = error.GetBaseException().Message; }
                finally { if (!IsDisposed) renew.Enabled = release.Enabled = apply.Enabled = port.Enabled = true; }
            }
            renew.Click += async (_, _) => await LeaseAction(true);
            release.Click += async (_, _) => await LeaseAction(false);
            actions.Items.Add(renew);
            actions.Items.Add(release);
        }
        AddTab("IPv4", ("Interface", port), ("Addressing", addressing), ("Address", address), ("Subnet mask", mask),
            ("Default gateway", gateway), ("DNS server", dns), ("", enabled), ("", actions));
        if (kind == "Cloud" || getLab != null && kind is ("DHCPServer" or "SyslogCollector" or "Printer")) return;

        var port6 = Select(ports);
        var mode = Select(["Static", "Automatic (SLAAC / DHCPv6)", "Clear"]);
        var address6 = Text();
        var gateway6 = Text();
        void LoadV6()
        {
            var nic = Settings()["Cli"]?["Running"]?[Selected(port6)];
            address6.Text = Value(nic, "Ipv6Address");
            gateway6.Text = Value(nic, "Ipv6HostGateway");
            mode.SelectedIndex = (bool?)nic?["Ipv6Autoconfig"] == true ? 1 : 0;
        }
        port6.SelectedIndexChanged += (_, _) => LoadV6();
        LoadV6();
        AddTab("IPv6", ("Interface", port6), ("Addressing", mode), ("Address / prefix", address6), ("Default gateway", gateway6),
            ("", Button("Apply", () => Apply("ipv6", ("port", Selected(port6)), ("auto", mode.SelectedIndex == 1),
                ("clear", mode.SelectedIndex == 2), ("address", address6.Text), ("gateway", gateway6.Text)))));
    }

    private void CloudTab(JsonObject snapshot)
    {
        var settings = snapshot["Cli"]?["Cloud"];
        string[] modes = ["Simulated", "HostNat", "PhysicalDhcp", "EthernetBridge"];
        var mode = Select(["Simulated", "Host NAT", "Physical DHCP", "Transparent Ethernet bridge"],
            Math.Max(0, Array.IndexOf(modes, Value(settings, "Mode"))));
        string[] ports = snapshot["Interfaces"]!.AsArray().Select(port => (string)port!).ToArray();
        var port = Select(ports, Math.Max(0, Array.IndexOf(ports, Value(settings, "HostPort"))));
        var adapter = new DropDown();
        string[] adapterIds = [];
        void RefreshAdapters()
        {
            string selected = adapter.SelectedIndex >= 0 ? adapterIds[adapter.SelectedIndex] : Value(settings, "PhysicalAdapter");
            var rows = JsonNode.Parse((string)run("ConfigurationAdapters", [])!)!.AsArray();
            adapterIds = rows.Select(row => (string)row!["Id"]!).ToArray();
            adapter.DataStore = rows.Select(row => (string)row!["Name"]!).ToArray();
            adapter.SelectedIndex = Array.IndexOf(adapterIds, selected);
        }
        RefreshAdapters();
        var enabled = Check("Enable forwarding", (bool?)settings?["Enabled"] == true);
        var details = new TextArea { Height = 140, ReadOnly = true };
        void Refresh() => details.Text = Action("cloud-status", [], false);
        var apply = Button("Apply", () =>
        {
            Apply("cloud-config", ("mode", modes[mode.SelectedIndex]), ("port", Selected(port)),
                ("adapter", adapter.SelectedIndex < 0 ? "" : adapterIds[adapter.SelectedIndex]), ("enabled", enabled.Checked == true));
            Refresh();
        });
        var connect = Button("Connect", () =>
        {
            string activeMode = Value(Settings()["Cli"]?["Cloud"], "Mode");
            if (activeMode is "PhysicalDhcp" or "EthernetBridge" && MessageBox.Show(this,
                "Connect the simulated lab to the selected Ethernet adapter? Lab frames can reach devices on that network.",
                "Connect Ethernet", MessageBoxButtons.YesNo) != DialogResult.Yes) return;
            Apply("cloud-connect"); Refresh();
        });
        var disconnect = Button("Disconnect", () => { Apply("cloud-disconnect"); Refresh(); });
        Refresh();
        AddTab("Cloud", ("Mode", mode), ("Cloud interface", port), ("Ethernet adapter", adapter),
            ("", Button("Refresh adapters", RefreshAdapters)), ("", enabled),
            ("", new StackLayout { Orientation = Orientation.Horizontal, Spacing = 6, Items = { apply, connect, disconnect } }),
            ("Status", details));
    }

    private void DnsTab(JsonObject snapshot)
    {
        var configuration = snapshot["Cli"]?["DnsServer"];
        var enabled = Check("Enable DNS service", (bool?)configuration?["Enabled"] == true);
        var learn = Check("Learn DHCP records", (bool?)configuration?["LearnDhcpRecords"] == true);
        var type = Select(["A", "AAAA", "MX", "PTR"]);
        var name = Text();
        var target = Text();
        var records = new TextArea { ReadOnly = true, Height = 115 };
        void Refresh()
        {
            var dns = Settings()["Cli"]?["DnsServer"];
            records.Text = string.Join(Environment.NewLine, new[] { "Records", "AaaaRecords", "MxRecords", "PtrRecords" }
                .SelectMany(key => (dns?[key] as JsonObject ?? new JsonObject()).Select(item => item.Key + " → " + (string?)item.Value)));
        }
        void Update(bool remove)
        {
            Apply("dns", ("recordType", Selected(type)), ("name", name.Text), ("value", target.Text),
                ("remove", remove), ("enabled", enabled.Checked == true), ("learn", learn.Checked == true));
            Refresh();
        }
        Refresh();
        AddTab("DNS", ("", enabled), ("", learn), ("", Button("Apply service", () =>
            Apply("dns-service", ("enabled", enabled.Checked == true), ("learn", learn.Checked == true)))),
            ("Record type", type), ("Name or address", name), ("Record value", target), ("",
                new StackLayout { Orientation = Orientation.Horizontal, Spacing = 6, Items = { Button("Add / update", () => Update(false)),
                    Button("Remove", () => Update(true)) } }), ("Records", records));
    }

    private void DhcpTab(JsonObject snapshot)
    {
        var enabled = Check("Enable DHCP service", (bool?)snapshot["Cli"]?["Dhcp"]?["Enabled"] == true);
        var active = Check("Scope active", true);
        var name = Text();
        var network = Text();
        var mask = Text("255.255.255.0");
        var from = Text();
        var to = Text();
        var gateway = Text();
        var dns = Text();
        var domain = Text();
        var scopes = new DropDown();
        var settings = new JsonObject();
        void Refresh()
        {
            settings = Settings()["Cli"]?["Dhcp"]?["Pools"] as JsonObject ?? new JsonObject();
            scopes.DataStore = settings.Select(item => item.Key).ToArray();
        }
        scopes.SelectedIndexChanged += (_, _) =>
        {
            if (settings[Selected(scopes)] is not JsonObject pool) return;
            name.Text = Selected(scopes); network.Text = Value(pool, "Network"); mask.Text = Value(pool, "Mask");
            from.Text = Value(pool, "RangeStart"); to.Text = Value(pool, "RangeEnd"); domain.Text = Value(pool, "DomainName");
            gateway.Text = string.Join(" ", (pool["DefaultRouters"] as JsonArray ?? new JsonArray()).Select(item => (string?)item));
            dns.Text = string.Join(" ", (pool["DnsServers"] as JsonArray ?? new JsonArray()).Select(item => (string?)item));
            active.Checked = (bool?)pool["Active"] ?? true;
        };
        void Update(bool remove)
        {
            Apply("dhcp-scope", ("name", name.Text), ("network", network.Text), ("mask", mask.Text), ("start", from.Text),
                ("end", to.Text), ("gateway", gateway.Text), ("dns", dns.Text), ("domain", domain.Text),
                ("active", active.Checked == true), ("remove", remove));
            Refresh();
        }
        Refresh();
        AddTab("DHCP", ("", enabled), ("", Button("Apply service", () => Apply("dhcp-service", ("enabled", enabled.Checked == true)))),
            ("Existing scope", scopes), ("Scope name", name), ("Network", network), ("Subnet mask", mask), ("First address", from),
            ("Last address", to), ("Default gateway", gateway), ("DNS servers", dns), ("Domain", domain), ("", active),
            ("", new StackLayout { Orientation = Orientation.Horizontal, Spacing = 6,
                Items = { Button("Save scope", () => Update(false)), Button("Remove scope", () => Update(true)) } }));
    }

    private void HttpTab(JsonObject snapshot)
    {
        var config = snapshot["Cli"]?["WebServer"];
        var enabled = Check("Enable HTTP on TCP port 80", (bool?)config?["Enabled"] == true);
        var page = new TextArea { Text = Value(config, "Page"), Height = 200 };
        AddTab("HTTP", ("", enabled), ("Test page", page), ("", Button("Apply", () =>
            Apply("http", ("enabled", enabled.Checked == true), ("page", page.Text)))));
    }

    private Control BrowserPage()
    {
        var target = Text();
        var output = new TextArea { ReadOnly = true, Height = 165 };
        var layout = new DynamicLayout { Padding = 10, Spacing = new Size(8, 8) };
        void Browse() => output.Text = Action("browse", [("destination", target.Text)], false);
        target.KeyDown += (_, e) => { if (e.Key == Keys.Enter) Browse(); };
        layout.AddRow(new Label { Text = "Address" }, target, Button("Go", Browse));
        layout.Add(output, yscale: true);
        return layout;
    }
}
#endif

