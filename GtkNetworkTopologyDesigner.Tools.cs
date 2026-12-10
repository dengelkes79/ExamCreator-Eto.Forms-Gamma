#if !ETO_WPF
using System;
using System.Collections;
using System.Linq;
using System.Collections.Generic;
using System.Text.Json.Nodes;
using System.Text.Json;
using Eto.Drawing;
using Eto.Forms;

namespace ExamCreator_Eto.Forms;

internal sealed partial class NetworkTopologyDesigner
{
    private object? lab;
    private JsonArray? designerDevices;
    private readonly Dictionary<string, Form> consoleWindows = new(StringComparer.Ordinal);
    private readonly List<(string Id, GtkDeviceConsole Console)> consoleListeners = new();
    private readonly UITimer simulationTimer = new() { Interval = 0.25 };
    private readonly DropDown simulationMode = new() { DataStore = new[] { "Realtime", "Simulation" }, SelectedIndex = 0 };
    private bool simulationRunning = true;
    private bool designerClosing;
    private int inspectorTicks;
    private bool insertLabel;

    private object? RunLab(string operation, params object[] args) =>
        lab?.GetType().GetMethod(operation)!.Invoke(lab, args);

    private void EnsureLab()
    {
        if (lab != null) return;
        if (Devices.Length == 0) throw new InvalidOperationException("Add a device or import a topology first.");
        Type type = authoring.Assembly.GetType("CertExamStudio_V2._0.GammaPortableLab", true)!;
        lab = Activator.CreateInstance(type, working.ToJsonString(), true)!;
        var topology = RuntimeTopology!;
        CallRuntime("TopologySimulationRuntime", "SetCaptureEnabled", topology, false);
        runtimeCaptureEnabled = false;
        var snapshot = JsonNode.Parse((string)RunLab("Describe")!)!;
        foreach (var device in snapshot["devices"]!.AsArray())
            if ((bool?)device?["power"] == true && (string?)device?["state"] != "Off")
                RunLab("SetPower", (string)device!["id"]!, false);

        // The portable lab ticks during construction and while initializing power.
        // Discard those events once, before exposing the new run to the Analyzer.
        CallRuntime("ProtocolEventJournal", "Clear", topology);
        CallRuntime("TopologyEigrpRouting", "ClearPacketEvents", topology);
        CallRuntime("SimulatedSpanJournal", "Clear", topology);
        RefreshLinkLights();
        ApplyCaptureMode();
        RefreshIpMap();
    }

    private object ReadWorkingTopology() => authoring.GetMethod("Read", RuntimeMethods)!.Invoke(null, [working])!;

    private void CopyTopologySelection() => Edit(() =>
    {
        if (chooseCable) return;
        int count = CopyDeviceGroup(canvas.SelectedDeviceIds());
        toolStatus.Text = count == 0 ? "Select devices to copy." : $"Copied {count} device(s).";
    });

    private int CopyDeviceGroup(HashSet<string> ids) =>
        (int)CallRuntime("TopologyDesignerClipboard", "Copy", ReadWorkingTopology(),
            ids, new HashSet<string>(), new HashSet<string>())!;

    private void PasteTopologySelection() => Edit(() =>
    {
        if (chooseCable || !CanEditEquipment()) return;
        var copy = CallRuntime("TopologyDesignerClipboard", "PreparePaste", ReadWorkingTopology());
        if (copy == null)
        {
            toolStatus.Text = "Copy a topology selection first.";
            return;
        }

        JsonObject[] Items(string name) =>
            ((IEnumerable)copy.GetType().GetProperty(name, RuntimeMethods)!.GetValue(copy)!)
            .Cast<object>().Select(item => JsonSerializer.SerializeToNode(item)!.AsObject()).ToArray();

        var paste = new PasteEdit(Items("Devices"), Items("Links"), canvas.SelectedDeviceIds());
        ApplyGroupPaste(paste);
        undoLayouts.Push(paste);
        redoLayouts.Clear();
        previousLayout = CaptureLayout();
        RefreshHistoryButtons();
    });

