#if !ETO_WPF
using System;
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
    private readonly Dictionary<string, Form> consoleWindows = new(StringComparer.Ordinal);
    private readonly List<(string Id, GtkDeviceConsole Console)> consoleListeners = new();
    private readonly UITimer simulationTimer = new() { Interval = 0.25 };
    private const int Realtime = 0;
    private const int Paused = 1;
    private const int Stopped = 2;
    private readonly DropDown simulationMode = new() { DataStore = new[] { "Realtime", "Paused", "Stopped" }, SelectedIndex = Realtime };
    private int previousSimulationMode = Realtime;

    private void ChangeSimulationMode(int mode)
    {
        if (simulationMode.SelectedIndex == mode) return;
        simulationMode.SelectedIndex = mode;
    }

    private void ApplySimulationMode()
    {
        int mode = simulationMode.SelectedIndex;
        if (mode < 0 || mode == previousSimulationMode) return;
        int previous = previousSimulationMode;
        previousSimulationMode = mode;
        Edit(() =>
        {
            if (mode == Stopped)
            {
                CloseConsoles();
                RunLab("DisconnectAdapters");
                lab = null;
                canvas.LinkStates = Links.ToDictionary(link => (string)link["Id"]!, _ => false);
                canvas.Invalidate();
                toolStatus.Text = "Simulation stopped.";
            }
            else if (mode == Paused)
                toolStatus.Text = "Simulation paused.";
            else
            {
                if (Devices.Length > 0)
                {
                    EnsureLab();
                    if (previous == Stopped) RunLab("StartAll");
                    TickDesigner();
                }
                toolStatus.Text = "Simulation running in realtime.";
            }
        });
    }

    private void StepSimulation() => Edit(() =>
    {
        EnsureLab();
        ChangeSimulationMode(Paused);
        TickDesigner();
    });
    private bool insertLabel;

    private object? RunLab(string operation, params object[] args) =>
        lab?.GetType().GetMethod(operation)!.Invoke(lab, args);

    private void EnsureLab()
    {
        if (lab != null) return;
        if (Devices.Length == 0) throw new InvalidOperationException("Add a device or import a topology first.");
        Type type = authoring.Assembly.GetType("CertExamStudio_V2._0.GammaPortableLab", true)!;
        lab = Activator.CreateInstance(type, working.ToJsonString(), true)!;
    }

    private void ConfigureSimulation()
    {
        simulationMode.SelectedIndexChanged += (_, _) => ApplySimulationMode();
        simulationTimer.Elapsed += (_, _) =>
        {
            if (simulationMode.SelectedIndex == Realtime)
            {
                try
                {
                    TickDesigner();
                }
                catch (Exception error)
                {
                    ChangeSimulationMode(Paused);
                    toolStatus.Text = error.GetBaseException().Message;
                }
            }
        };
        Shown += (_, _) => simulationTimer.Start();
        Closed += (_, _) =>
        {
            RunLab("DisconnectAdapters");
            CloseConsoles();
            simulationTimer.Stop();
            simulationTimer.Dispose();
        };
    }

    private void RefreshLinkLights()
    {
        if (RunLab("Describe") is not string json) return;
        canvas.LinkStates = JsonNode.Parse(json)!["links"]!.AsArray().ToDictionary(
            link => (string)link!["id"]!, link => (bool)link!["up"]!);
        canvas.Invalidate();
    }

    private void TickDesigner()
    {
        if (lab?.GetType().GetMethod("TickWithConsoles") is { } tick)
            tick.Invoke(lab, new object[] { consoleListeners.Select(listener => listener.Id).Distinct().ToArray() });
        else
            RunLab("Tick");
        RefreshLinkLights();
        PollConsoleSyslog();
    }

    private void PollConsoleSyslog()
    {
        if (lab == null) return;
        var drain = lab.GetType().GetMethod("DrainConsoleSyslog");
        if (drain == null) return;
        foreach (var group in consoleListeners.GroupBy(listener => listener.Id))
        {
            var messages = (string)drain.Invoke(lab, new object[] { group.Key })!;
            foreach (var listener in group) listener.Console.AppendSyslog(messages);
        }
    }

    private void CloseConsoles()
    {
        foreach (var window in consoleWindows.Values.ToArray())
            window.Close();
    }

    private void OpenConsoles(string? id)
    {
        Edit(() =>
        {
            string windowKey = id ?? "";
            if (consoleWindows.TryGetValue(windowKey, out var existing))
            {
                if (existing.WindowState == WindowState.Minimized) existing.WindowState = WindowState.Normal;
                existing.BringToFront();
                return;
            }
            if (simulationMode.SelectedIndex == Stopped)
            {
                toolStatus.Text = "Click Play to start the simulation before opening a console.";
                return;
            }
            EnsureLab();
            var consoles = Devices.Where(device => id == null || (string?)device["Id"] == id).ToArray();
            if (consoles.Length == 0) return;
            var window = new Form
            {
                Title = id == null ? "Device Consoles" : (string?)consoles[0]["Name"] + " — Console",
                ClientSize = new Size(790, 510), Resizable = true, Owner = this
            };
            var tabs = new TabControl();
            var terminalViews = consoles.Select(device =>
            {
                string key = (string)device["Id"]!;
                var terminal = new GtkDeviceConsole(() => (string)RunLab("Prompt", key)!,
                    command => ExecuteDesignerCommand(key, command),
                    prefix => (string?)RunLab("CommandHelp", key, prefix),
                    input => (string)RunLab("CompleteCommand", key, input)!);
                if (consoles.Length > 1) tabs.Pages.Add(new TabPage { Text = (string?)device["Name"], Content = terminal });
                return (Id: key, Console: terminal);
            }).ToArray();
            var settings = Button("Device Settings…", () =>
            {
                var device = consoles[Math.Max(0, tabs.SelectedIndex)];
                string key = (string)device["Id"]!;
                using var configuration = new GtkDeviceSettings(key, RunLab, () =>
                {
                    var current = Devices.Single(item => (string?)item["Id"] == key);
                    var cli = JsonNode.Parse((string)RunLab("Configuration", key)!)!.AsObject();
                    // Hardware connections belong to this run, never to a saved exam.
                    if ((string?)current["Kind"] == "Cloud" && (string?)cli["Cloud"]?["Mode"] != "Simulated")
                    {
                        cli["Cloud"]!["PhysicalAdapter"] = "";
                        cli["Cloud"]!["Enabled"] = false;
                    }
                    current["Cli"] = cli;
                    RefreshIpMap();
                });
                configuration.ShowModal(window);
            });
            var close = Button("Close", window.Close);
            var footer = new StackLayout
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                Items = { settings, new StackLayoutItem(null, true), close }
            };
            window.Content = new StackLayout
            {
                Padding = 8,
                Spacing = 6,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Items = { new StackLayoutItem(terminalViews.Length == 1 ? terminalViews[0].Console : tabs, true), footer }
            };
            var updates = new UITimer { Interval = 0.5 };
            updates.Elapsed += (_, _) => { foreach (var terminal in terminalViews) terminal.Console.UpdatePrompt(); };
            window.Shown += (_, _) => { terminalViews[0].Console.FocusInput(); updates.Start(); };
            window.Closing += (_, _) =>
            {
                updates.Stop();
                foreach (var terminal in terminalViews) terminal.Console.StopScrolling();
            };
            window.Closed += (_, _) =>
            {
                consoleWindows.Remove(windowKey);
                foreach (var terminal in terminalViews) consoleListeners.Remove(terminal);
                updates.Dispose();
            };
            consoleWindows.Add(windowKey, window);
            window.Show();
            consoleListeners.AddRange(terminalViews);
        });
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
            RefreshIpMap();
        }
        return response;
    }

    private sealed record HardwareSlot(int Slot, string[] Cards, string Installed);

    private void EditRouterHardware() => Edit(() =>
    {
        var routers = Devices.Where(device => (string?)device["ComponentModel"] is "Cisco2811" or "Cisco2911").ToArray();
        if (routers.Length == 0)
        {
            toolStatus.Text = "Place a Cisco 2811 or Cisco 2911 to edit serial hardware.";
            return;
        }
        using var dialog = new Dialog { Title = "Router Hardware", ClientSize = new Size(455, 180) };
        var router = new DropDown { DataStore = routers.Select(item => (string?)item["Name"]).ToArray() };
        var slot = new DropDown();
        var card = new DropDown();
        HardwareSlot[] slots = [];
        string DeviceId() => (string)routers[router.SelectedIndex]["Id"]!;
        void LoadCards()
        {
            if (slot.SelectedIndex < 0) return;
            var selected = slots[slot.SelectedIndex];
            card.DataStore = new[] { "Empty" }.Concat(selected.Cards).ToArray();
            card.SelectedIndex = Array.IndexOf(selected.Cards, selected.Installed) + 1;
        }
        void LoadSlots()
        {
            if (router.SelectedIndex < 0) return;
            slot.SelectedIndex = -1;
            slots = JsonSerializer.Deserialize<HardwareSlot[]>((string)Call("SerialHardware", working.ToJsonString(), DeviceId())!)!;
            slot.DataStore = slots.Select(item => item.Slot == 4 ? "NM slot 1" : $"WAN slot {item.Slot + 1}").ToArray();
            if (slots.Length > 0) slot.SelectedIndex = 0;
        }
        router.SelectedIndexChanged += (_, _) => LoadSlots();
        slot.SelectedIndexChanged += (_, _) => LoadCards();
        int selectedIndex = Array.FindIndex(routers, device => (string?)device["Id"] == canvas.SelectedDeviceId);
        router.SelectedIndex = Math.Max(0, selectedIndex);
        var apply = Button("Apply", () =>
        {
            if (card.SelectedIndex < 0 || slot.SelectedIndex < 0) return;
            var selected = slots[slot.SelectedIndex];
            string selectedCard = card.SelectedIndex == 0 ? "" : selected.Cards[card.SelectedIndex - 1];
            try
            {
                Replace("ConfigureSerialCard", working.ToJsonString(), DeviceId(), selected.Slot, selectedCard);
                dialog.Close();
            }
            catch (Exception error)
            {
                MessageBox.Show(dialog, error.GetBaseException().Message, "Router Hardware");
            }
        });
        var cancel = Button("Cancel", dialog.Close);
        dialog.DefaultButton = apply;
        dialog.AbortButton = cancel;
        var layout = new DynamicLayout { Padding = 12, Spacing = new Size(8, 6) };
        layout.AddRow(new Label { Text = "Router" }, router);
        layout.AddRow(new Label { Text = "Slot" }, slot);
        layout.AddRow(new Label { Text = "Card" }, card);
        layout.AddRow(null, apply, cancel);
        dialog.Content = layout;
        dialog.ShowModal(this);
    });

    private void ShowRoutingAnalyzer() => Edit(() =>
    {
        EnsureLab();
        bool ipv6 = family.SelectedIndex == 1;
        string tables = string.Join(Environment.NewLine + Environment.NewLine, Devices.Select(device =>
            ((string?)device["Name"], (string)RunLab("RoutingTable", (string)device["Id"]!, ipv6)!))
            .Where(table => table.Item2.Length > 0).Select(table => table.Item1 + Environment.NewLine + table.Item2));
        using var dialog = new Dialog { Title = ipv6 ? "Routing Analyzer — IPv6" : "Routing Analyzer — IPv4",
            ClientSize = new Size(820, 520), Resizable = true };
        var text = new TextArea { ReadOnly = true, Text = tables.Length == 0 ? "No routing tables are available." : tables };
        text.Font = new Font(FontFamilies.Monospace, 10);
        dialog.Content = text;
        dialog.ShowModal(this);
    });

    private void StartShape(string kind)
    {
        SetTool(null, false);
        canvas.ShapeTool = kind;
        toolStatus.Text = "Drag on the canvas to draw a " + kind.ToLowerInvariant() + ".";
    }

    private void SaveShape(string kind, PointF start, PointF end)
    {
        if (kind == "Line"
            ? Math.Abs(start.X - end.X) + Math.Abs(start.Y - end.Y) < 4
            : Math.Abs(start.X - end.X) < 4 || Math.Abs(start.Y - end.Y) < 4) return;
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
        if (!insertLabel) return;
        using var dialog = new Dialog { Title = "Insert Text", ClientSize = new Size(390, 120) };
        var input = new TextBox();
        var add = Button("Insert", () =>
        {
            if (string.IsNullOrWhiteSpace(input.Text)) return;
            working["CanvasLabels"] ??= new JsonArray();
            working["CanvasLabels"]!.AsArray().Add(new JsonObject
            {
                ["Id"] = Guid.NewGuid().ToString("N"), ["Text"] = input.Text.Trim(),
                ["X"] = point.X, ["Y"] = point.Y, ["FontSize"] = 16
            });
            RefreshTopology();
            SetTool(null, false);
            dialog.Close();
        });
        dialog.DefaultButton = add;
        dialog.Content = new StackLayout { Padding = 12, Spacing = 8,
            HorizontalContentAlignment = HorizontalAlignment.Stretch, Items = { input, add } };
        dialog.ShowModal(this);
    }

    private void EditGradingRules() => Edit(() =>
    {
        if (Devices.Length == 0) throw new InvalidOperationException("Add a device or import a topology first.");
        var rules = working["GradingRules"]?.DeepClone().AsArray() ?? new JsonArray();
        using var dialog = new Dialog { Title = "PBQ Grading Rules", ClientSize = new Size(625, 430), Resizable = true };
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
        var apply = Button("Apply", () => { working["GradingRules"] = rules; dialog.Close(); });
        var cancel = Button("Cancel", dialog.Close);
        var layout = new DynamicLayout { Padding = 10, Spacing = new Size(6, 6) };
        layout.Add(list, yscale: true);
        layout.AddRow(device, port, property);
        layout.AddRow(expected, points, add, remove);
        layout.AddRow(null, apply, cancel);
        dialog.Content = layout;
        dialog.ShowModal(this);
    });
}
#endif

