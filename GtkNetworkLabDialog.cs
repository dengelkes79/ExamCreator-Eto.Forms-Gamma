#if !ETO_WPF
using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
using System.Text.Json.Nodes;
using Eto.Drawing;
using Eto.Forms;

namespace ExamCreator_Eto.Forms;

public sealed partial class MainForm
{
    private Type? portableNetworkLab;
    private readonly Dictionary<JsonObject, GtkNetworkLabDialog> openNetworkLabs = new(ReferenceEqualityComparer.Instance);

    private Control CreateNetworkCandidate(JsonObject question)
    {
        var launch = ActionButton("Open Network Lab...", () =>
        {
            try
            {
                if (openNetworkLabs.TryGetValue(question, out var existing))
                {
                    if (existing.WindowState == WindowState.Minimized) existing.WindowState = WindowState.Normal;
                    existing.BringToFront();
                    return;
                }
                if (question["NetworkTopology"] is not JsonObject topology)
                    throw new InvalidDataException("This question has no saved topology.");
                if (GetPortableNetworkLab() is not { } simulator) return;
                var window = new GtkNetworkLabDialog(
                    Activator.CreateInstance(simulator, topology.ToJsonString())!,
                    ExamDocument.Value(question, "Name", "Network Lab"), topology) { Owner = this };
                openNetworkLabs.Add(question, window);
                window.Closed += (_, _) => openNetworkLabs.Remove(question);
                window.Show();
            }
            catch (Exception error)
            {
                MessageBox.Show(this, error.GetBaseException().Message, "Could not open network lab");
            }
        });

        return new StackLayout
        {
            Padding = 16, Spacing = 10,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            Items =
            {
                Heading(ExamDocument.Value(question, "Name", "Network Lab")),
                new Label { Text = ExamDocument.Value(question, "Stem"), Wrap = WrapMode.Word },
                launch
            }
        };
    }

    private Type? GetPortableNetworkLab()
    {
        if (portableNetworkLab == null)
        {
            string path = Path.Combine(AppContext.BaseDirectory, "NetworkSimulator", "PortableNetwork.dll");
            if (!File.Exists(path))
                throw new FileNotFoundException("This Gamma installation is missing its bundled network simulator. Rebuild or reinstall the complete GTK build.", path);
            if (!File.Exists(Path.ChangeExtension(path, ".deps.json")))
                throw new InvalidDataException("This Gamma installation is missing the simulator dependency manifest.");
            var context = new PortableSimulatorContext(path);
            portableNetworkLab = context.LoadFromAssemblyPath(path)
                .GetType("CertExamStudio_V2._0.GammaPortableLab", throwOnError: true)!;
        }
        return portableNetworkLab;
    }

    private Type? GetNetworkAuthoring() => GetPortableNetworkLab()?.Assembly.GetType(
        "CertExamStudio_V2._0.GammaTopologyAuthoring", throwOnError: true);

    private sealed class PortableSimulatorContext(string path) : AssemblyLoadContext("Portable network simulator")
    {
        private readonly AssemblyDependencyResolver resolver = new(path);
        protected override Assembly? Load(AssemblyName name) =>
            resolver.ResolveAssemblyToPath(name) is { } assembly ? LoadFromAssemblyPath(assembly) : null;
    }
}

internal sealed class GtkNetworkLabDialog : Form
{
    private sealed record Device(string id, string name, string kind, string state, bool power, float x, float y);
    private sealed record Link(string id, string from, string to, string left, string right, bool up);
    private sealed record Snapshot(Device[] devices, Link[] links);

    private readonly object lab;
    private readonly TopologyDesignerCanvas diagram = new() { ReadOnly = true };
    private readonly UITimer timer = new() { Interval = 0.25 };
    private readonly ListBox devices = new() { Width = 230 };
    private readonly Button openConsole = new() { Text = "Open selected device" };
    private readonly Label state = new();
    private readonly Label simulationStatus = new() { Wrap = WrapMode.Word };
    private readonly Label links = new() { Wrap = WrapMode.Word };
    private readonly Button settings;
    private readonly Button power = new() { Text = "Power off" };
    private readonly JsonObject? topology;
    private readonly Dictionary<string, Form> deviceTools = new();
    private Snapshot? snapshot;
    private bool closing;
    private readonly Dictionary<string, (Form Window, GtkDeviceConsole Terminal)> consoles = new();

