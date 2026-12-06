using System.Collections.Generic;
#if !ETO_WPF
using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.Json;
using Eto.Drawing;
using Eto.Forms;

namespace ExamCreator_Eto.Forms;

internal sealed partial class NetworkTopologyDesigner : Form
{
    private sealed record Component(string Kind, string Label, string Group, string Description, string Prefix);
    private readonly Component[] catalog;
    private sealed record Endpoint(string DeviceId, string Port, string Caption);

    private readonly Type authoring;
    private JsonObject working;
    private readonly TopologyDesignerCanvas canvas = new();
    private readonly GridView summary = MakeGrid("Device", "Type");
    private readonly Label counts = new();
    private readonly GridView ipMap = MakeGrid("Device", "Interface", "Address");
    private readonly RadioButtonList family = new() { DataStore = new[] { "IPv4", "IPv6" }, SelectedIndex = 0 };
    private readonly DropDown from = new();
    private readonly DropDown to = new();
    private readonly Button connect = new() { Text = "Connect Interfaces" };
    private readonly TextBox name = new() { PlaceholderText = "Auto-generated if blank" };
    private readonly Label toolStatus = new() { Text = "Select and drag a device to move it." };
    private Endpoint[] endpoints = [];
    private string? component;
    private bool chooseCable;
    private string? cableStart;
    private StackLayout? cableInspector;
    internal event Action<JsonObject>? TopologySaved;