    private void ApplyGroupPaste(PasteEdit paste, (int Index, JsonObject Rule)[]? restoredRules = null)
    {
        var updated = working.DeepClone().AsObject();
        foreach (var device in paste.Devices) updated["Devices"]!.AsArray().Add(device.DeepClone());
        foreach (var link in paste.Links) updated["Links"]!.AsArray().Add(link.DeepClone());
        if (restoredRules is { Length: > 0 })
        {
            updated["GradingRules"] ??= new JsonArray();
            var rules = updated["GradingRules"]!.AsArray();
            foreach (var (index, rule) in restoredRules)
                rules.Insert(Math.Min(index, rules.Count), rule.DeepClone());
        }
        Call("Validate", updated.ToJsonString());
        ApplyTopologyAdditions(updated, paste.Devices.Select(device => ("Devices", device))
            .Concat(paste.Links.Select(link => ("Links", link))));
        canvas.SelectDevices(paste.Devices.Select(device => (string)device["Id"]!).ToHashSet());
        toolStatus.Text = $"Pasted {paste.Devices.Length} device(s) and {paste.Links.Length} cable(s).";
    }

    private void DeleteSelectedDevices(bool cut = false) => Edit(() =>
    {
        if (chooseCable || !CanEditEquipment()) return;
        var ids = canvas.SelectedDeviceIds();
        if (ids.Count == 0)
        {
            if (cut) toolStatus.Text = "Select devices to cut.";
            return;
        }
        var devices = Devices.Where(device => ids.Contains((string)device["Id"]!))
            .Select(device => device.DeepClone().AsObject()).ToArray();
        var links = Links.Where(link => ids.Contains((string)link["FromId"]!) || ids.Contains((string)link["ToId"]!))
            .Select(link => link.DeepClone().AsObject()).ToArray();
        var rules = (working["GradingRules"] as JsonArray ?? new JsonArray())
            .Select((rule, index) => (rule, index))
            .Where(item => (string?)item.rule?["DeviceId"] is { } id && ids.Contains(id))
            .Select(item => (item.index, item.rule!.DeepClone().AsObject())).ToArray();
        var group = new PasteEdit(devices, links, ids);
        if (cut && CopyDeviceGroup(ids) == 0) return;
        RemoveDeviceGroup(group);
        if (cut) toolStatus.Text = $"Cut {devices.Length} device(s).";
        undoLayouts.Push(new DeleteEdit(group, rules));
        redoLayouts.Clear();
        previousLayout = CaptureLayout();
        RefreshHistoryButtons();
    });

    private void RestoreDeletedDevices(DeleteEdit deletion)
    {
        ApplyGroupPaste(deletion.Group, deletion.Rules);
        toolStatus.Text = "Restored deleted devices and cables.";
    }

    private void UndoGroupPaste(PasteEdit paste)
    {
        RemoveDeviceGroup(paste);
        canvas.SelectDevices(paste.PreviousSelection);
        toolStatus.Text = "Undid group paste.";
    }

    private void RemoveDeviceGroup(PasteEdit group)
    {
        var ids = group.Devices.Select(device => (string)device["Id"]!).ToHashSet();
        var updated = working.DeepClone().AsObject();
        void Remove(string key, Func<JsonNode, bool> matches)
        {
            if (updated[key] is not JsonArray entries) return;
            for (int i = entries.Count - 1; i >= 0; i--)
                if (entries[i] is { } entry && matches(entry)) entries.RemoveAt(i);
        }

        Remove("Links", link => ids.Contains((string)link["FromId"]!) || ids.Contains((string)link["ToId"]!));
        Remove("Devices", device => ids.Contains((string)device["Id"]!));
        Remove("GradingRules", rule => (string?)rule["DeviceId"] is { } id && ids.Contains(id));
        Call("Validate", updated.ToJsonString());
        working = updated;
        RemoveFromRunningTopology(ids);
        RefreshTopology();
        toolStatus.Text = $"Deleted {group.Devices.Length} device(s).";
    }