    internal GtkNetworkLabDialog(object lab, string name, JsonObject? topology = null)
    {
        this.lab = lab;
        this.topology = topology;
        diagram.DrawFailed += error =>
        {
            simulationStatus.Text = "Unable to draw the topology. " + error.GetBaseException().Message;
        };
        diagram.SetArtworkProvider(lab.GetType().Assembly.GetType("CertExamStudio_V2._0.GammaTopologyAuthoring", true)!);
        diagram.DeviceActivated += id =>
        {
            if (snapshot == null) return;
            devices.SelectedIndex = Array.FindIndex(snapshot.devices, device => device.id == id);
            OpenSelectedConsole();
        };
        Title = name + " — Student Network PBQ Lab (Instructor Preview)";
        ClientSize = new Size(1150, 760);
        MinimumSize = new Size(800, 500);
        var start = new Button { Text = "Start All Devices" };
        start.Click += (_, _) => RunLabAction(() =>
        {
            Run("StartAll");
            RefreshDevices();
            simulationStatus.Text = "";
            timer.Start();
        });
        var reset = new Button { Text = "Reset Attempt" };
        reset.Click += (_, _) => RunLabAction(() =>
        {
            if (MessageBox.Show(this, "Restore the starter configuration and clear your commands?",
                "Reset Attempt", MessageBoxButtons.YesNo) != DialogResult.Yes) return;
            CloseDeviceTools();
            CloseConsoles();
            Run("Reset");
            RestoreDefaultPower();
            RefreshDevices();
            simulationStatus.Text = "";
            timer.Start();
        });
        power.Click += (_, _) => RunLabAction(() =>
        {
            if (Selected is not { } current) return;
            Run("SetPower", current.id, current.state == "Off");
            RefreshDevices();
        });
        devices.SelectedIndexChanged += (_, _) =>
        {
            if (Selected is { } current) diagram.SelectDevice(current.id);
            UpdateStatus();
        };
        devices.Activated += (_, _) => OpenSelectedConsole();
        openConsole.Click += (_, _) => OpenSelectedConsole();
        settings = new Button { Text = "Device Settings…" };
        settings.Click += (_, _) =>
        {
            if (Selected is not { } current) return;
            if (GtkNetworkDeviceConsole.Supports(current.kind))
            {
                OpenSelectedConsole();
                ((GtkNetworkDeviceConsole)consoles[current.id].Window).ShowConfig();
            }
            else ShowDeviceSettings(current);
        };
        var close = new Button { Text = "Close" };
        close.Click += (_, _) => Close();
        var header = new DynamicLayout { Spacing = new Size(8, 8) };
        header.AddRow(new Label { Text = name, Font = SystemFonts.Bold() }, start, reset, null, close);
        var tasks = lab.GetType().GetProperty("Tasks")!.GetValue(lab) as string;
        if (!string.IsNullOrWhiteSpace(tasks))
        {
            header.Add(new Expander
            {
                Header = "Guided tasks",
                Expanded = true,
                Content = new Scrollable
                {
                    Height = 120,
                    Content = new Label { Text = tasks, Wrap = WrapMode.Word }
                }
            });
        }
        var sidebar = new StackLayout
        {
            Width = 230,
            Spacing = 8,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Items =
            {
                new Label { Text = "Devices", Font = SystemFonts.Bold() },
                new StackLayoutItem(devices, true),
                openConsole, state, power, settings, links
            }
        };
        var body = new StackLayout
        {
            Orientation = Orientation.Horizontal,
            VerticalContentAlignment = VerticalAlignment.Stretch,
            Spacing = 12,
            Items = { sidebar, new StackLayoutItem(diagram, true) }
        };
        Content = new StackLayout
        {
            Padding = 12,
            Spacing = 8,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Items = { header, simulationStatus, new StackLayoutItem(body, true) }
        };

        timer.Elapsed += (_, _) =>
        {
            try
            {
                if (lab.GetType().GetMethod("TickWithConsoles") is { } tick)
                    tick.Invoke(lab, new object[] { consoles.Keys.ToArray() });
                else
                    Run("Tick");
                RefreshDevices();
                var drain = lab.GetType().GetMethod("DrainConsoleSyslog");
                foreach (var (id, console) in consoles)
                {
                    RunLabAction(() =>
                    {
                        if (console.Window is GtkNetworkDeviceConsole router) router.RefreshDevice();
                        console.Terminal.UpdatePrompt();
                        if (drain != null)
                            console.Terminal.AppendSyslog((string)drain.Invoke(lab, new object[] { id })!);
                    });
                }
            }
            catch (Exception error)
            {
                timer.Stop();
                ReportSimulationError("Network simulation stopped", error);
            }
        };
        Shown += (_, _) => timer.Start();
        Closing += (_, _) =>
        {
            if (closing) return;
            closing = true;
            timer.Stop();
            CloseDeviceTools();
            CloseConsoles();
            timer.Dispose();
            Run("DisconnectAdapters");
        };
        RestoreDefaultPower();
        RefreshDevices();
    }

