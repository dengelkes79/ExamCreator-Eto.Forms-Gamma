using System.Collections.Generic;
#if !ETO_WPF
using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using Eto.Drawing;
using Eto.Forms;

namespace ExamCreator_Eto.Forms;

internal sealed partial class NetworkTopologyDesigner : Dialog
{
    private sealed record Endpoint(string DeviceId, string Port, string Caption);

    private readonly Type authoring;
    private JsonObject working;
    private readonly TopologyDesignerCanvas canvas = new();
    private readonly TextArea summary = new() { ReadOnly = true };
    private readonly TextArea ipMap = new() { ReadOnly = true };
    private readonly DropDown family = new() { DataStore = new[] { "IPv4", "IPv6" }, SelectedIndex = 0 };
    private readonly DropDown from = new();
    private readonly DropDown to = new();
    private readonly Button connect = new() { Text = "Connect Interfaces" };
    private readonly TextBox name = new() { PlaceholderText = "Auto-generated if blank" };
    private readonly Label toolStatus = new() { Text = "Select and drag a device to move it." };
    private Endpoint[] endpoints = [];
    private string? component;
    private bool chooseCable;
    private string? cableStart;
    internal JsonObject? Result { get; private set; }

    internal NetworkTopologyDesigner(Type authoring, JsonObject? initial)
    {
        this.authoring = authoring;
        working = initial?.DeepClone().AsObject() ?? new JsonObject();
        working["Devices"] ??= new JsonArray();
        working["Links"] ??= new JsonArray();
        Title = "Network Topology Designer";
        ClientSize = new Size(1180, 680);
        MinimumSize = new Size(900, 550);
        Resizable = true;

        var preload = new CheckBox { Text = "Use imported configuration as student starter", Checked = true };
        var import = Button("Import Topology…", () =>
        {
            using var picker = new OpenFileDialog { Title = "Import Network Topology" };
            picker.Filters.Add(new FileFilter("CertExam Studio topology", ".cetopology"));
            if (picker.ShowDialog(this) != DialogResult.Ok) return;
            if (Devices.Length > 0 && MessageBox.Show(this, "Replace the current topology?", "Import Network Topology",
                MessageBoxButtons.YesNo) != DialogResult.Yes) return;
            Edit(() => ImportTopology(picker.FileName, preload.Checked == true));
        });
        var select = Button("Select / Move", () => SetTool(null, false));
        var wire = Button("Draw Cable", () => SetTool(null, true));
        var fit = Button("Fit", canvas.Fit);
        var insert = Button("Insert Text", () =>
        {
            SetTool(null, false);
            insertLabel = true;
            toolStatus.Text = "Click empty canvas space to place a text label.";
        });
        var start = Button("Start All Devices", () => Edit(() => { EnsureLab(); RunLab("StartAll"); }));
        var consoles = Button("Open All Consoles", () => OpenConsoles(null));
        var analyzer = Button("Routing Analyzer", ShowRoutingAnalyzer);
        var step = Button("Step", () => Edit(() => { EnsureLab(); simulationMode.SelectedIndex = 1; RunLab("Tick"); RefreshLinkLights(); }));
        var grading = Button("PBQ Grading Rules", EditGradingRules);
        var starter = Button("Set Student Starter", () => Edit(() =>
        {
            Call("Validate", working.ToJsonString());
            Replace("CaptureStarter", working.ToJsonString());
            toolStatus.Text = "Current device configurations captured as the student starter.";
        }));
        var save = Button("Save Topology", () => Edit(() =>
        {
            Call("Validate", working.ToJsonString());
            Result = working;
            Close();
        }));
        var cancel = Button("Cancel", Close);
        AbortButton = cancel;

        canvas.PlaceDevice += point => Edit(() => PlaceSelectedComponent(point));
        canvas.DeviceClicked += PickCableDevice;
        canvas.DeviceActivated += id => { if (!insertLabel) OpenConsoles(id); };
        canvas.CanvasClicked += PlaceLabel;
        ConfigureSimulation();
        connect.Click += (_, _) => Edit(ConnectSelectedInterfaces);
        from.SelectedIndexChanged += (_, _) => UpdateConnectButton();
        to.SelectedIndexChanged += (_, _) => UpdateConnectButton();
        family.SelectedIndexChanged += (_, _) => RefreshIpMap();

        var filter = new TextBox { PlaceholderText = "Search components…" };
        var components = new StackLayout { Spacing = 3, HorizontalContentAlignment = HorizontalAlignment.Stretch };
        (string Label, string Kind)[] catalog =
        [
            ("Router", "Router"), ("Switch", "Switch"), ("Cisco ASA", "Firewall"), ("PC", "Workstation"),
            ("IP Phone", "IPPhone"), ("Call Manager", "CallManager"), ("Server", "Server"),
            ("Database", "Database"), ("Monitoring", "Monitoring"), ("Cloud", "Cloud"), ("Backup", "Backup"),
            ("Wireless Access Point", "WirelessAP"), ("Layer 3 Switch", "Layer3Switch")
        ];
        var componentButtons = catalog.Select(item => PaletteButton(item.Label, item.Kind)).ToArray();
        foreach (var button in componentButtons) components.Items.Add(button);
        filter.TextChanged += (_, _) =>
        {
            foreach (var button in componentButtons)
                button.Visible = button.Text.Contains(filter.Text ?? "", StringComparison.OrdinalIgnoreCase);
        };
        var palette = new TableLayout
        {
            Width = 216, Spacing = new Size(4, 5),
            Rows =
            {
                new TableRow(Heading("Components")),
                new TableRow(new TableCell(filter, true)),
                new TableRow(new TableCell(new Scrollable { Content = components, Border = BorderType.None }, true)) { ScaleHeight = true },
                new TableRow(new Label { Text = "Device name" }),
                new TableRow(new TableCell(name, true))
            }
        };
        var inspector = new TableLayout
        {
            Width = 292, Spacing = new Size(6, 6),
            Rows =
            {
                new TableRow(Heading("Topology Summary")),
                new TableRow(new TableCell(summary, true)) { ScaleHeight = true },
                new TableRow(new Label { Text = "From interface" }),
                new TableRow(new TableCell(from, true)),
                new TableRow(new Label { Text = "To interface" }),
                new TableRow(new TableCell(to, true)),
                new TableRow(connect),
                new TableRow(new TableLayout { Spacing = new Size(6, 0), Rows = { new TableRow(new TableCell(Heading("IP Map"), true), family) } }),
                new TableRow(new TableCell(ipMap, true)) { ScaleHeight = true }
            }
        };

        Content = new TableLayout
        {
            Padding = 12, Spacing = new Size(10, 8),
            Rows =
            {
                new TableRow(new TableLayout
                {
                    Spacing = new Size(6, 0),
                    Rows =
                    {
                        new TableRow(new TableLayout { Spacing = new Size(5, 0),
                            Rows = { new TableRow(import, select, wire, insert, fit, starter, new TableCell(preload, true)) } }),
                        new TableRow(new TableLayout { Spacing = new Size(5, 0),
                            Rows = { new TableRow(start, consoles, analyzer, simulationMode, step, grading, null) } })
                    }
                }),
                new TableRow(new TableLayout
                {
                    Spacing = new Size(10, 0),
                    Rows = { new TableRow(palette, new TableCell(canvas, true), inspector) { ScaleHeight = true } }
                }) { ScaleHeight = true },
                new TableRow(new TableLayout
                {
                    Spacing = new Size(6, 0),
                    Rows = { new TableRow(new TableCell(toolStatus, true), save, cancel) }
                })
            }
        };
        RefreshTopology();
        canvas.Fit();
    }

