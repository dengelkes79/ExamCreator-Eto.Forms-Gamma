#if !ETO_WPF
using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
using System.Text.Json.Nodes;
using Eto.Forms;

namespace ExamCreator_Eto.Forms;

public sealed partial class MainForm
{
    private Type? portableNetworkLab;

    private Control CreateNetworkCandidate(JsonObject question)
    {
        var launch = ActionButton("Open Network Lab...", () =>
        {
            try
            {
                if (question["NetworkTopology"] is not JsonObject topology)
                    throw new InvalidDataException("This question has no saved topology.");
                if (GetPortableNetworkLab() is not { } simulator) return;
                using var dialog = new GtkNetworkLabDialog(
                    Activator.CreateInstance(simulator, topology.ToJsonString())!,
                    ExamDocument.Value(question, "Name", "Network Lab"));
                dialog.ShowModal(this);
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

internal sealed class GtkNetworkLabDialog : Dialog
{
    private sealed record Device(string id, string name, string kind, string state, bool power, float x, float y);
    private sealed record Link(string id, string from, string to, string left, string right, bool up);
    private sealed record Snapshot(Device[] devices, Link[] links);

    private readonly object lab;
    private readonly TopologyDesignerCanvas diagram = new() { Height = 175, ReadOnly = true };
    private readonly UITimer timer = new() { Interval = 0.25 };
    private readonly DropDown devices = new();
    private readonly Label state = new();
    private readonly Label links = new() { Wrap = WrapMode.Word };
    private readonly TextArea output = new() { ReadOnly = true };
    private readonly TextBox command = new() { PlaceholderText = "Enter a device command" };
    private readonly Button power = new() { Text = "Power off" };
    private Snapshot? snapshot;
    private readonly System.Collections.Generic.Dictionary<string, string> transcripts = new();

    internal GtkNetworkLabDialog(object lab, string name)
    {
        this.lab = lab;
        GtkDeviceConsole.StyleTerminal(output, command);
        diagram.DeviceActivated += id =>
        {
            if (snapshot == null) return;
            devices.SelectedIndex = Array.FindIndex(snapshot.devices, device => device.id == id);
            command.Focus();
        };
        Title = name + " | Network Lab";
        ClientSize = new Eto.Drawing.Size(850, 600);
        var start = new Button { Text = "Start All Devices" };
        start.Click += (_, _) => { Run("StartAll"); RefreshDevices(); };
        var reset = new Button { Text = "Reset Attempt" };
        reset.Click += (_, _) =>
        {
            if (MessageBox.Show(this, "Restore the starter configuration and clear your commands?",
                "Reset Attempt", MessageBoxButtons.YesNo) != DialogResult.Yes) return;
            Run("Reset");
            transcripts.Clear();
            RefreshDevices();
            RefreshSelection();
        };
        power.Click += (_, _) =>
        {
            if (Selected is not { } current) return;
            Run("SetPower", current.id, current.state == "Off");
            RefreshDevices();
        };
        var send = new Button { Text = "Run" };
        send.Click += (_, _) => Execute();
        command.KeyDown += (_, e) =>
        {
            if (e.Key != Keys.Enter) return;
            e.Handled = true;
            Execute();
        };
        devices.SelectedIndexChanged += (_, _) => RefreshSelection();
        var close = new Button { Text = "Close" };
        close.Click += (_, _) => Close();
        var layout = new DynamicLayout { Padding = 12, Spacing = new Eto.Drawing.Size(8, 8) };
        var tasks = lab.GetType().GetProperty("Tasks")!.GetValue(lab) as string;
        if (!string.IsNullOrWhiteSpace(tasks)) layout.AddRow(new Label { Text = tasks, Wrap = WrapMode.Word });
        layout.AddRow(start, reset, null, close);
        layout.AddRow(new Label { Text = "Device" }, devices, state, power, null);
        layout.AddRow(diagram);
        layout.AddRow(links);
        layout.Add(output, yscale: true);
        layout.AddRow(command, send);
        Content = layout;

        timer.Elapsed += (_, _) =>
        {
            try { Run("Tick"); RefreshDevices(); }
            catch (Exception error)
            {
                timer.Stop();
                MessageBox.Show(this, error.GetBaseException().Message, "Network simulation stopped");
            }
        };
        Shown += (_, _) => timer.Start();
        Closed += (_, _) => { timer.Stop(); timer.Dispose(); };
        RefreshDevices();
    }

    private Device? Selected => snapshot?.devices.ElementAtOrDefault(devices.SelectedIndex);
    private object? Run(string name, params object[] args) => lab.GetType().GetMethod(name)!.Invoke(lab, args);

    private void RefreshDevices()
    {
        var updated = JsonSerializer.Deserialize<Snapshot>((string)Run("Describe")!)!;
        bool initialize = snapshot == null;
        snapshot = updated;
        if (initialize)
        {
            devices.DataStore = updated.devices.Select(device => device.name).ToArray();
            devices.SelectedIndex = 0;
            diagram.SetTopology(updated.devices.Select(d => new JsonObject
            {
                ["Id"] = d.id, ["Name"] = d.name, ["Kind"] = d.kind, ["X"] = d.x, ["Y"] = d.y
            }).ToArray(), updated.links.Select(link => new JsonObject
            {
                ["Id"] = link.id, ["FromId"] = link.from, ["ToId"] = link.to
            }).ToArray());
            diagram.Fit();
        }
        diagram.LinkStates = updated.links.ToDictionary(link => link.id, link => link.up);
        diagram.Invalidate();
        UpdateStatus();
    }

    private void RefreshSelection()
    {
        output.Text = Selected is { } current ? transcripts.GetValueOrDefault(current.id, "") : "";
        UpdateStatus();
    }

    private void UpdateStatus()
    {
        if (Selected is not { } current) return;
        state.Text = current.state;
        power.Enabled = current.power;
        power.Text = current.state == "Off" ? "Power on" : "Power off";
        links.Text = string.Join("   |   ", snapshot!.links.Where(link => link.from == current.id || link.to == current.id)
            .Select(link =>
            {
                bool outgoing = link.from == current.id;
                var peer = snapshot.devices.FirstOrDefault(device => device.id == (outgoing ? link.to : link.from));
                return (outgoing ? link.left : link.right) + " → " + peer?.name + " " + (outgoing ? link.right : link.left);
            }));
    }

    private void Execute()
    {
        if (Selected is not { } current) return;
        string input = command.Text;
        try
        {
            string prompt = (string)Run("Prompt", current.id)!;
            string response = (string)Run("Execute", current.id, input)!;
            output.Append(prompt + (prompt.StartsWith("Password", StringComparison.OrdinalIgnoreCase) ? "" : " " + input)
                + Environment.NewLine + response + Environment.NewLine, true);
            transcripts[current.id] = output.Text;
            command.Text = "";
        }
        catch (Exception error)
        {
            MessageBox.Show(this, error.GetBaseException().Message, "Device command failed");
        }
    }
}
#endif