    private void RestoreDefaultPower()
    {
        var initial = JsonSerializer.Deserialize<Snapshot>((string)Run("Describe")!)!;
        foreach (var device in initial.devices.Where(device => device.power && device.state != "Off"))
            Run("SetPower", device.id, false);
    }

    private void RunLabAction(Action action)
    {
        try { action(); }
        catch (Exception error) { ReportSimulationError("Network lab action failed", error); }
    }

    private void ReportSimulationError(string label, Exception error)
    {
        string message = label + ". " + error.GetBaseException().Message;
        if (simulationStatus.Text == message) return;
        simulationStatus.Text = message;
        GtkExceptionPopup.Report(this, label, error);
    }

    private static string DeviceCaption(Device device) => device.power ? $"{device.name} · {device.state}" : device.name;

    private Device? Selected => snapshot?.devices.ElementAtOrDefault(devices.SelectedIndex);
    private object? Run(string name, params object[] args) => lab.GetType().GetMethod(name)!.Invoke(lab, args);

    private void RefreshDevices()
    {
        var updated = JsonSerializer.Deserialize<Snapshot>((string)Run("Describe")!)!;
        bool initialize = snapshot == null;
        bool renamed = snapshot != null && !snapshot.devices.Select(device => device.name)
            .SequenceEqual(updated.devices.Select(device => device.name));
        bool listChanged = snapshot == null || !snapshot.devices.Select(DeviceCaption).SequenceEqual(updated.devices.Select(DeviceCaption));
        snapshot = updated;
        if (initialize || renamed)
        {
            diagram.TextLabels = (topology?["CanvasLabels"] as JsonArray ?? new JsonArray()).OfType<JsonObject>().ToArray();
            diagram.Shapes = (topology?["DrawingShapes"] as JsonArray ?? new JsonArray()).OfType<JsonObject>().ToArray();
            var originalDevices = (topology?["Devices"] as JsonArray ?? new JsonArray()).OfType<JsonObject>()
                .ToDictionary(device => (string)device["Id"]!);
            var originalLinks = (topology?["Links"] as JsonArray ?? new JsonArray()).OfType<JsonObject>()
                .ToDictionary(link => (string)link["Id"]!);
            diagram.SetTopology(updated.devices.Select(d => new JsonObject
            {
                ["Id"] = d.id, ["Name"] = d.name, ["Kind"] = d.kind, ["X"] = d.x, ["Y"] = d.y,
                ["NameOffsetX"] = originalDevices.GetValueOrDefault(d.id)?["NameOffsetX"]?.DeepClone(),
                ["NameOffsetY"] = originalDevices.GetValueOrDefault(d.id)?["NameOffsetY"]?.DeepClone(),
                ["ComponentModel"] = originalDevices.GetValueOrDefault(d.id)?["ComponentModel"]?.DeepClone()
            }).ToArray(), updated.links.Select(link => new JsonObject
            {
                ["Id"] = link.id, ["FromId"] = link.from, ["ToId"] = link.to,
                ["Label"] = originalLinks.GetValueOrDefault(link.id)?["Label"]?.DeepClone(),
                ["LabelOffsetX"] = originalLinks.GetValueOrDefault(link.id)?["LabelOffsetX"]?.DeepClone(),
                ["LabelOffsetY"] = originalLinks.GetValueOrDefault(link.id)?["LabelOffsetY"]?.DeepClone()
            }).ToArray());
            if (initialize) diagram.Fit();
        }
        if (listChanged)
        {
            int selection = devices.SelectedIndex;
            devices.DataStore = updated.devices.Select(DeviceCaption).ToArray();
            devices.SelectedIndex = updated.devices.Length == 0 ? -1 : Math.Clamp(selection, 0, updated.devices.Length - 1);
        }
        diagram.UpdateRuntimeState(updated.links.ToDictionary(link => link.id, link => link.up),
            updated.devices.Where(device => device.power).ToDictionary(device => device.id, device => device.state),
            updated.devices.Where(device => GtkNetworkDeviceConsole.HasTopologyHostname(device.kind))
                .ToDictionary(device => device.id, device => GtkNetworkDeviceConsole.ReadHostname(lab, device.id)));
        UpdateStatus();
    }

    private void CloseConsoles()
    {
        foreach (var console in consoles.Values.ToArray()) console.Window.Close();
    }

    private void ShowDeviceSettings(Device device) => ShowDeviceTool("settings:" + device.id, this,
        () => new GtkDeviceSettings(device.id, Run, RefreshDevices, () => lab));