    internal NetworkTopologyDesigner(Type authoring, JsonObject? initial)
    {
        this.authoring = authoring;
        catalog = JsonSerializer.Deserialize<Component[]>((string)Call("ComponentCatalog")!)!;
        canvas.SetArtworkProvider(authoring);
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
            var captured = JsonNode.Parse((string)Call("CaptureStarter", working.ToJsonString())!)!;
            working["Simlet"] = captured["Simlet"]?.DeepClone();
            toolStatus.Text = "Student starter captured. Click Save Topology to apply it to the question.";
        }));
        var save = Button("Save Topology", () => Edit(() =>
        {
            Call("Validate", working.ToJsonString());
            TopologySaved?.Invoke(working.DeepClone().AsObject());
            toolStatus.Text = working["Simlet"] == null
                ? "Topology saved to the question. Save the exam to keep it. Use Set Student Starter to preload these configurations in Student Preview."
                : "Topology saved to the question. Save the exam to keep it. Student Preview uses the captured starter configuration.";
        }));
        var cancel = Button("Close", Close);

        canvas.PlaceDevice += point => Edit(() => PlaceSelectedComponent(point));
        canvas.ComponentDropped += (kind, point) => Edit(() =>
        {
            SetTool(kind, false);
            PlaceSelectedComponent(point);
            SetTool(null, false);
        });
        canvas.DeviceClicked += PickCableDevice;
        canvas.DeviceActivated += id => { if (!insertLabel) OpenConsoles(id); };
        canvas.CanvasClicked += PlaceLabel;
        ConfigureSimulation();
        connect.Click += (_, _) => Edit(ConnectSelectedInterfaces);
        from.SelectedIndexChanged += (_, _) => UpdateConnectButton();
        to.SelectedIndexChanged += (_, _) => UpdateConnectButton();
        family.SelectedIndexChanged += (_, _) => RefreshIpMap();

        canvas.ShapePlaced += SaveShape;
        var drawTools = new TableLayout
        {
            Spacing = new Size(3, 0),
            Rows = { new TableRow(
                ToolButton("↖", "Select / Move", select.PerformClick),
                ToolButton("□", "Draw rectangle", () => StartShape("Rectangle")),
                ToolButton("○", "Draw ellipse", () => StartShape("Ellipse")),
                ToolButton("╱", "Draw annotation line", () => StartShape("Line")),
                ToolButton("T", "Insert text", insert.PerformClick)) }
        };

        var menu = new TableLayout
        {
            Spacing = new Size(4, 0),
            Rows = { new TableRow(
                MenuButton("File", ("Import Topology…", import.PerformClick), ("Save Topology", save.PerformClick), ("Close", Close)),
                MenuButton("Edit", ("Select / Move", select.PerformClick), ("Draw Cable", wire.PerformClick), ("Insert Text", insert.PerformClick)),
                MenuButton("View", ("Fit Canvas", canvas.Fit), ("Routing Analyzer", ShowRoutingAnalyzer), ("Open All Consoles", () => OpenConsoles(null))),
                MenuButton("Options", ("Set Student Starter", starter.PerformClick), ("PBQ Grading Rules", EditGradingRules), ("Router Hardware…", EditRouterHardware)),
                null) }
        };

        var filter = new TextBox { PlaceholderText = "Search components…" };
        var components = new StackLayout { Spacing = 3, HorizontalContentAlignment = HorizontalAlignment.Stretch };
        var groups = catalog.GroupBy(component => component.Group).Select(group =>
        (
            Header: new Label { Text = group.Key, Font = SystemFonts.Bold(9) },
            Buttons: group.Select(component => PaletteButton(component.Label, component.Kind, component.Description)).ToArray()
        )).ToArray();
        foreach (var group in groups)
        {
            components.Items.Add(group.Header);
            foreach (var button in group.Buttons) components.Items.Add(button);
        }
        filter.TextChanged += (_, _) =>
        {
            foreach (var group in groups)
            {
                foreach (var button in group.Buttons)
                    button.Visible = button.Text.Contains(filter.Text ?? "", StringComparison.OrdinalIgnoreCase);
                group.Header.Visible = group.Buttons.Any(button => button.Visible);
            }
        };
        var palette = new TableLayout
        {
            Width = 216, Spacing = new Size(4, 5),
            Rows =
            {
                new TableRow(HeaderPanel("Components")),
                new TableRow(drawTools),
                new TableRow(new TableCell(filter, true)),
                new TableRow(new TableCell(new Scrollable { Content = components, Border = BorderType.None }, true)) { ScaleHeight = true },
                new TableRow(new Label { Text = "Device name" }),
                new TableRow(new TableCell(name, true))
            }
        };
        var cableOptions = new StackLayout
        {
            Spacing = 4, HorizontalContentAlignment = HorizontalAlignment.Stretch, Visible = false,
            Items = { new Label { Text = "From interface" }, from, new Label { Text = "To interface" }, to, connect }
        };
        var inspector = new TableLayout
        {
            Width = 320, Spacing = new Size(6, 5),
            Rows =
            {
                new TableRow(HeaderPanel("Topology Summary")),
                new TableRow(counts),
                new TableRow(new TableCell(summary, true)) { ScaleHeight = true },
                new TableRow(cableOptions),
                new TableRow(HeaderPanel("IP Map")),
                new TableRow(family),
                new TableRow(new TableCell(ipMap, true)) { ScaleHeight = true }
            }
        };
        cableInspector = cableOptions;
        Content = new TableLayout
        {
            Padding = 12, Spacing = new Size(10, 8),
            Rows =
            {
                new TableRow(menu),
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
    private static GridView MakeGrid(params string[] headings)
    {
        var grid = new GridView { ShowHeader = true };
        for (int index = 0; index < headings.Length; index++)
            grid.Columns.Add(new GridColumn { HeaderText = headings[index], DataCell = new TextBoxCell(index),
                AutoSize = index < headings.Length - 1, Expand = index == headings.Length - 1,
                Width = index == headings.Length - 1 ? 135 : 74 });
        return grid;
    }

    private static Panel HeaderPanel(string text) => new()
    {
        BackgroundColor = Color.FromArgb(222, 230, 243),
        Padding = new Padding(6, 4),
        Content = new Label { Text = text, Font = SystemFonts.Bold(11) }
    };

    private static Button ToolButton(string text, string help, Action action)
    {
        var button = Button(text, action);
        button.ToolTip = help;
        return button;
    }

    private static Button MenuButton(string title, params (string Text, Action Action)[] entries)
    {
        var menu = new ContextMenu();
        foreach (var entry in entries)
        {
            var item = new ButtonMenuItem { Text = entry.Text };
            item.Click += (_, _) => entry.Action();
            menu.Items.Add(item);
        }
        var button = new Button { Text = title };
        button.Click += (_, _) => menu.Show(button, new PointF(0, button.Height));
        return button;
    }
    private static Button Button(string text, Action action)
    {
        var button = new Button { Text = text };
        button.Click += (_, _) => action();
        return button;
    }

    private Button PaletteButton(string label, string kind, string description)
    {
        var button = Button(label, () => SetTool(kind, false));
        button.Image = canvas.ComponentIcon(kind)?.WithSize(24, 24);
        button.ToolTip = description;
        button.BackgroundColor = Color.FromArgb(226, 238, 249);
        if (button.ControlObject is Gtk.Widget native)
        {
            Gtk.Drag.SourceSet(native, Gdk.ModifierType.Button1Mask,
                new[] { new Gtk.TargetEntry("UTF8_STRING", (Gtk.TargetFlags)0, 0) }, Gdk.DragAction.Copy);
            native.DragBegin += (_, _) => canvas.DraggedComponent = kind;
            native.DragDataGet += (_, e) => e.SelectionData.Text = kind;
            native.DragEnd += (_, _) => canvas.DraggedComponent = null;
        }
        return button;
    }

    private void SetTool(string? kind, bool cable)
    {
        component = kind;
        canvas.PlacementMode = kind != null;
        chooseCable = cable;
        canvas.ShapeTool = null;
        if (cableInspector != null) cableInspector.Visible = cable;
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
            string prefix = catalog.Single(item => item.Kind == component).Prefix;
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
        string firstDevice = cableStart;
        cableStart = null;
        // Open the picker after GTK finishes dispatching the canvas mouse event.
        Application.Instance.AsyncInvoke(() => Edit(() => PickCablePorts(firstDevice, id)));
    }

    private void PickCablePorts(string firstDevice, string secondDevice)
    {
        if (!chooseCable || IsDisposed) return;
        var leftPorts = endpoints.Where(endpoint => endpoint.DeviceId == firstDevice).ToArray();
        var rightPorts = endpoints.Where(endpoint => endpoint.DeviceId == secondDevice).ToArray();
        if (leftPorts.Length == 0 || rightPorts.Length == 0)
        {
            toolStatus.Text = "Both devices must have an available interface. Click the first device.";
            return;
        }

        var dialog = new Dialog<bool> { Title = "Connect Interfaces", Resizable = false };
        var left = new DropDown { DataStore = leftPorts.Select(port => port.Caption).ToArray(), SelectedIndex = 0 };
        var right = new DropDown { DataStore = rightPorts.Select(port => port.Caption).ToArray(), SelectedIndex = 0 };
        var apply = Button("Connect", () => dialog.Close(true));
        var cancel = Button("Cancel", () => dialog.Close(false));
        dialog.DefaultButton = apply;
        dialog.AbortButton = cancel;
        var layout = new DynamicLayout { Padding = 12, Spacing = new Size(8, 8) };
        layout.AddRow(new Label { Text = "From" }, left);
        layout.AddRow(new Label { Text = "To" }, right);
        layout.AddRow(null, apply, cancel);
        dialog.Content = layout;
        if (dialog.ShowModal(this))
            ConnectEndpoints(leftPorts[left.SelectedIndex], rightPorts[right.SelectedIndex]);
        else
            toolStatus.Text = "Click the first device, then the second device.";
    }

    private void ConnectSelectedInterfaces()
    {
        if (from.SelectedIndex < 0 || to.SelectedIndex < 0) return;
        ConnectEndpoints(endpoints[from.SelectedIndex], endpoints[to.SelectedIndex]);
    }

    private void ConnectEndpoints(Endpoint left, Endpoint right)
    {
        Replace("AddCable", working.ToJsonString(), left.DeviceId, left.Port, right.DeviceId, right.Port);
        SetTool(null, false);
    }

    private object? Call(string operation, params object[] args) => authoring.GetMethod(operation)!.Invoke(null, args);

    private void Replace(string operation, params object[] args)
    {
        working = JsonNode.Parse((string)Call(operation, args)!)!.AsObject();
        RunLab("DisconnectAdapters");
        lab = null;
        canvas.LinkStates = null;
        if (operation == "Import") CloseConsoles();
        else if (consoleWindows.Count > 0) EnsureLab();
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
        counts.Text = $"{devices.Length} devices · {links.Length} connections";
        summary.DataStore = devices.Select(device =>
            new[] { (string?)device["Name"] ?? "", (string?)device["Kind"] ?? "" }).ToArray();
        canvas.Shapes = (working["DrawingShapes"] as JsonArray ?? new JsonArray()).OfType<JsonObject>().ToArray();
        canvas.TextLabels = (working["CanvasLabels"] as JsonArray ?? new JsonArray()).OfType<JsonObject>().ToArray();
        canvas.SetTopology(devices, links);
        RefreshIpMap();
    }

    private void RefreshIpMap()
    {
        bool ipv6 = family.SelectedIndex == 1;
        ipMap.DataStore = Devices.SelectMany(device =>
        {
            var config = device["Cli"]?["Running"] as JsonObject;
            var ports = (device["Interfaces"] as JsonArray ?? new JsonArray()).Select(port => (string)port!)
                .Concat(config?.Select(entry => entry.Key) ?? []).Distinct(StringComparer.OrdinalIgnoreCase);
            return ports.Select(port =>
            {
                var entry = config?[port];
                string? address = (string?)entry?[ipv6 ? "Ipv6Address" : "Address"];
                string mask = ipv6 ? "" : (string?)entry?["Mask"] ?? "";
                string state = (bool?)entry?["AdminUp"] == true ? "" : " (shutdown)";
                return new[] { (string?)device["Name"] ?? "", port,
                    (string.IsNullOrWhiteSpace(address) ? "unassigned" : (address + " " + mask).Trim()) + state };
            });
        }).ToArray();
    }
}
#endif

