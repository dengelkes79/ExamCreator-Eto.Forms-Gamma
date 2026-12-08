#if !ETO_WPF
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Eto.Drawing;
using Eto.Forms;

namespace ExamCreator_Eto.Forms;

internal sealed partial class NetworkTopologyDesigner
{
    private readonly Dictionary<string, Form> toolWindows = new(StringComparer.Ordinal);
    private readonly HashSet<Panel> pendingPaneTransfers = new();
    private bool deleteMode;
    private readonly Dictionary<string, bool> summaryExpanded = new();
    private readonly Dictionary<string, bool> ipExpanded = new();
    private readonly Dictionary<string, Label> linkLights = new();
    private readonly Dictionary<string, (Button Button, JsonObject Device, string Caption)> summaryNames = new();
    private readonly Dictionary<string, Label> ipHeaders = new();
    private readonly Dictionary<(string Id, string Port), Label> ipRows = new();
    private string? ipLayout;
    private static readonly Color UpColor = Color.FromArgb(0, 100, 0);
    private static readonly Color DownColor = Color.FromArgb(178, 34, 34);
    private static readonly Color StpColor = Color.FromArgb(170, 85, 0);

    private Form ShowTool(string key, Func<Form> create, bool independent = false)
    {
        if (toolWindows.TryGetValue(key, out var existing))
        {
            if (!existing.Visible) existing.Show();
            if (existing.WindowState == WindowState.Minimized) existing.WindowState = WindowState.Normal;
            existing.BringToFront();
            return existing;
        }
        var window = create();
        if (independent) GtkWindowControls.UseIndependentTitleBar(window, "routing-analyzer");
        else window.Owner ??= this;
        window.Closed += (_, _) => toolWindows.Remove(key);
        toolWindows.Add(key, window);
        window.Show();
        return window;
    }

    private void CloseTools()
    {
        foreach (var window in toolWindows.Values.ToArray()) window.Close();
    }

    private static Scrollable PaneScroller(Control content) => new()
    {
        Content = content, Border = BorderType.None, ExpandContentWidth = true
    };

    private void TogglePane(Panel dock, Control panel, string title, Size size)
    {
        if (!pendingPaneTransfers.Add(dock)) return;
        // The clicked GTK button belongs to the pane. Let its native signal finish before moving it.
        Application.Instance.AsyncInvoke(() =>
        {
            pendingPaneTransfers.Remove(dock);
            if (designerClosing || IsDisposed) return;
            if (toolWindows.TryGetValue(title, out var existing))
            {
                existing.Close();
                return;
            }
            dock.Content = null;
            dock.Visible = false;
            ShowTool(title, () =>
            {
                var window = new Form { Title = title, ClientSize = size, Content = panel };
                bool redock = false;
                window.Closing += (_, _) =>
                {
                    if (designerClosing || !ReferenceEquals(window.Content, panel)) return;
                    pendingPaneTransfers.Add(dock);
                    window.Content = null;
                    redock = true;
                };
                window.Closed += (_, _) =>
                {
                    if (!redock) return;
                    redock = false;
                    Application.Instance.AsyncInvoke(() =>
                    {
                        pendingPaneTransfers.Remove(dock);
                        if (designerClosing || IsDisposed || dock.IsDisposed) return;
                        dock.Content = panel;
                        dock.Visible = true;
                    });
                };
                return window;
            });
        });
    }

    private static bool MatchesCategory(Component item, string category)
    {
        return category switch
        {
            "Everything" => true,
            "Routers" => item.Kind.Contains("Router", StringComparison.OrdinalIgnoreCase),
            "Switches" => item.Kind.Contains("Switch", StringComparison.OrdinalIgnoreCase),
            "Security" => item.Kind.Contains("Firewall", StringComparison.OrdinalIgnoreCase) ||
                item.Kind.Contains("Asa", StringComparison.OrdinalIgnoreCase) ||
                item.Group.Contains("Security", StringComparison.OrdinalIgnoreCase),
            _ => !MatchesCategory(item, "Routers") && !MatchesCategory(item, "Switches") && !MatchesCategory(item, "Security")
        };
    }

    private void ToggleDeleteTool()
    {
        if (!CanEditEquipment()) return;
        if (chooseCable) return;
        bool enable = !deleteMode;
        SetTool(null, false);
        canvas.DeleteMode = deleteMode = enable;
        if (enable) toolStatus.Text = "Click a device, cable, label, or shape to delete it.";
    }