    private void ApplyTopologyAddition(JsonObject updated, string collectionName, JsonObject added) =>
        ApplyTopologyAdditions(updated, [(collectionName, added)]);

    private void ApplyTopologyAdditions(JsonObject updated, IEnumerable<(string Collection, JsonObject Item)> additions)
    {
        if (RuntimeTopology is { } topology)
        {
            // Prepare the copies before changing the live topology or its engine state.
            var prepared = new List<(IList Collection, object Item)>();
            foreach (var (name, added) in additions)
            {
                var collection = (IList)topology.GetType().GetProperty(name, RuntimeMethods)!.GetValue(topology)!;
                var itemType = collection.GetType().GenericTypeArguments[0];
                var item = JsonSerializer.Deserialize(added.ToJsonString(), itemType)!;
                if (name == "Devices") CallRuntime("TopologyDevicePower", "Off", item, null!);
                prepared.Add((collection, item));
            }
            foreach (var (collection, item) in prepared) collection.Add(item);
        }
        working = updated;
        if (lab == null) EnsureLab();
        else RefreshLinkLights();
        RefreshTopology();
    }

    private void RemoveFromRunningTopology(IEnumerable<string> deviceIds)
    {
        if (lab == null || RuntimeTopology is not { } topology) return;
        if (deviceIds.Any(consoleTiles.ContainsKey)) consoleGrid?.Close();
        foreach (string deviceId in deviceIds)
            if (consoleWindows.GetValueOrDefault(deviceId) is { } console) console.Close();
        void RemoveMissing(string collectionName, JsonObject[] remaining)
        {
            var ids = remaining.Select(item => (string?)item["Id"]).ToHashSet();
            var items = (IList)topology.GetType().GetProperty(collectionName, RuntimeMethods)!.GetValue(topology)!;
            for (int i = items.Count - 1; i >= 0; i--)
            {
                var item = items[i]!;
                if (!ids.Contains((string?)item.GetType().GetProperty("Id", RuntimeMethods)!.GetValue(item)))
                    items.RemoveAt(i);
            }
        }

        foreach (string deviceId in deviceIds) RunLab("SetPower", deviceId, false);
        RemoveMissing("Links", Links);
        RemoveMissing("Devices", Devices);
        foreach (string deviceId in deviceIds)
        {
            foreach (string cache in new[] { "routers", "hosts", "pendingBoots" })
                ((IDictionary)lab.GetType().GetField(cache, RuntimeMethods)!.GetValue(lab)!).Remove(deviceId);
        }
        RefreshLinkLights();
    }

    private void ResetDesignerLab()
    {
        foreach (var host in consoleWindows.Values.OfType<GtkDeviceSettings>().ToArray()) host.Close();
        RunLab("DisconnectAdapters");
        lab = null;
        canvas.ClearRuntimeState();
        if (Devices.Length == 0) return;
        EnsureLab();
    }

    private void ShowSimulationControls() => ShowTool("Simulation controls", () =>
    {
        var form = new Form { Title = "Simulation controls", ClientSize = new Size(425, 135) };
        var status = new Label { Text = simulationRunning ? "Running" : "Paused" };
        var play = Button("Play", () => { simulationRunning = true; status.Text = "Running"; });
        var pause = Button("Pause", () => { simulationRunning = false; status.Text = "Paused"; });
        var step = Button("Step", () => Edit(() =>
        {
            simulationRunning = false;
            status.Text = "Paused";
            EnsureLab();
            TickDesigner();
        }));
        var stop = Button("Stop", () => Edit(() =>
        {
            simulationRunning = false;
            status.Text = "Stopped";
            CloseConsoles();
            ResetDesignerLab();
        }));
        var layout = new DynamicLayout { Padding = 12, Spacing = new Size(8, 8) };
        layout.AddRow(status);
        layout.AddRow(play, pause, step, stop, null, Button("Close", form.Close));
        form.Content = layout;
        return form;
    });

