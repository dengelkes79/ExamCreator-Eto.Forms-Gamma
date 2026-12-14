using System.Collections.Generic;
#if !ETO_WPF
using System;
using System.Collections.ObjectModel;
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
    private readonly StackLayout summary = new() { Spacing = 4, HorizontalContentAlignment = HorizontalAlignment.Stretch };
    private readonly Label counts = new();
    private readonly StackLayout ipMap = new() { Spacing = 4, HorizontalContentAlignment = HorizontalAlignment.Stretch };
    private readonly RadioButtonList family = new() { DataStore = new[] { "IPv4", "IPv6" }, SelectedIndex = 0 };
    private readonly DropDown from = new();
    private readonly DropDown to = new();
    private readonly Button connect = new() { Text = "Connect Interfaces" };
    private readonly TextBox name = new() { PlaceholderText = "Auto-generated if blank" };
    private readonly Label toolStatus = new() { Text = "Select and drag a device to move it." };
    private Endpoint[] endpoints = [];
    private string? component;
    private bool chooseCable;
    private Endpoint? cableStart;
    private (Form Window, Label Label, DropDown Choices)? cablePicker;
    private Endpoint[] cablePickerPorts = [];
    private readonly ObservableCollection<string> cablePortNames = new();
    private const string CablePickerKey = "Select cable interface";
    private StackLayout? cableInspector;
    private readonly Button cableToolButton;
    private readonly Button insertTextButton;
    private readonly Button drawingTextButton;
    internal event Action<JsonObject>? TopologySaved;

    internal NetworkTopologyDesigner(Type authoring, JsonObject? initial, Func<Form, JsonObject, bool>? saveFile = null)
    {
        this.authoring = authoring;
        catalog = JsonSerializer.Deserialize<Component[]>((string)Call("ComponentCatalog")!)!;
        canvas.SetArtworkProvider(authoring);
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
        void SelectTool() { if (!chooseCable) SetTool(null, false); }
        void CableTool() => SetTool(null, !chooseCable);
        void InsertText()
        {
            if (chooseCable) return;
            bool enable = !insertLabel;
            SetTool(null, false);
            if (!enable) return;
            SetInsertTextMode(true);
            toolStatus.Text = "Click the canvas to type. Click a label to edit it.";
        }
        var start = ToolbarButton("Start All Devices", "Start All Devices", "media-playback-start", () => Edit(() =>
        {
            EnsureLab();
            simulationRunning = true;
            RunLab("StartAll");
            RefreshLinkLights();
        }));
        var consoles = ToolbarButton("Open All Consoles", "Open All Consoles", "utilities-terminal", OpenConsoleGrid);
        var analyzer = FlatAction("Routing Analyzer", ShowRoutingAnalyzer);
        analyzer.Enabled = false;
        analyzer.ToolTip = "Switch to Simulation to use routing events and SPAN capture.";
        simulationMode.SelectedIndexChanged += (_, _) => analyzer.Enabled = CaptureEnabled;
        var grading = FlatAction("PBQ Grading Rules", EditGradingRules);
        void SaveTopology() => Edit(() =>
        {
            Call("Validate", working.ToJsonString());
            if (saveFile != null)
            {
                if (saveFile(this, working.DeepClone().AsObject())) toolStatus.Text = "Topology saved to file.";
                return;
            }
            TopologySaved?.Invoke(working.DeepClone().AsObject());
            toolStatus.Text = working["Simlet"] == null
                ? "Topology saved to the question. Save the exam to keep it. Use Set Student Starter to preload these configurations in Student Preview."
                : "Topology saved to the question. Save the exam to keep it. Student Preview uses the captured starter configuration.";
        });
        var save = Button("Save Topology", SaveTopology);
        var cancel = Button("Cancel", Close);

        canvas.PlaceDevice += point => Edit(() => PlaceSelectedComponent(point));
        canvas.ComponentDropped += (kind, point) => Edit(() =>
        {
            if (chooseCable) return;
            SetTool(kind, false);
            PlaceSelectedComponent(point);
            SetTool(null, false);
        });
        canvas.DeviceClicked += id =>
        {
            // Let GTK finish handling the canvas click before opening the modeless picker.
            RunCableAction("Could not queue the interface picker", () =>
                Application.Instance.AsyncInvoke(() =>
                    RunCableAction("Could not open the interface picker", () => PickCableDevice(id))));
        };
        canvas.DeviceActivated += id => { if (!insertLabel) OpenConsoles(id); };
        ConfigureDeviceContextMenu();
        ConfigureConnectionContextMenu();
        canvas.CanvasClicked += PlaceLabel;
        canvas.EditLabel += label => ShowLabelEditor(new PointF((float?)label["X"] ?? 0, (float?)label["Y"] ?? 0), label);
        canvas.DeleteItem += DeleteCanvasItem;
        ConfigureSimulation();
        connect.Click += (_, _) => Edit(ConnectSelectedInterfaces);
        from.SelectedIndexChanged += (_, _) => UpdateConnectButton();
        to.SelectedIndexChanged += (_, _) => UpdateConnectButton();
        family.SelectedIndexChanged += (_, _) => RefreshIpMap();

        canvas.ShapePlaced += SaveShape;
        canvas.DrawFailed += error => toolStatus.Text = "Unable to draw the topology. " + error.GetBaseException().Message;
        insertTextButton = FlatAction("Insert Text", InsertText);
        drawingTextButton = ToolButton("T", "Insert or edit text", InsertText);
        var drawing = new Expander
        {
            Header = "Drawing palette",
            Content = new StackLayout
            {
                Orientation = Orientation.Horizontal, Spacing = 3,
                Items =
                {
                    ToolButton("↖", "Select / Move", SelectTool),
                    ToolButton("□", "Draw rectangle", () => StartShape("Rectangle")),
                    ToolButton("○", "Draw ellipse", () => StartShape("Ellipse")),
                    ToolButton("╱", "Draw annotation line", () => StartShape("Line")),
                    drawingTextButton,
                    ToolButton("▣", "Draw or edit a text box", () => StartShape("Text Box"))
                }
            }
        };
        undoLayout = ToolbarButton("", "Undo", "edit-undo", () => RestoreHistory(undoLayouts, redoLayouts, undo: true));
        redoLayout = ToolbarButton("", "Redo", "edit-redo", () => RestoreHistory(redoLayouts, undoLayouts, undo: false));
        var menu = new TableLayout
        {
            Spacing = new Size(5, 3),
            Rows =
            {
                new TableRow(
                    MenuButton("File", ("New Topology", NewTopology), ("Import Topology…", ImportFromFile),
                        ("Save Topology", SaveTopology), ("Print Topology", PrintTopology),
                        ("Toggle imported student starter", () =>
                        {
                            preload.Checked = preload.Checked != true;
                            toolStatus.Text = preload.Checked == true ? "Imports will capture a starter if needed." : "Imports will preserve only an existing starter.";
                        }), ("Close", Close)),
                    MenuButton("Edit", ("Select All Devices", SelectAllDevices),
                        ("Cut Selection", () => DeleteSelectedDevices(cut: true)),
                        ("Copy Selection", CopyTopologySelection), ("Paste Selection", PasteTopologySelection),
                        ("Undo", undoLayout.PerformClick), ("Redo", redoLayout.PerformClick),
                        ("Select / Move", SelectTool), ("Draw Cable", CableTool), ("Insert Text", InsertText),
                        ("Draw Text Box", () => StartShape("Text Box"))),
                    MenuButton("View", CreateCanvasViewMenu()),
                    MenuButton("Options", ("Preferences…", ShowDesignerPreferences), ("Set Student Starter", CaptureStudentStarter), ("Router Hardware…", EditRouterHardware)),
                    insertTextButton, start, consoles, analyzer, simulationMode, zoomLabel, null)
            }
        };
        var toolbar = new StackLayout
        {
            Orientation = Orientation.Horizontal, Spacing = 5,
            Items = { FlatAction("Simulation controls…", ShowSimulationControls), grading,
                FlatAction("Close All Consoles", CloseConsoles), undoLayout, redoLayout }
        };

        var filter = new TextBox { PlaceholderText = "Search components…" };
        string[] featured = ["Router", "Switch", "Cisco ASA", "PC", "IP Phone", "Call Manager",
            "Server", "Database", "Monitoring", "Cloud", "Backup", "Wireless Access Point", "Layer 3 Switch"];
        var ordered = featured.SelectMany(label => catalog.Where(item => item.Label == label))
            .Concat(catalog.Where(item => !featured.Contains(item.Label))).ToArray();
        var buttons = ordered.Select(item => PaletteButton(item.Label, item.Kind, item.Description)).ToArray();
        var components = new StackLayout { Spacing = 2, HorizontalContentAlignment = HorizontalAlignment.Stretch };
        foreach (var button in buttons) components.Items.Add(button);
        string category = "Everything";
        var categoryTitle = "Components";
        void FilterComponents()
        {
            for (int i = 0; i < ordered.Length; i++)
            {
                var item = ordered[i];
                string query = filter.Text ?? "";
                buttons[i].Visible = MatchesCategory(item, category)
                    && (item.Label.Contains(query, StringComparison.OrdinalIgnoreCase)
                        || item.Description.Contains(query, StringComparison.OrdinalIgnoreCase));
            }
        }
        var palette = new StackLayout { Spacing = 4, HorizontalContentAlignment = HorizontalAlignment.Stretch };
        var palettePane = RegisterPane("Components", palette, new Size(300, 620));
        var paletteGrip = PaneGrip(palettePane, () => categoryTitle);
        Button Category(string glyph, string group) => ToolButton(glyph, group, () =>
        {
            category = group;
            categoryTitle = group == "Everything" ? "Components" : group;
            paletteGrip.Invalidate();
            FilterComponents();
        });
        filter.TextChanged += (_, _) => FilterComponents();
        cableToolButton = ToolButton("↝", "Enter Cable mode", CableTool);
        var componentTools = new TableLayout
        {
            Spacing = new Size(2, 2),
            Rows =
            {
                new TableRow(Category("◉", "Routers"), Category("⇄", "Switches"), Category("▣", "Endpoints"),
                    Category("⬡", "Security"), Category("☷", "Everything"), cableToolButton),
                new TableRow(ToolButton("✕", "Delete objects", ToggleDeleteTool), null)
            }
        };
        palette.Items.Add(paletteGrip);
        palette.Items.Add(componentTools);
        palette.Items.Add(drawing);
        palette.Items.Add(filter);
        palette.Items.Add(new StackLayoutItem(PaneScroller(components), true));
        palette.Items.Add(name);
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
        var summaryPanel = new StackLayout { Spacing = 5, HorizontalContentAlignment = HorizontalAlignment.Stretch };
        var summaryPane = RegisterPane("Topology Summary", summaryPanel, new Size(360, 450));
        summaryPanel.Items.Add(PaneGrip(summaryPane));
        summaryPanel.Items.Add(counts);
        summaryPanel.Items.Add(new StackLayoutItem(PaneScroller(summary), true));
        summaryPanel.Items.Add(cableOptions);

        var ipPanel = new StackLayout { Spacing = 5, HorizontalContentAlignment = HorizontalAlignment.Stretch };
        var ipPane = RegisterPane("IP Map", ipPanel, new Size(360, 420));
        ipPanel.Items.Add(PaneGrip(ipPane));
        ipPanel.Items.Add(family);
        ipPanel.Items.Add(BuildIpLegend());
        ipPanel.Items.Add(new StackLayoutItem(PaneScroller(ipMap), true));

        cableInspector = cableOptions;
        canvasViewport.Content = canvas;
        canvasViewport.SizeChanged += (_, _) => { if (fitCanvas) ApplyCanvasZoom(); };
        var panes = CreateDockLayout(palettePane, summaryPane, ipPane);
        Content = new StackLayout
        {
            Padding = 8, Spacing = 5, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Items = { menu, toolbar, CreateDockGuides(), new StackLayoutItem(panes, true), toolStatus, footer }
        };
        StyleDesigner(menu, toolbar, palette, summaryPanel, ipPanel);
        ConfigureLayoutHistory();
        RefreshTopology();
        RestoreCanvasNavigation();
        if (Devices.Length > 0) Edit(EnsureLab);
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
        var imported = JsonNode.Parse((string)Call("Import", path, preload)!)!.AsObject();
        imported["Links"] ??= new JsonArray();
        CloseConsoles();
        working = imported;
        ResetDesignerLab();
        RefreshTopology();
        ClearLayoutHistory();
        SetTool(null, false);
        RefreshCanvasBounds();
    }

    private JsonObject[] Devices => working["Devices"]!.AsArray().OfType<JsonObject>().ToArray();
    private JsonObject[] Links => working["Links"]!.AsArray().OfType<JsonObject>().ToArray();
    private static Gtk.CssProvider? designerCss;

    private static void StyleDesigner(Control menu, Control toolbar, params Control[] panes)
    {
        static void Class(Control control, string name)
        {
            if (control.ControlObject is Gtk.Widget widget) widget.StyleContext.AddClass(name);
        }
        Class(menu, "gamma-topology-menu");
        Class(toolbar, "gamma-topology-toolbar");
        foreach (var pane in panes) Class(pane, "gamma-topology-pane");
        if (designerCss != null) return;
        var css = designerCss = new Gtk.CssProvider();
        css.LoadFromData("""
            .gamma-topology-menu button { background: none; border-color: transparent; box-shadow: none; min-width: 0; padding: 2px 8px; }
            .gamma-topology-toolbar { background-color: #e9eaec; border: 1px solid #a8adb4; padding: 3px; }
            .gamma-topology-toolbar button, .gamma-topology-pane button { min-width: 0; padding: 2px 6px; }
            .gamma-topology-pane { background-color: #fafafa; border: 1px solid #d2d2d2; padding: 4px; }
            .gamma-topology-pane treeview header button { background: #cfdaef; color: #17202c; }
            button.gamma-topology-component { background: #edf6fc; color: #162232; border: 1px solid #9cadc2; border-radius: 4px; padding: 0 6px; }
            button.gamma-topology-component:hover { background: #bcd6f4; }
            button.gamma-cable-active { color: #b42325; }
            .gamma-topology-menu button.gamma-text-active, button.gamma-text-active {
                background: #cce5ff; color: #133c64; box-shadow: inset 0 0 0 1px #326b9c;
            }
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
        return MenuButton(title, menu);
    }

    private static Button MenuButton(string title, ContextMenu menu)
    {
        var button = new Button { Text = title, MinimumSize = Size.Empty };
        button.Click += (_, _) => ShowTopologyMenu(menu, button, new PointF(0, button.Height));
        return button;
    }

    private static void ShowTopologyMenu(ContextMenu menu, Control anchor, PointF point)
    {
        // Wayland needs a realized parent surface for a positioned popup.
        if (menu.ControlObject is Gtk.Menu nativeMenu && anchor.ControlObject is Gtk.Widget widget &&
            widget.Toplevel is Gtk.Window parent && parent.Window is { } surface &&
            widget.TranslateCoordinates(parent, (int)point.X, (int)point.Y, out int x, out int y))
        {
            if (nativeMenu.AttachWidget != widget) nativeMenu.AttachWidget = widget;
            nativeMenu.PopupAtRect(surface, new Gdk.Rectangle(x, y, 1, 1),
                Gdk.Gravity.SouthWest, Gdk.Gravity.NorthWest, null);
            return;
        }

        menu.Show(anchor, point);
    }
    private static Button Button(string text, Action action)
    {
        var button = new Button { Text = text };
        button.Click += (_, _) => action();
        return button;
    }

    private Button PaletteButton(string label, string kind, string description)
    {
        var button = Button(label, () => { if (!chooseCable) SetTool(kind, false); });
        button.Image = canvas.ComponentIcon(kind)?.WithSize(33, 33);
        button.ToolTip = description;
        button.BackgroundColor = Color.FromArgb(226, 238, 249);
        button.MinimumSize = Size.Empty;
        if (button.ControlObject is Gtk.Widget native)
        {
            native.StyleContext.AddClass("gamma-topology-component");
            Gtk.Drag.SourceSet(native, Gdk.ModifierType.Button1Mask,
                new[] { new Gtk.TargetEntry("UTF8_STRING", (Gtk.TargetFlags)0, 0) }, Gdk.DragAction.Copy);
            native.DragBegin += (_, _) => canvas.DraggedComponent = kind;
            native.DragDataGet += (_, e) => e.SelectionData.Text = kind;
            native.DragEnd += (_, _) => canvas.DraggedComponent = null;
        }
        return button;
    }

    private void SetInsertTextMode(bool enabled)
    {
        canvas.LabelMode = insertLabel = enabled;
        foreach (var button in new[] { insertTextButton, drawingTextButton })
        {
            if (button.ControlObject is not Gtk.Widget widget) continue;
            if (enabled) widget.StyleContext.AddClass("gamma-text-active");
            else widget.StyleContext.RemoveClass("gamma-text-active");
        }
    }

    private void SetTool(string? kind, bool cable)
    {
        if ((kind != null || cable) && !CanEditEquipment()) return;
        deleteMode = false;
        canvas.DeleteMode = false;
        component = kind;
        canvas.PlacementMode = kind != null;
        chooseCable = cable;
        cableToolButton.Text = cable ? "✕" : "↝";
        cableToolButton.ToolTip = cable ? "Exit Cable mode" : "Enter Cable mode";
        if (cableToolButton.ControlObject is Gtk.Widget cableWidget)
        {
            if (cable) cableWidget.StyleContext.AddClass("gamma-cable-active");
            else cableWidget.StyleContext.RemoveClass("gamma-cable-active");
        }
        canvas.ShapeTool = null;
        if (cableInspector != null) cableInspector.Visible = cable;
        canvas.CableMode = cable;
        SetInsertTextMode(false);
        SetCableStart(null);
        if (cablePicker is { } picker && picker.Window.Visible) picker.Window.Visible = false;
        toolStatus.Text = kind != null ? $"Click the canvas to place a {kind.ToLowerInvariant()}." :
            cable ? "Click the first device to select its interface." : "Select and drag a device to move it.";
    }

    private void PlaceSelectedComponent(PointF point)
    {
        if (component == null || !CanEditEquipment()) return;
        string deviceName = name.Text?.Trim() ?? "";
        if (deviceName.Length == 0)
        {
            string prefix = catalog.Single(item => item.Kind == component).Prefix;
            var names = Devices.Select(device => (string?)device["Name"]).ToHashSet(StringComparer.OrdinalIgnoreCase);
            int index = 1;
            while (names.Contains(prefix + index)) index++;
            deviceName = prefix + index;
        }
        var topology = JsonNode.Parse((string)Call("AddDevice", working.ToJsonString(), component, deviceName)!)!.AsObject();
        var added = topology["Devices"]!.AsArray().Last()!.AsObject();
        TopologyDesignerCanvas.SetLocation(added, canvas.SnapPosition(point));
        ApplyTopologyAddition(topology, "Devices", added);
        canvas.SelectDevice((string)added["Id"]!);
        name.Text = "";
        previousLayout = CaptureLayout();
    }

    private void PickCableDevice(string id)
    {
        if (!chooseCable || designerClosing || IsDisposed || cableStart?.DeviceId == id) return;
        if (cablePicker is { } existing && existing.Window.Visible)
        {
            existing.Window.BringToFront();
            return;
        }

        cablePickerPorts = endpoints.Where(endpoint => endpoint.DeviceId == id).ToArray();
        if (cablePickerPorts.Length == 0)
        {
            toolStatus.Text = "This device has no available interface. Click another device.";
            return;
        }

        string deviceName = DisplayDevice(Devices.Single(device => (string?)device["Id"] == id));
        var picker = cablePicker ??= CreateCablePicker();
        picker.Window.Title = $"Select interface — {deviceName}";
        picker.Label.Text = $"Available interface on {deviceName}";
        // Update the existing GTK combo box model instead of replacing it for each device.
        picker.Choices.SelectedIndex = -1;
        while (cablePortNames.Count > cablePickerPorts.Length)
            cablePortNames.RemoveAt(cablePortNames.Count - 1);
        for (int i = 0; i < cablePickerPorts.Length; i++)
        {
            string port = cablePickerPorts[i].Port;
            if (i == cablePortNames.Count) cablePortNames.Add(port);
            else if (cablePortNames[i] != port) cablePortNames[i] = port;
        }
        picker.Choices.SelectedIndex = 0;
        ShowTool(CablePickerKey, () => picker.Window);
    }

    private (Form Window, Label Label, DropDown Choices) CreateCablePicker()
    {
        var dialog = new Form { ClientSize = new Size(360, 128), Resizable = false };
        var label = new Label();
        var choices = new DropDown { DataStore = cablePortNames };
        void Cancel()
        {
            dialog.Visible = false;
            SetCableStart(null);
            if (chooseCable) toolStatus.Text = "Click the first device to select its interface.";
        }

        var apply = Button("Select interface", () => RunCableAction("Could not select the cable interface", () =>
        {
            if (!chooseCable || choices.SelectedIndex < 0 || choices.SelectedIndex >= cablePickerPorts.Length) return;
            var chosen = cablePickerPorts[choices.SelectedIndex];
            if (!endpoints.Contains(chosen) || cableStart is { } previous && !endpoints.Contains(previous))
                throw new InvalidOperationException("A selected interface is no longer available. Choose the first device again.");

            dialog.Visible = false;
            if (cableStart is { } first) ConnectEndpoints(first, chosen);
            else
            {
                SetCableStart(chosen);
                toolStatus.Text = $"Selected {chosen.Caption}. Click the second device.";
            }
        }));
        dialog.Closing += (_, e) =>
        {
            if (designerClosing) return;
            e.Cancel = true;
            Application.Instance.AsyncInvoke(() =>
            {
                if (!designerClosing && !dialog.IsDisposed && dialog.Visible)
                    RunCableAction("Could not dismiss the interface picker", Cancel);
            });
        };
        var layout = new StackLayout { Padding = 12, Spacing = 8, HorizontalContentAlignment = HorizontalAlignment.Stretch };
        layout.Items.Add(label);
        layout.Items.Add(choices);
        var actions = new StackLayout { Orientation = Orientation.Horizontal, Spacing = 8 };
        actions.Items.Add(apply);
        actions.Items.Add(Button("Cancel", () => RunCableAction("Could not dismiss the interface picker", Cancel)));
        layout.Items.Add(actions);
        dialog.Content = layout;
        return (dialog, label, choices);
    }

    private void RunCableAction(string title, Action action)
    {
        if (designerClosing || IsDisposed) return;
        try { action(); }
        catch (Exception error)
        {
            GtkExceptionPopup.Report(this, title, error);
            SetCableStart(null);
            if (cablePicker is { } picker && !picker.Window.IsDisposed && picker.Window.Visible)
                picker.Window.Visible = false;
            toolStatus.Text = "Cable selection failed. Click the first device to try again.";
        }
    }

    private void SetCableStart(Endpoint? endpoint)
    {
        cableStart = endpoint;
        canvas.SetCablePreviewSource(endpoint?.DeviceId);
    }

    private void ConnectSelectedInterfaces()
    {
        if (from.SelectedIndex < 0 || to.SelectedIndex < 0) return;
        ConnectEndpoints(endpoints[from.SelectedIndex], endpoints[to.SelectedIndex]);
    }

    private void ConnectEndpoints(Endpoint left, Endpoint right)
    {
        if (!CanEditEquipment()) return;
        var topology = JsonNode.Parse((string)Call("AddCable", working.ToJsonString(), left.DeviceId, left.Port, right.DeviceId, right.Port)!)!.AsObject();
        ApplyTopologyAddition(topology, "Links", topology["Links"]!.AsArray().Last()!.AsObject());
        SetCableStart(null);
        if (chooseCable) toolStatus.Text = "Click the first device to select its interface.";
    }

    private object? Call(string operation, params object[] args) => authoring.GetMethod(operation)!.Invoke(null, args);

    private void Edit(Action action)
    {
        try { action(); }
        catch (Exception error)
        {
            Console.Error.WriteLine(error);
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
        canvas.Shapes = (working["DrawingShapes"] as JsonArray ?? new JsonArray()).OfType<JsonObject>().ToArray();
        canvas.TextLabels = (working["CanvasLabels"] as JsonArray ?? new JsonArray()).OfType<JsonObject>().ToArray();
        canvas.SetTopology(devices, links);
        RefreshInspector();
    }

}
#endif