    private void DeleteCanvasItem(JsonObject item) => Edit(() =>
    {
        if (!CanEditEquipment()) return;
        string? id = (string?)item["Id"];
        bool isDevice = working["Devices"]!.AsArray().Remove(item);
        bool isLink = working["Links"]!.AsArray().Remove(item);
        if (isDevice)
        {
            foreach (var link in Links.Where(link => (string?)link["FromId"] == id || (string?)link["ToId"] == id))
                working["Links"]!.AsArray().Remove(link);
            if (working["GradingRules"] is JsonArray rules)
                foreach (var rule in rules.Where(rule => (string?)rule?["DeviceId"] == id).ToArray()) rules.Remove(rule);
        }
        if (isDevice || isLink)
        {
            if (Devices.Length == 0 || isDevice && (string?)item["Kind"] == "Cloud")
            {
                CloseConsoles();
                ResetDesignerLab();
            }
            else RemoveFromRunningTopology(isDevice && id != null ? [id] : []);
            ClearLayoutHistory();
        }
        else
        {
            (working["CanvasLabels"] as JsonArray)?.Remove(item);
            (working["DrawingShapes"] as JsonArray)?.Remove(item);
            RecordLayout();
        }
        RefreshTopology();
    });

    internal static string ShortPort(string port) => port
        .Replace("TenGigabitEthernet", "Te", StringComparison.OrdinalIgnoreCase)
        .Replace("GigabitEthernet", "G", StringComparison.OrdinalIgnoreCase)
        .Replace("FastEthernet", "Fa", StringComparison.OrdinalIgnoreCase)
        .Replace("Ethernet", "Eth", StringComparison.OrdinalIgnoreCase);

    private static string DisplayDevice(JsonObject device) => (string?)device["Name"] ?? "";

    private static StackLayout BuildIpLegend()
    {
        var legend = new StackLayout { Spacing = 1 };
        var first = new StackLayout { Orientation = Orientation.Horizontal, Spacing = 5 };
        first.Items.Add(new Label { Text = "● Up", TextColor = UpColor });
        first.Items.Add(new Label { Text = "● Down", TextColor = DownColor });
        first.Items.Add(new Label { Text = "● Shutdown / unassigned", TextColor = Colors.Gray });
        legend.Items.Add(first);
        legend.Items.Add(new Label { Text = "▲ STP non-forwarding", TextColor = StpColor });
        return legend;
    }

    private static Expander DeviceGroup(string id, Control header, Control content, Dictionary<string, bool> expanded)
    {
        var group = new Expander { Header = header, Expanded = expanded.GetValueOrDefault(id, true), Content = content };
        group.ExpandedChanged += (_, _) => expanded[id] = group.Expanded;
        return group;
    }

    private void RefreshInspector()
    {
        var devices = Devices.OrderBy(device => (string?)device["Name"], StringComparer.OrdinalIgnoreCase).ToArray();
        var links = Links;
        var names = devices.ToDictionary(device => (string)device["Id"]!, DisplayDevice);
        counts.Text = $"{devices.Length} devices · {links.Length} connections";
        summary.Items.Clear();
        linkLights.Clear();
        summaryNames.Clear();
        foreach (var device in devices)
        {
            string id = (string)device["Id"]!;
            var entries = new StackLayout { Padding = new Padding(15, 0, 0, 4), Spacing = 2 };
            foreach (var link in links.Where(link => (string?)link["FromId"] == id || (string?)link["ToId"] == id))
            {
                bool outgoing = (string?)link["FromId"] == id;
                string linkId = (string)link["Id"]!;
                string peer = (string)link[outgoing ? "ToId" : "FromId"]!;
                string left = ShortPort((string?)link[outgoing ? "FromInterface" : "ToInterface"] ?? "");
                string right = ShortPort((string?)link[outgoing ? "ToInterface" : "FromInterface"] ?? "");
                var row = new Label { Text = $"● {left} → {names.GetValueOrDefault(peer, peer)} / {right}", Wrap = WrapMode.Word };
                entries.Items.Add(row);
                linkLights[linkId + "/" + id] = row;
            }
            foreach (var port in DevicePorts(device).Where(port => !links.Any(link =>
                ((string?)link["FromId"] == id && string.Equals((string?)link["FromInterface"], port, StringComparison.OrdinalIgnoreCase)) ||
                ((string?)link["ToId"] == id && string.Equals((string?)link["ToInterface"], port, StringComparison.OrdinalIgnoreCase)))))
                entries.Items.Add(new Label { Text = $"● {ShortPort(port)} (available)", TextColor = Colors.Gray });
            string caption = $"{names[id]} ({(string?)device["Kind"]})";
            var button = Button(caption, () =>
            {
                canvas.SelectDevice(id);
                canvas.Focus();
            });
            var group = new Expander { Header = button, Expanded = summaryExpanded.GetValueOrDefault(id, true), Content = entries };
            group.ExpandedChanged += (_, _) => summaryExpanded[id] = group.Expanded;
            summaryNames[id] = (button, device, caption);
            summary.Items.Add(group);
        }
        RefreshSummaryLabels();
        RefreshIpMap();
    }