    private void ConfigureSimulation()
    {
        simulationMode.SelectedIndexChanged += (_, _) => Edit(ApplyCaptureMode);
        simulationTimer.Elapsed += (_, _) =>
        {
            if (!simulationRunning) return;
            try { TickDesigner(); }
            catch (Exception error)
            {
                simulationRunning = false;
                GtkExceptionPopup.Report(this, "Network simulation paused", error);
                toolStatus.Text = "Simulation paused after an error. " + error.GetBaseException().Message;
            }
        };
        Shown += (_, _) => simulationTimer.Start();
        Closing += (_, _) =>
        {
            if (designerClosing) return;
            designerClosing = true;
            finishLabelEdit?.Invoke(false);
            finishBoxEdit?.Invoke(false);
            simulationTimer.Stop();
            CloseTools();
            CloseConsoles();
            RunLab("DisconnectAdapters");
            simulationTimer.Dispose();
        };
    }

    private void RefreshLinkLights()
    {
        if (lab == null || RunLab("Describe") is not string json) return;
        var snapshot = JsonNode.Parse(json)!;
        designerDevices = snapshot["devices"]!.AsArray();
        RefreshAnalyzerCapture();
        var links = snapshot["links"]!.AsArray().ToDictionary(
            link => (string)link!["id"]!, link => (bool)link!["up"]!);
        var power = designerDevices.Where(device => (bool?)device?["power"] == true)
            .ToDictionary(device => (string)device!["id"]!, device => (string?)device!["state"] ?? "Unknown");
        var hostnames = designerDevices.OfType<JsonObject>()
            .Where(device => GtkNetworkDeviceConsole.HasTopologyHostname((string?)device["kind"]))
            .ToDictionary(device => (string)device["id"]!,
                device => GtkNetworkDeviceConsole.ReadHostname(lab, (string)device["id"]!));
        if (canvas.UpdateRuntimeState(links, power, hostnames)) RefreshSummaryLabels();
    }

    private void TickDesigner()
    {
        if (lab?.GetType().GetMethod("TickWithConsoles") is { } tick)
            tick.Invoke(lab, new object[] { consoleListeners.Select(listener => listener.Id).Distinct().ToArray() });
        else
            RunLab("Tick");
        RefreshLinkLights();
        PollConsoleSyslog();
        if (lab != null && ++inspectorTicks % 4 == 0) RefreshIpMap();
    }

    private void PollConsoleSyslog()
    {
        if (lab == null) return;
        var drain = lab.GetType().GetMethod("DrainConsoleSyslog");
        if (drain == null) return;
        foreach (var group in consoleListeners.GroupBy(listener => listener.Id))
        {
            if (consoleWindows.GetValueOrDefault(group.Key) is GtkNetworkDeviceConsole deviceConsole)
                deviceConsole.RefreshBootState();
            if (consoleTiles.TryGetValue(group.Key, out var tile))
                RefreshConsoleTile(group.Key, tile);
            var messages = (string)drain.Invoke(lab, new object[] { group.Key })!;
            foreach (var listener in group) listener.Console.AppendSyslog(messages);
        }
    }

    private static void DeferDeviceWindowClose(Form window)
    {
        if (window.ControlObject is not Gtk.Window native) return;
        bool pending = false;

        [GLib.ConnectBefore]
        void OnDelete(object sender, Gtk.DeleteEventArgs e)
        {
            // Let GTK finish the delete signal before Eto closes the native window.
            e.RetVal = true;
            if (pending) return;
            pending = true;
            Application.Instance.AsyncInvoke(() =>
            {
                pending = false;
                if (!window.IsDisposed && window.Visible) window.Close();
            });
        }

        native.DeleteEvent += OnDelete;
        window.Closed += (_, _) => native.DeleteEvent -= OnDelete;
    }

    private void CloseConsoles()
    {
        consoleGrid?.Close();
        foreach (var window in consoleWindows.Values.ToArray())
            window.Close();
    }