    internal void ImportTopology(string path, bool preload)
    {
        Replace("Import", path, preload);
        SetTool(null, false);
        canvas.Fit();
    }

    private JsonObject[] Devices => working["Devices"]!.AsArray().OfType<JsonObject>().ToArray();
    private JsonObject[] Links => working["Links"]!.AsArray().OfType<JsonObject>().ToArray();
    private static Label Heading(string text) => new() { Text = text, Font = SystemFonts.Bold(12) };
    private static Button Button(string text, Action action)
    {
        var button = new Button { Text = text };
        button.Click += (_, _) => action();
        return button;
    }

    private Button PaletteButton(string label, string kind)
    {
        var button = Button(label, () => SetTool(kind, false));
        button.Image = TopologyDesignerCanvas.ComponentIcon(kind)?.WithSize(24, 24);
        button.BackgroundColor = Color.FromArgb(226, 238, 249);
        return button;
    }

    private void SetTool(string? kind, bool cable)
    {
        component = kind;
        canvas.PlacementMode = kind != null;
        chooseCable = cable;
        canvas.CableMode = cable;
        insertLabel = false;
        cableStart = null;
        toolStatus.Text = kind != null ? $"Click the canvas to place a {kind.ToLowerInvariant()}." :
            cable ? "Click the first device, then the second device." : "Select and drag a device to move it.";
    }

    private void PlaceSelectedComponent(PointF point)
    {
        if (component == null) return;
        string deviceName = name.Text?.Trim() ?? "";
        if (deviceName.Length == 0)
        {
            string prefix = component == "Workstation" ? "PC" : component;
            var names = Devices.Select(device => (string?)device["Name"]).ToHashSet(StringComparer.OrdinalIgnoreCase);
            int index = 1;
            while (names.Contains(prefix + index)) index++;
            deviceName = prefix + index;
        }
        Replace("AddDevice", working.ToJsonString(), component, deviceName);
        var added = Devices.Last();
        TopologyDesignerCanvas.SetLocation(added, point);
        canvas.SelectDevice((string)added["Id"]!);
        name.Text = "";
    }