    private string WithHostname(string caption, JsonObject device) =>
        canvas.DeviceHostname(device) is { Length: > 0 } hostname ? $"{caption}\nCLI: {hostname}" : caption;

    private void RefreshSummaryLabels()
    {
        foreach (var (id, entry) in summaryNames)
        {
            string caption = canvas.PowerStates.TryGetValue(id, out var state) ? $"{entry.Caption} · {state}" : entry.Caption;
            caption = WithHostname(caption, entry.Device);
            if (entry.Button.Text != caption) entry.Button.Text = caption;
        }
    }

    private static IEnumerable<string> DevicePorts(JsonObject device) =>
        (device["Interfaces"] as JsonArray ?? new JsonArray()).Select(port => (string)port!);

    private void RefreshIpMap()
    {
        bool ipv6 = family.SelectedIndex == 1;
        var groups = Devices.OrderBy(device => (string?)device["Name"], StringComparer.OrdinalIgnoreCase).Select(device =>
        {
            string id = (string)device["Id"]!;
            var config = device["Cli"] as JsonObject;
            if (lab != null && RunLab("Configuration", id) is string current)
                config = JsonNode.Parse(current)?.AsObject();
            var running = config?["Running"] as JsonObject;
            var ports = DevicePorts(device).Concat(running?.Select(entry => entry.Key) ?? [])
                .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(port => port, StringComparer.OrdinalIgnoreCase).ToArray();
            return (Device: device, Id: id, Name: DisplayDevice(device), Running: running, Ports: ports);
        }).ToArray();
        string layout = System.Text.Json.JsonSerializer.Serialize(groups.Select(group => (new { group.Id, group.Name, group.Ports })));
        if (layout != ipLayout)
        {
            ipLayout = layout;
            ipMap.Items.Clear();
            ipHeaders.Clear();
            ipRows.Clear();
            foreach (var group in groups)
            {
                var rows = new StackLayout { Padding = new Padding(8, 0, 0, 4), Spacing = 2 };
                foreach (string port in group.Ports)
                {
                    var label = new Label { Wrap = WrapMode.Word };
                    ipRows.Add((group.Id, port), label);
                    rows.Items.Add(label);
                }
                var header = new Label { Wrap = WrapMode.Word };
                ipHeaders.Add(group.Id, header);
                ipMap.Items.Add(DeviceGroup(group.Id, header, rows, ipExpanded));
            }
        }

        object? topology = RuntimeTopology;
        object? tree = topology == null ? null : CallRuntime("TopologySpanningTree", "Compute", topology, Type.Missing);
        var portStatus = tree?.GetType().GetMethod("PortStatus", RuntimeMethods);
        foreach (var group in groups)
        {
            var header = ipHeaders[group.Id];
            string heading = WithHostname(group.Name, group.Device);
            if (header.Text != heading) header.Text = heading;
            object? runtimeDevice = topology == null ? null : CallPortable("Device", group.Id);
            foreach (string port in group.Ports)
            {
                var entry = group.Running?.FirstOrDefault(item => item.Key.Equals(port, StringComparison.OrdinalIgnoreCase)).Value;
                string? address = ipv6 && runtimeDevice != null
                    ? (string?)CallRuntime("TopologyIpv6StaticForwarding", "IpMapAddress", topology!, runtimeDevice, port)
                    : (string?)entry?[ipv6 ? "Ipv6Address" : "Address"];
                bool assigned = !string.IsNullOrWhiteSpace(address) && address != "unassigned";
                bool enabled = (bool?)entry?["AdminUp"] == true;
                bool up = runtimeDevice != null && (bool)CallRuntime("TopologyLinkRuntime", "IsIpMapPortOperational", topology!, runtimeDevice, port)!;
                string stp = runtimeDevice == null ? "" : (string?)portStatus?.Invoke(tree, [runtimeDevice, port]) ?? "";
                string mask = ipv6 ? "" : (string?)entry?["Mask"] ?? "";
                string value = assigned ? (address + " " + mask).Trim() : "unassigned";
                var row = ipRows[(group.Id, port)];
                string status = !enabled ? "shutdown" : up ? "up" : "down";
                string text = stp.Length == 0 ? $"{ShortPort(port)}  —  {value} ({status})" :
                    $"▲ {ShortPort(port)}  —  {value} ({status}) · {stp}";
                if (row.Text != text) row.Text = text;
                row.TextColor = stp.Length > 0 ? StpColor : !enabled || !assigned ? Colors.Gray : up ? UpColor : DownColor;
            }
        }
        foreach (var (key, label) in linkLights)
            label.TextColor = canvas.LinkStates?.GetValueOrDefault(key[..key.IndexOf('/')]) == true ? UpColor : DownColor;
    }
}
#endif