    private void OpenSelectedConsole()
    {
        if (Selected is not { } current) return;
        if (GtkDeviceSettings.HasDeviceWindow(current.kind))
        {
            ShowDeviceSettings(current);
            return;
        }
        if (consoles.TryGetValue(current.id, out var existing))
        {
            if (existing.Window.WindowState == WindowState.Minimized)
                existing.Window.WindowState = WindowState.Normal;
            existing.Window.BringToFront();
            existing.Terminal.FocusInput();
            return;
        }

        var terminal = new GtkDeviceConsole(
            () => (string)Run("Prompt", current.id)!,
            command => (string)Run("Execute", current.id, command)!,
            prefix => (string?)Run("CommandHelp", current.id, prefix),
            input => (string)Run("CompleteCommand", current.id, input)!);
        Form[] Peers() => consoles.Values.Select(entry => entry.Window).ToArray();
        Form window;
        if (GtkNetworkDeviceConsole.Supports(current.kind))
        {
            window = new GtkNetworkDeviceConsole(current.id, terminal, this,
                () => snapshot?.devices.FirstOrDefault(device => device.id == current.id) is { } now
                    ? new JsonObject { ["name"] = now.name, ["kind"] = now.kind, ["state"] = now.state, ["power"] = now.power } : null,
                () => lab, Peers, RefreshDevices, name => GtkNetworkDeviceConsole.RenameDevice(lab, current.id, name));
        }
        else
        {
            window = new Form
            {
                Title = current.name + " — Console",
                ClientSize = new Size(790, 510),
                Owner = this,
                Content = terminal
            };
            terminal.AddWindowMenus(window, Peers, () => ShowConsolePower(window, current.id));
            window.Shown += (_, _) => terminal.FocusInput();
            window.Closing += (_, _) => terminal.StopScrolling();
        }
        window.Closed += (_, _) => consoles.Remove(current.id);
        consoles.Add(current.id, (window, terminal));
        window.Show();
    }

    private void ShowDeviceTool(string key, Form owner, Func<Form> create)
    {
        if (deviceTools.TryGetValue(key, out var existing))
        {
            if (existing.WindowState == WindowState.Minimized) existing.WindowState = WindowState.Normal;
            existing.BringToFront();
            return;
        }
        var window = create();
        window.Owner = owner;
        window.Closed += (_, _) => deviceTools.Remove(key);
        deviceTools.Add(key, window);
        window.Show();
    }

    private void CloseDeviceTools()
    {
        foreach (var window in deviceTools.Values.ToArray()) window.Close();
    }

    private void ShowConsolePower(Form owner, string id) => ShowDeviceTool("power:" + id, owner, () =>
    {
        Device CurrentDevice() => snapshot!.devices.Single(device => device.id == id);
        var dialog = new Form { Title = "Physical — " + CurrentDevice().name, ClientSize = new Size(380, 160) };
        var deviceState = new Label();
        var toggle = new Button();
        void UpdatePower()
        {
            var device = CurrentDevice();
            deviceState.Text = "State: " + device.state;
            toggle.Text = device.state == "Off" ? "Power On" : "Power Off";
            toggle.Enabled = device.power;
        }
        toggle.Click += (_, _) =>
        {
            Run("SetPower", id, CurrentDevice().state == "Off");
            RefreshDevices();
            UpdatePower();
        };
        var configuration = new Button { Text = "Device Settings…" };
        configuration.Click += (_, _) =>
        {
            ShowDeviceTool("settings:" + id, this, () => new GtkDeviceSettings(id, Run, () =>
            {
                RefreshDevices();
                if (!dialog.IsDisposed) UpdatePower();
            }));
        };
        var close = new Button { Text = "Close" };
        close.Click += (_, _) => dialog.Close();
        var layout = new DynamicLayout { Padding = 12, Spacing = new Size(8, 8) };
        layout.AddRow(deviceState);
        layout.AddRow(toggle, configuration, null);
        layout.Add(null, yscale: true);
        layout.AddRow(null, close);
        dialog.Content = layout;
        UpdatePower();
        return dialog;
    });

    private void UpdateStatus()
    {
        var current = Selected;
        openConsole.Enabled = settings.Enabled = current != null;
        power.Enabled = current?.power == true;
        if (current == null)
        {
            state.Text = links.Text = "";
            return;
        }
        state.Text = current.state;
        power.Text = current.state == "Off" ? "Power on" : "Power off";
        links.Text = string.Join("   |   ", snapshot!.links.Where(link => link.from == current.id || link.to == current.id)
            .Select(link =>
            {
                bool outgoing = link.from == current.id;
                var peer = snapshot.devices.FirstOrDefault(device => device.id == (outgoing ? link.to : link.from));
                return (outgoing ? link.left : link.right) + " → " + peer?.name + " " + (outgoing ? link.right : link.left);
            }));
    }

}
#endif