    private void ConfigureDeviceContextMenu()
    {
        var menu = new ContextMenu();
        string? targetId = null;
        ButtonMenuItem Add(string text, Action<string> action)
        {
            var item = new ButtonMenuItem { Text = text };
            item.Click += (_, _) =>
            {
                if (targetId is { } id && Devices.Any(device => (string?)device["Id"] == id))
                    Edit(() => action(id));
            };
            menu.Items.Add(item);
            return item;
        }

        void OpenTab(string id, Action<GtkNetworkDeviceConsole> show)
        {
            OpenConsoles(id);
            if (consoleWindows.GetValueOrDefault(id) is GtkNetworkDeviceConsole console) show(console);
        }

        Add("Edit device properties", id => OpenTab(id, console => console.ShowConfig()));
        var open = Add("Open CLI Console (simulated)", id => OpenTab(id, console => console.ShowCli()));
        Add("Delete device", id => DeleteCanvasItem(Devices.Single(device => (string?)device["Id"] == id)));

        canvas.DeviceContextRequested += (id, point) =>
        {
            targetId = id;
            var device = Devices.Single(item => (string?)item["Id"] == id);
            open.Text = GtkDeviceSettings.HasDeviceWindow((string?)device["Kind"])
                ? "Open Device" : "Open CLI Console (simulated)";
            ShowTopologyMenu(menu, canvas, point);
        };
    }

    private void OpenConsoles(string id)
    {
        Edit(() =>
        {
            if (consoleWindows.TryGetValue(id, out var existing))
            {
                if (existing.WindowState == WindowState.Minimized) existing.WindowState = WindowState.Normal;
                existing.BringToFront();
                return;
            }
            EnsureLab();
            var consoles = Devices.Where(device => (string?)device["Id"] == id).ToArray();
            if (consoles.Length == 0) return;
            if (GtkDeviceSettings.HasDeviceWindow((string?)consoles[0]["Kind"]))
            {
                var host = new GtkDeviceSettings(id, RunLab, () => SaveHostConfiguration(id), () => lab, SaveDeviceConfiguration);
                host.Closed += (_, _) => consoleWindows.Remove(id);
                consoleWindows.Add(id, host);
                GtkWindowControls.UseIndependentTitleBar(host, "device-" + id);
                DeferDeviceWindowClose(host);
                host.Show();
                return;
            }
            if (GtkNetworkDeviceConsole.Supports((string?)consoles[0]["Kind"]))
            {
                var terminal = CreateDesignerTerminal(id);
                var router = new GtkNetworkDeviceConsole(id, terminal, this,
                    () => designerDevices?.OfType<JsonObject>().FirstOrDefault(device => (string?)device["id"] == id),
                    () => lab, () => consoleWindows.Values.ToArray(), () => SaveDeviceConfiguration(id), name =>
                    {
                        GtkNetworkDeviceConsole.RenameDevice(lab!, id, name);
                        var device = Devices.Single(item => (string?)item["Id"] == id);
                        device["Name"] = name;
                        device["UseDisplayName"] = true;
                        RefreshLinkLights();
                        RefreshTopology();
                    });
                var routerUpdates = new UITimer { Interval = .4 };
                routerUpdates.Elapsed += (_, _) => router.RefreshDevice();
                router.Shown += (_, _) => routerUpdates.Start();
                router.Closing += (_, _) => { if (!routerUpdates.IsDisposed) routerUpdates.Stop(); };
                router.Closed += (_, _) =>
                {
                    consoleWindows.Remove(id);
                    consoleListeners.Remove((id, terminal));
                    if (!routerUpdates.IsDisposed) routerUpdates.Dispose();
                };
                consoleWindows.Add(id, router);
                consoleListeners.Add((id, terminal));
                GtkWindowControls.UseIndependentTitleBar(router, "device-" + id);
                DeferDeviceWindowClose(router);
                router.Show();
                return;
            }
            var window = new Form
            {
                Title = (string?)consoles[0]["Name"] + " — Console",
                ClientSize = new Size(790, 510), Resizable = true, Owner = this
            };
            var deviceTerminal = CreateDesignerTerminal(id);
            void ShowSettings() => ShowTool("Device settings " + id, () => new GtkDeviceSettings(id, RunLab, () =>
            {
                var current = Devices.Single(item => (string?)item["Id"] == id);
                var cli = JsonNode.Parse((string)RunLab("Configuration", id)!)!.AsObject();
                // A live hardware connection belongs to this run.
                if ((string?)current["Kind"] == "Cloud" && (string?)cli["Cloud"]?["Mode"] != "Simulated")
                {
                    cli["Cloud"]!["PhysicalAdapter"] = "";
                    cli["Cloud"]!["Enabled"] = false;
                }
                current["Cli"] = cli;
                RefreshIpMap();
            }) { Owner = window });
            var footer = new StackLayout
            {
                Orientation = Orientation.Horizontal, Spacing = 8,
                Items = { Button("Device Settings…", ShowSettings), new StackLayoutItem(null, true), Button("Close", window.Close) }
            };
            window.Content = new StackLayout
            {
                Padding = 8, Spacing = 6, HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Items = { new StackLayoutItem(deviceTerminal, true), footer }
            };
            var updates = new UITimer { Interval = 0.5 };
            updates.Elapsed += (_, _) => deviceTerminal.UpdatePrompt();
            window.Shown += (_, _) => { deviceTerminal.FocusInput(); updates.Start(); };
            window.Closing += (_, _) =>
            {
                if (!updates.IsDisposed) updates.Stop();
                deviceTerminal.StopScrolling();
            };
            window.Closed += (_, _) =>
            {
                consoleWindows.Remove(id);
                consoleListeners.Remove((id, deviceTerminal));
                if (!updates.IsDisposed) updates.Dispose();
            };
            consoleWindows.Add(id, window);
            consoleListeners.Add((id, deviceTerminal));
            window.Show();
        });
    }