    private void PickCableDevice(string id)
    {
        if (!chooseCable) return;
        if (cableStart == null)
        {
            cableStart = id;
            toolStatus.Text = "Click the second device.";
            return;
        }
        if (id == cableStart) return;
        from.SelectedIndex = Array.FindIndex(endpoints, endpoint => endpoint.DeviceId == cableStart);
        to.SelectedIndex = Array.FindIndex(endpoints, endpoint => endpoint.DeviceId == id);
        chooseCable = false;
        canvas.CableMode = false;
        cableStart = null;
        toolStatus.Text = "Choose available interfaces on the right, then click Connect Interfaces.";
    }

    private void ConnectSelectedInterfaces()
    {
        if (from.SelectedIndex < 0 || to.SelectedIndex < 0) return;
        var left = endpoints[from.SelectedIndex];
        var right = endpoints[to.SelectedIndex];
        Replace("AddCable", working.ToJsonString(), left.DeviceId, left.Port, right.DeviceId, right.Port);
        SetTool(null, false);
    }

    private object? Call(string operation, params object[] args) => authoring.GetMethod(operation)!.Invoke(null, args);

    private void Replace(string operation, params object[] args)
    {
        working = JsonNode.Parse((string)Call(operation, args)!)!.AsObject();
        lab = null;
        canvas.LinkStates = null;
        working["Links"] ??= new JsonArray();
        RefreshTopology();
    }

    private void Edit(Action action)
    {
        try { action(); }
        catch (Exception error)
        {
            MessageBox.Show(this, error.GetBaseException().Message, "Network Topology Designer");
        }
    }

    private void UpdateConnectButton() =>
        connect.Enabled = from.SelectedIndex >= 0 && to.SelectedIndex >= 0
            && endpoints[from.SelectedIndex].DeviceId != endpoints[to.SelectedIndex].DeviceId;

    private void RefreshTopology()
    {
        var devices = Devices;
        var links = Links;
        var names = devices.ToDictionary(device => (string)device["Id"]!, device => (string)device["Name"]!);
        var occupied = links.SelectMany(link => new[]
        {
            ((string)link["FromId"]!, ((string)link["FromInterface"]!).ToUpperInvariant()),
            ((string)link["ToId"]!, ((string)link["ToInterface"]!).ToUpperInvariant())
        }).ToHashSet();
        from.SelectedIndex = to.SelectedIndex = -1;
        endpoints = devices.SelectMany(device =>
        {
            string id = (string)device["Id"]!;
            return (device["Interfaces"] as JsonArray ?? new JsonArray()).Select(port => (string)port!)
                .Where(port => !occupied.Contains((id, port.ToUpperInvariant())))
                .Select(port => new Endpoint(id, port, names[id] + " · " + port));
        }).ToArray();
        from.DataStore = endpoints.Select(endpoint => endpoint.Caption).ToArray();
        to.DataStore = endpoints.Select(endpoint => endpoint.Caption).ToArray();
        UpdateConnectButton();
        string FormatEnd(JsonObject link, string id, string port) =>
            names.GetValueOrDefault((string)link[id]!, "Unknown device") + " " + (string?)link[port];
        summary.Text = $"{devices.Length} devices · {links.Length} connections" + Environment.NewLine +
            string.Join(Environment.NewLine, devices.Select(d => $"{(string?)d["Name"]} ({(string?)d["Kind"]})")
                .Concat(links.Select(link => FormatEnd(link, "FromId", "FromInterface")
                    + " ↔ " + FormatEnd(link, "ToId", "ToInterface"))));
        canvas.TextLabels = (working["CanvasLabels"] as JsonArray ?? new JsonArray()).OfType<JsonObject>().ToArray();
        canvas.SetTopology(devices, links);
        RefreshIpMap();
    }

    private void RefreshIpMap()
    {
        bool ipv6 = family.SelectedIndex == 1;
        ipMap.Text = string.Join(Environment.NewLine, Devices.Select(device =>
        {
            var config = device["Cli"]?["Running"] as JsonObject;
            var ports = (device["Interfaces"] as JsonArray ?? new JsonArray()).Select(port => (string)port!)
                .Concat(config?.Select(entry => entry.Key) ?? []).Distinct(StringComparer.OrdinalIgnoreCase);
            return (string?)device["Name"] + Environment.NewLine + string.Join(Environment.NewLine, ports.Select(port =>
            {
                var entry = config?[port];
                string? address = (string?)entry?[ipv6 ? "Ipv6Address" : "Address"];
                string mask = ipv6 ? "" : (string?)entry?["Mask"] ?? "";
                string state = (bool?)entry?["AdminUp"] == true ? "" : " (shutdown)";
                return "  " + port + "  " + (string.IsNullOrWhiteSpace(address) ? "unassigned" : (address + " " + mask).Trim()) + state;
            }));
        }));
    }
}
#endif

