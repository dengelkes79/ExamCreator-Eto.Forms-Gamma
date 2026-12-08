#if !ETO_WPF
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Eto.Drawing;
using Eto.Forms;

namespace ExamCreator_Eto.Forms;

internal sealed partial class NetworkTopologyDesigner
{
    private void ConfigureConnectionContextMenu()
    {
        var menu = new ContextMenu();
        var edit = new ButtonMenuItem { Text = "Edit Connection…" };
        menu.Items.Add(edit);
        string? linkId = null;
        edit.Click += (_, _) => { if (linkId is { } id) Edit(() => ShowConnectionEditor(id)); };
        canvas.LinkContextRequested += (id, point) =>
        {
            linkId = id;
            edit.Enabled = !canvas.EquipmentLocked;
            ShowTopologyMenu(menu, canvas, point);
        };
    }

    private static object FindTopologyItem(object topology, string collection, string id) =>
        ((IEnumerable)topology.GetType().GetProperty(collection, RuntimeMethods)!.GetValue(topology)!)
        .Cast<object>().Single(item => (string?)item.GetType().GetProperty("Id", RuntimeMethods)!.GetValue(item) == id);

    private bool IsSerialPort(string? port) => port != null &&
        (bool)CallRuntime("TopologyConnectionRules", "IsSerial", port)!;

    private void ShowConnectionEditor(string id)
    {
        if (!CanEditEquipment() || Links.FirstOrDefault(link => (string?)link["Id"] == id) is not { } link) return;
        ShowTool("Edit connection " + id, () =>
        {
            string fromId = (string)link["FromId"]!, toId = (string)link["ToId"]!;
            string Name(string deviceId) => (string)Devices.Single(device => (string?)device["Id"] == deviceId)["Name"]!;
            string fromName = Name(fromId), toName = Name(toId);
            var topology = ReadWorkingTopology();
            DropDown InterfacePicker(string deviceId, string key)
            {
                var device = FindTopologyItem(topology, "Devices", deviceId);
                var ports = ((IEnumerable<string>)CallRuntime("TopologyConnectionRules", "AvailablePorts", topology, device, id)!).ToArray();
                return new DropDown { DataStore = ports, SelectedIndex = Array.IndexOf(ports, (string?)link[key]) };
            }

            var source = InterfacePicker(fromId, "FromInterface");
            var destination = InterfacePicker(toId, "ToInterface");
            var label = new TextBox { Text = (string?)link["Label"] ?? "" };
            var dce = new DropDown();
            var dceRow = new StackLayout { Spacing = 5, HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Items = { new Label { Text = "Serial cable clock source" }, dce } };
            bool allowImplicit = link["SerialDceAtFrom"] == null && IsSerialPort((string?)link["FromInterface"]);
            dce.DataStore = allowImplicit ? new[] { $"{fromName} (DCE)", $"{toName} (DCE)", "Legacy implicit clocking" }
                : new[] { $"{fromName} (DCE)", $"{toName} (DCE)" };
            dce.SelectedIndex = (bool?)link["SerialDceAtFrom"] switch { true => 0, false => 1, _ => allowImplicit ? 2 : 0 };
            void ShowDce() => dceRow.Visible = IsSerialPort(source.SelectedValue as string) && IsSerialPort(destination.SelectedValue as string);
            source.SelectedIndexChanged += (_, _) => ShowDce();
            destination.SelectedIndexChanged += (_, _) => ShowDce();
            ShowDce();

            var dialog = new Form { Title = $"Edit Connection — {fromName} ↔ {toName}", ClientSize = new Size(420, 300), Resizable = true };
            var save = Button("Save", () => Edit(() =>
            {
                if (source.SelectedValue is not string fromPort || destination.SelectedValue is not string toPort)
                    throw new InvalidOperationException("Choose both interfaces.");
                bool? dceAtFrom = dceRow.Visible && dce.SelectedIndex < 2 ? dce.SelectedIndex == 0 : null;
                if (ApplyConnectionEdit(id, fromPort, toPort, label.Text, dceAtFrom)) dialog.Close();
            }));
            var layout = new DynamicLayout { Padding = 12, Spacing = new Size(7, 7) };
            layout.AddRow(new Label { Text = $"{fromName} source interface" }, source);
            layout.AddRow(new Label { Text = $"{toName} destination interface" }, destination);
            layout.AddRow(new Label { Text = "Label" }, label);
            layout.AddRow(dceRow);
            layout.Add(null, yscale: true);
            layout.AddRow(null, save, Button("Cancel", dialog.Close));
            dialog.Content = layout;
            return dialog;
        });
    }

    private bool ApplyConnectionEdit(string id, string fromPort, string toPort, string label, bool? dceAtFrom)
    {
        if (!CanEditEquipment()) return false;
        var link = Links.FirstOrDefault(item => (string?)item["Id"] == id)
            ?? throw new InvalidOperationException("This connection is no longer on the topology.");
        var topology = ReadWorkingTopology();
        var fromId = (string)link["FromId"]!;
        var toId = (string)link["ToId"]!;
        if (CallRuntime("TopologyConnectionRules", "Validate", topology, fromId, fromPort, toId, toPort, id) is string error)
            throw new InvalidOperationException(error);

        if (RuntimeTopology is { } runtime)
        {
            var liveLink = FindTopologyItem(runtime, "Links", id);
            var type = liveLink.GetType();
            type.GetProperty("FromInterface", RuntimeMethods)!.SetValue(liveLink, fromPort);
            type.GetProperty("ToInterface", RuntimeMethods)!.SetValue(liveLink, toPort);
            type.GetProperty("Label", RuntimeMethods)!.SetValue(liveLink, label);
            type.GetProperty("SerialDceAtFrom", RuntimeMethods)!.SetValue(liveLink, dceAtFrom);
        }
        link["FromInterface"] = fromPort;
        link["ToInterface"] = toPort;
        link["Label"] = label;
        link["SerialDceAtFrom"] = dceAtFrom;

        RefreshLinkLights();
        RefreshTopology();
        toolStatus.Text = "Connection updated.";
        return true;
    }
}
#endif