    private void SaveHostConfiguration(string id)
    {
        var device = Devices.SingleOrDefault(item => (string?)item["Id"] == id);
        if (device == null || lab == null) return;
        var name = GtkNetworkDeviceConsole.ReadDeviceHardware(lab, id, "Name");
        bool renamed = !JsonNode.DeepEquals(device["Name"], name);
        if (renamed) device["Name"] = name;
        SaveDeviceConfiguration(id);
        if (renamed) RefreshTopology();
    }

    private void SaveDeviceConfiguration(string id)
    {
        var device = Devices.Single(item => (string?)item["Id"] == id);
        device["Cli"] = JsonNode.Parse((string)RunLab("Configuration", id)!);
        var ports = GtkNetworkDeviceConsole.ReadDeviceHardware(lab!, id, "Interfaces");
        var serial = GtkNetworkDeviceConsole.ReadDeviceHardware(lab!, id, "SerialCards");
        bool hardwareChanged = !JsonNode.DeepEquals(device["Interfaces"], ports) || !JsonNode.DeepEquals(device["SerialCards"], serial);
        if (hardwareChanged)
        {
            device["Interfaces"] = ports;
            device["SerialCards"] = serial;
            RefreshTopology();
        }
        RefreshLinkLights();
        RefreshIpMap();
    }

    private string ExecuteDesignerCommand(string id, string command)
    {
        var device = Devices.Single(item => (string?)item["Id"] == id);
        string before = (string)RunLab("Configuration", id)!;
        string response = (string)RunLab("Execute", id, command)!;
        string after = (string)RunLab("Configuration", id)!;
        if (before != after)
        {
            device["Cli"] = JsonNode.Parse(after);
            RefreshLinkLights();
            RefreshIpMap();
        }
        return response;
    }

    private void EditRouterHardware() => Edit(() =>
    {
        var routers = Devices.Where(device => (string?)device["ComponentModel"] is "Cisco2811" or "Cisco2911").ToArray();
        var selected = routers.FirstOrDefault(device => (string?)device["Id"] == canvas.SelectedDeviceId) ?? routers.FirstOrDefault();
        if (selected == null) throw new InvalidOperationException("Place a Cisco 2811 or Cisco 2911 to edit serial hardware.");
        string id = (string)selected["Id"]!;
        OpenConsoles(id);
        if (consoleWindows.TryGetValue(id, out var window) && window is GtkNetworkDeviceConsole console)
            console.ShowPhysical();
    });

