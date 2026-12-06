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
        summary.Columns.Insert(0, new GridColumn { DataCell = new ImageViewCell(2), Width = 32, AutoSize = false });
        ipMap.Columns[1].Width = 70;
        ipMap.Columns[2].HeaderText = "IP Address (IPv4)";
        working = initial?.DeepClone().AsObject() ?? new JsonObject();
        working["Devices"] ??= new JsonArray();
        working["Links"] ??= new JsonArray();
        Title = "Network Topology Designer";
        ClientSize = new Size(1400, 800);
        MinimumSize = new Size(900, 550);
        Resizable = true;

        var preload = new CheckBox { Text = "Use imported configuration as student starter", Checked = true };
        void ImportFromFile()
        {
            using var picker = new OpenFileDialog { Title = "Import Network Topology" };
            picker.Filters.Add(new FileFilter("CertExam Studio topology", ".cetopology"));
            if (picker.ShowDialog(this) != DialogResult.Ok) return;
            if (Devices.Length > 0 && MessageBox.Show(this, "Replace the current topology?", "Import Network Topology",
                MessageBoxButtons.YesNo) != DialogResult.Yes) return;
            Edit(() => ImportTopology(picker.FileName, preload.Checked == true));
        }
        void SelectTool() => SetTool(null, false);
        void CableTool() => SetTool(null, true);
        void InsertText()
        {
            SetTool(null, false);
            insertLabel = true;
            toolStatus.Text = "Click empty canvas space to place a text label.";
        }
        var start = ToolbarButton("Start All Devices", "Start All Devices", "media-playback-start", () => Edit(() =>
        {
            EnsureLab();
            ChangeSimulationMode(Realtime);
            RunLab("StartAll");
            RefreshLinkLights();
        }));
        var consoles = ToolbarButton("Open All Consoles", "Open All Consoles", "utilities-terminal", () => OpenConsoles(null));
        var analyzer = ToolbarButton("Routing Analyzer", "Routing Analyzer", "network-workgroup", ShowRoutingAnalyzer);
        var play = ToolbarButton("", "Play", "media-playback-start", () => ChangeSimulationMode(Realtime));
        var pause = ToolbarButton("", "Pause", "media-playback-pause", () => ChangeSimulationMode(Paused));
        var stop = ToolbarButton("", "Stop", "media-playback-stop", () => ChangeSimulationMode(Stopped));
        play.Enabled = false;
        simulationMode.SelectedIndexChanged += (_, _) =>
        {
            play.Enabled = simulationMode.SelectedIndex != Realtime;
            pause.Enabled = simulationMode.SelectedIndex == Realtime;
            stop.Enabled = simulationMode.SelectedIndex != Stopped;
        };
        var grading = ToolbarButton("PBQ Grading Rules", "PBQ Grading Rules", "edit-paste", EditGradingRules);
        void SaveTopology() => Edit(() =>
        {
            Call("Validate", working.ToJsonString());
            TopologySaved?.Invoke(working.DeepClone().AsObject());
            toolStatus.Text = working["Simlet"] == null
                ? "Topology saved to the question. Save the exam to keep it. Use Set Student Starter to preload these configurations in Student Preview."
                : "Topology saved to the question. Save the exam to keep it. Student Preview uses the captured starter configuration.";
        });
        var save = Button("Save Topology", SaveTopology);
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
                ToolButton("↖", "Select / Move", SelectTool),
                ToolButton("□", "Draw rectangle", () => StartShape("Rectangle")),
                ToolButton("○", "Draw ellipse", () => StartShape("Ellipse")),
                ToolButton("╱", "Draw annotation line", () => StartShape("Line")),
                ToolButton("T", "Insert text", InsertText), null) }
        };

        var menu = new TableLayout
        {
            Spacing = new Size(4, 0),
            Rows = { new TableRow(
                MenuButton("File", ("Import Topology…", ImportFromFile), ("Save Topology", SaveTopology),
                    ("Toggle imported student starter", () =>
                    {
                        preload.Checked = preload.Checked != true;
                        toolStatus.Text = preload.Checked == true ? "Imports will capture a starter if needed." : "Imports will preserve only an existing starter.";
                    }), ("Close", Close)),
                MenuButton("Edit", ("Select / Move", SelectTool), ("Draw Cable", CableTool), ("Insert Text", InsertText)),
                MenuButton("View", ("Fit Canvas", canvas.Fit), ("Routing Analyzer", ShowRoutingAnalyzer), ("Open All Consoles", () => OpenConsoles(null))),
                MenuButton("Options", ("Set Student Starter", CaptureStudentStarter), ("PBQ Grading Rules", EditGradingRules), ("Router Hardware…", EditRouterHardware)),
                FlatAction("Insert Text", InsertText),
                FlatAction("Start All Devices", start.PerformClick),
                FlatAction("Open All Consoles", consoles.PerformClick),
                FlatAction("Routing Analyzer", analyzer.PerformClick),
                MenuButton("Simulation Controls", ("Play", play.PerformClick), ("Pause", pause.PerformClick),
                    ("Stop", stop.PerformClick), ("Step", StepSimulation)),
                FlatAction("PBQ Grading Rules", grading.PerformClick), null) }
        };

        var filter = new TextBox { PlaceholderText = "Search components…" };
        string[] featured = ["Router", "Switch", "Cisco ASA", "PC", "IP Phone", "Call Manager",
            "Server", "Database", "Monitoring", "Cloud", "Backup", "Wireless Access Point", "Layer 3 Switch"];
        var ordered = featured.SelectMany(label => catalog.Where(item => item.Label == label))
            .Concat(catalog.Where(item => !featured.Contains(item.Label)));
        var buttons = ordered.Select(item => PaletteButton(item.Label, item.Kind, item.Description)).ToArray();
        var components = new StackLayout { HorizontalContentAlignment = HorizontalAlignment.Stretch };
        foreach (var button in buttons) components.Items.Add(button);
        filter.TextChanged += (_, _) =>
        {
            foreach (var button in buttons)
                button.Visible = button.Text.Contains(filter.Text ?? "", StringComparison.OrdinalIgnoreCase);
        };
        var palette = new StackLayout
        {
            Width = 220, Spacing = 4, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Items = { HeaderPanel("Components"), drawTools, filter,
                new StackLayoutItem(new Scrollable { Content = components, Border = BorderType.None, ExpandContentWidth = true }, true), name }
        };
        var cableOptions = new StackLayout
        {
            Spacing = 4, HorizontalContentAlignment = HorizontalAlignment.Stretch, Visible = false,
            Items = { new Label { Text = "From interface" }, from, new Label { Text = "To interface" }, to, connect }
        };
        var footer = new StackLayout
        {
            Orientation = Orientation.Horizontal, Spacing = 6,
            Items = { new StackLayoutItem(null, true), save, cancel }
        };
        var inspector = new StackLayout
        {
            Width = 292, Spacing = 5, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Items = { HeaderPanel("Topology Summary"), counts, new StackLayoutItem(summary, true), cableOptions,
                HeaderPanel("IP Map"), family, new StackLayoutItem(ipMap, true), footer }
        };
        cableInspector = cableOptions;
        undoLayout = ToolbarButton("", "Undo layout edit", "edit-undo", () => RestoreLayout(undoLayouts, redoLayouts));
        redoLayout = ToolbarButton("", "Redo layout edit", "edit-redo", () => RestoreLayout(redoLayouts, undoLayouts));
        var toolbar = new StackLayout
        {
            Orientation = Orientation.Horizontal, Spacing = 4,
            Items =
            {
                ToolbarButton("", "New Topology", "document-new", NewTopology),
                ToolbarButton("", "Import Topology", "folder-open", ImportFromFile),
                ToolbarButton("", "Save Topology", "document-save", SaveTopology),
                ToolbarButton("", "Print Topology", "document-print", PrintTopology),
                ToolbarSeparator(), undoLayout, redoLayout, ToolbarSeparator(),
                ToolbarButton("", "Select / Move", "input-mouse", SelectTool),
                ToolbarButton("", "Draw rectangle", "edit-select-all", () => StartShape("Rectangle")),
                ToolbarButton("", "Fit Canvas", "zoom-fit-best", canvas.Fit), ToolbarSeparator(),
                ToolbarButton("", "Draw Cable", "insert-link", CableTool),
                ToolbarButton("", "Insert Text", "insert-text", InsertText),
                ToolbarSeparator(), start, consoles, analyzer, ToolbarSeparator(),
                simulationMode, ToolbarSeparator(), play, pause, stop, ToolbarSeparator(), grading
            }
        };
        var panes = new StackLayout
        {
            Orientation = Orientation.Horizontal, Spacing = 5, VerticalContentAlignment = VerticalAlignment.Stretch,
            Items = { palette, new StackLayoutItem(canvas, true), inspector }
        };
        Content = new StackLayout
        {
            Padding = 5, Spacing = 5, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Items = { menu, toolbar, new StackLayoutItem(panes, true), toolStatus }
        };
        StyleDesigner(menu, toolbar, palette, inspector);
        ConfigureLayoutHistory();
        RefreshTopology();
        canvas.Fit();
    }

    private void CaptureStudentStarter() => Edit(() =>
    {
        Call("Validate", working.ToJsonString());
        var captured = JsonNode.Parse((string)Call("CaptureStarter", working.ToJsonString())!)!;
        working["Simlet"] = captured["Simlet"]?.DeepClone();
        toolStatus.Text = "Student starter captured. Click Save Topology to apply it to the question.";
    });

    internal void ImportTopology(string path, bool preload)
    {
        Replace("Import", path, preload);
        ClearLayoutHistory();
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
                Resizable = true, AutoSize = false, Expand = index == headings.Length - 1,
                Width = index == headings.Length - 1 ? 167 : 58 });
        return grid;
    }

    private static Panel HeaderPanel(string text) => new()
    {
        BackgroundColor = Color.FromArgb(222, 230, 243),
        Padding = new Padding(6, 4),
        Content = new Label { Text = text, Font = SystemFonts.Bold(11) }
    };

    private static Gtk.CssProvider? designerCss;

    private static void StyleDesigner(Control menu, Control toolbar, Control palette, Control inspector)
    {
        static void Class(Control control, string name)
        {
            if (control.ControlObject is Gtk.Widget widget) widget.StyleContext.AddClass(name);
        }
        Class(menu, "gamma-topology-menu");
        Class(toolbar, "gamma-topology-toolbar");
        Class(palette, "gamma-topology-pane");
        Class(inspector, "gamma-topology-pane");
        if (designerCss != null) return;
        var css = designerCss = new Gtk.CssProvider();
        css.LoadFromData("""
            .gamma-topology-menu button { background: none; border-color: transparent; box-shadow: none; min-width: 0; padding: 2px 8px; }
            .gamma-topology-toolbar { background-color: #e9eaec; border: 1px solid #a8adb4; padding: 3px; }
            .gamma-topology-toolbar button, .gamma-topology-pane button { min-width: 0; padding: 2px 6px; }
            .gamma-topology-pane { background-color: #f5f5f6; border: 1px solid #9298a2; padding: 4px; }
            .gamma-topology-pane treeview header button { background: #cfdaef; color: #17202c; }
            button.gamma-topology-component { background: #d3e4f9; color: #162232; border: 1px solid #9cadc2; border-radius: 0; padding: 0 6px; }
            button.gamma-topology-component:hover { background: #bcd6f4; }
            """);
        Gtk.StyleContext.AddProviderForScreen(Gdk.Screen.Default, css, 800);
    }

    private static Button ToolButton(string text, string help, Action action)
    {
        var button = Button(text, action);
        button.MinimumSize = Size.Empty;
        button.Width = 32;
        button.ToolTip = help;
        return button;
    }

    private static Button FlatAction(string text, Action action)
    {
        var button = Button(text, action);
        button.MinimumSize = Size.Empty;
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
        var button = new Button { Text = title, MinimumSize = Size.Empty };
        button.Click += (_, _) => menu.Show(button, new PointF(0, button.Height));
        return button;
    }
    private static Button Button(string text, Action action)
    {
        var button = new Button { Text = text };
        button.Click += (_, _) => action();
        return button;
    }

    private static void AlignPaletteLabel(Gtk.Widget widget)
    {
        if (widget is Gtk.Label label)
        {
            label.Xalign = 0;
            label.Ellipsize = Pango.EllipsizeMode.End;
        }
        else if (widget is Gtk.Container container)
        {
            foreach (var child in container.Children) AlignPaletteLabel(child);
        }
    }

    private Button PaletteButton(string label, string kind, string description)
    {
        var button = Button(label, () => SetTool(kind, false));
        button.Image = canvas.ComponentIcon(kind)?.WithSize(33, 33);
        button.ToolTip = description;
        button.BackgroundColor = Color.FromArgb(226, 238, 249);
        button.MinimumSize = Size.Empty;
        if (button.ControlObject is Gtk.Widget native)
        {
            native.StyleContext.AddClass("gamma-topology-component");
            AlignPaletteLabel(native);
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
        previousLayout = CaptureLayout();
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
            new object?[] { (string?)device["Name"] ?? "", (string?)device["Kind"] ?? "",
                canvas.ComponentIcon((string?)device["Kind"])?.WithSize(24, 24) }).ToArray();
        canvas.Shapes = (working["DrawingShapes"] as JsonArray ?? new JsonArray()).OfType<JsonObject>().ToArray();
        canvas.TextLabels = (working["CanvasLabels"] as JsonArray ?? new JsonArray()).OfType<JsonObject>().ToArray();
        canvas.SetTopology(devices, links);
        RefreshIpMap();
    }

    private void RefreshIpMap()
    {
        bool ipv6 = family.SelectedIndex == 1;
        ipMap.Columns[2].HeaderText = ipv6 ? "IP Address (IPv6)" : "IP Address (IPv4)";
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
                string displayPort = port.Replace("GigabitEthernet", "Gi", StringComparison.OrdinalIgnoreCase)
                    .Replace("FastEthernet", "Fa", StringComparison.OrdinalIgnoreCase)
                    .Replace("Ethernet", "Eth", StringComparison.OrdinalIgnoreCase);
                return new[] { (string?)device["Name"] ?? "", displayPort,
                    (string.IsNullOrWhiteSpace(address) ? "unassigned" : (address + " " + mask).Trim()) + state };
            });
        }).ToArray();
    }
}
#endif