    private void StartShape(string kind)
    {
        if (chooseCable || !CanEditEquipment()) return;
        SetTool(null, false);
        canvas.ShapeTool = kind;
        toolStatus.Text = "Drag on the canvas to draw a " + kind.ToLowerInvariant() + ".";
    }

    private void SaveShape(string kind, PointF start, PointF end)
    {
        if (kind == "Line"
            ? Math.Abs(start.X - end.X) + Math.Abs(start.Y - end.Y) < 4
            : Math.Abs(start.X - end.X) < 4 || Math.Abs(start.Y - end.Y) < 4) return;
        if (kind == "Text Box")
        {
            OpenTextBox(new PointF(Math.Min(start.X, end.X), Math.Min(start.Y, end.Y)),
                new SizeF(Math.Abs(end.X - start.X), Math.Abs(end.Y - start.Y)), null);
            return;
        }
        working["DrawingShapes"] ??= new JsonArray();
        working["DrawingShapes"]!.AsArray().Add(new JsonObject
        {
            ["Id"] = Guid.NewGuid().ToString("N"), ["Kind"] = kind,
            ["X1"] = start.X, ["Y1"] = start.Y, ["X2"] = end.X, ["Y2"] = end.Y,
            ["Stroke"] = "#FF475569", ["StrokeWidth"] = 2, ["FillOpacity"] = 0
        });
        RefreshTopology();
    }

    private void PlaceLabel(PointF point)
    {
        if (insertLabel) ShowLabelEditor(point, null);
    }

    private Gtk.Popover? labelEditor;
    private Gtk.Entry? labelInput;
    private Action<bool>? finishLabelEdit;

    private void ShowLabelEditor(PointF point, JsonObject? existing)
    {
        // A modal popover grabs input. Open it after GTK finishes the canvas click.
        Application.Instance.AsyncInvoke(() =>
        {
            if (designerClosing || IsDisposed || (!insertLabel && canvas.ShapeTool != "Text Box")) return;
            if (TopologyDesignerCanvas.TextBoxSize(existing) is { } size)
                OpenTextBox(point, size, existing);
            else if (insertLabel)
                Edit(() => BeginInlineLabel(point, existing));
        });
    }

    private void BeginInlineLabel(PointF point, JsonObject? existing)
    {
        if (!CanEditEquipment() || canvas.ControlObject is not Gtk.Widget anchor) return;
        if (labelEditor == null)
        {
            var input = labelInput = new Gtk.Entry { WidthChars = 28 };
            var editor = labelEditor = new Gtk.Popover(anchor) { Position = Gtk.PositionType.Bottom };
            editor.Add(input);
            input.Show();
            input.Activated += (_, _) => finishLabelEdit?.Invoke(true);
            editor.Closed += (_, _) => finishLabelEdit?.Invoke(true);
            [GLib.ConnectBefore]
            void CancelOnEscape(object sender, Gtk.KeyPressEventArgs args)
            {
                if (args.Event.Key != Gdk.Key.Escape) return;
                args.RetVal = true;
                finishLabelEdit?.Invoke(false);
            }
            input.KeyPressEvent += CancelOnEscape;
        }

        var original = working;
        var position = canvas.ToScreen(point);
        labelEditor.PointingTo = new Gdk.Rectangle((int)position.X, (int)position.Y, 1, 1);
        labelInput!.Text = ((string?)existing?["Text"] ?? "")
            .Replace("\r\n", " ").Replace('\r', ' ').Replace('\n', ' ');
        finishLabelEdit = save =>
        {
            finishLabelEdit = null;
            string text = labelInput.Text.Trim();
            labelEditor.Popdown();
            if (!save || designerClosing || IsDisposed || !ReferenceEquals(working, original) ||
                text.Length == 0 || !CanEditEquipment()) return;

            Edit(() =>
            {
                if (existing != null)
                {
                    if (working["CanvasLabels"] is not JsonArray labels || !labels.Contains(existing) ||
                        (string?)existing["Text"] == text) return;
                    existing["Text"] = text;
                }
                else
                {
                    working["CanvasLabels"] ??= new JsonArray();
                    working["CanvasLabels"]!.AsArray().Add(new JsonObject
                    {
                        ["Id"] = Guid.NewGuid().ToString("N"),
                        ["X"] = point.X, ["Y"] = point.Y, ["Text"] = text, ["FontSize"] = 16f
                    });
                }
                RefreshTopology();
                RecordLayout();
            });
        };
        labelEditor.Popup();
        labelInput.GrabFocus();
        if (existing != null) labelInput.SelectRegion(0, -1);
    }

    private void EditGradingRules() => Edit(() => ShowTool("PBQ Grading Rules", () =>
    {
        if (Devices.Length == 0) throw new InvalidOperationException("Add a device or import a topology first.");
        var rules = working["GradingRules"]?.DeepClone().AsArray() ?? new JsonArray();
        var original = working;
        var dialog = new Form { Title = "PBQ Grading Rules", ClientSize = new Size(625, 430), Resizable = true };
        var devices = Devices;
        var device = new DropDown { DataStore = devices.Select(d => (string?)d["Name"]).ToArray(), SelectedIndex = 0 };
        var port = new DropDown();
        void LoadPorts()
        {
            port.DataStore = devices[device.SelectedIndex]["Interfaces"]?.AsArray().Select(p => (string?)p).ToArray() ?? [];
            port.SelectedIndex = 0;
        }
        device.SelectedIndexChanged += (_, _) => { if (device.SelectedIndex >= 0) LoadPorts(); };
        LoadPorts();
        string[] properties = ["Hostname", "Address", "Mask", "Description"];
        var property = new DropDown { DataStore = new[] { "Hostname", "IPv4 address", "IPv4 mask", "Interface description" }, SelectedIndex = 0 };
        var expected = new TextBox { PlaceholderText = "Expected value" };
        var points = new NumericStepper { MinValue = 1, MaxValue = 100, Value = 5 };
        var list = new ListBox();
        void Refresh() => list.DataStore = rules.Select(rule =>
        {
            string? id = (string?)rule?["DeviceId"];
            string? name = (string?)devices.FirstOrDefault(d => (string?)d["Id"] == id)?["Name"];
            return $"{name} {(string?)rule?["Interface"]} · {(string?)rule?["Property"]} = {(string?)rule?["Expected"]} ({(int?)rule?["Points"]} pts)";
        }).ToArray();
        Refresh();
        var add = Button("Add Rule", () =>
        {
            if (device.SelectedIndex < 0 || property.SelectedIndex < 0 || string.IsNullOrWhiteSpace(expected.Text)
                || (property.SelectedIndex != 0 && port.SelectedIndex < 0)) return;
            var current = devices[device.SelectedIndex];
            rules.Add(new JsonObject
            {
                ["Id"] = Guid.NewGuid().ToString("N"), ["DeviceId"] = current["Id"]?.DeepClone(),
                ["Interface"] = property.SelectedIndex == 0 ? "" : (string?)current["Interfaces"]![port.SelectedIndex],
                ["Property"] = properties[property.SelectedIndex], ["Expected"] = expected.Text.Trim(), ["Points"] = (int)points.Value
            });
            Refresh();
        });
        var remove = Button("Remove Rule", () => { if (list.SelectedIndex >= 0) { rules.RemoveAt(list.SelectedIndex); Refresh(); } });
        var apply = Button("Apply", () =>
        {
            if (ReferenceEquals(working, original)) working["GradingRules"] = rules;
            dialog.Close();
        });
        var cancel = Button("Cancel", dialog.Close);
        var layout = new DynamicLayout { Padding = 10, Spacing = new Size(6, 6) };
        layout.Add(list, yscale: true);
        layout.AddRow(device, port, property);
        layout.AddRow(expected, points, add, remove);
        layout.AddRow(null, apply, cancel);
        dialog.Content = layout;
        return dialog;
    }));
}
#endif

