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
    private sealed record ConsoleTile(GtkDeviceConsole Terminal, Label Heading);
    private readonly Dictionary<string, ConsoleTile> consoleTiles = new(StringComparer.Ordinal);
    private Form? consoleGrid;

    private GtkDeviceConsole CreateDesignerTerminal(string id) => new(
        () => (string)RunLab("Prompt", id)!,
        command => ExecuteDesignerCommand(id, command),
        prefix => (string?)RunLab("CommandHelp", id, prefix),
        input => (string)RunLab("CompleteCommand", id, input)!);

    private void OpenConsoleGrid() => Edit(() =>
    {
        var ids = Devices.Where(device => GtkNetworkDeviceConsole.Supports((string?)device["Kind"]))
            .OrderBy(device => (string?)device["Name"], StringComparer.OrdinalIgnoreCase)
            .Select(device => (string)device["Id"]!).ToArray();
        if (ids.Length == 0)
        {
            MessageBox.Show(this, "No CLI-capable devices in this topology.");
            return;
        }

        if (consoleGrid != null && ids.SequenceEqual(consoleTiles.Keys))
        {
            if (consoleGrid.WindowState == WindowState.Minimized) consoleGrid.WindowState = WindowState.Normal;
            consoleGrid.BringToFront();
            return;
        }

        EnsureLab();
        consoleGrid?.Close();
        int columns = ids.Length <= 1 ? 1 : ids.Length <= 4 ? 2 : 3;
        var grid = new TableLayout { Spacing = new Size(8, 8), Padding = new Padding(8) };
        var scroll = new Scrollable
        {
            Content = grid, ExpandContentWidth = true, ExpandContentHeight = true, Border = BorderType.None
        };
        var window = new Form
        {
            Title = "Device Consoles",
            ClientSize = new Size(1050, 650),
            Content = scroll
        };
        consoleGrid = window;
        window.Closing += (_, _) =>
        {
            foreach (var tile in consoleTiles.Values)
            {
                tile.Terminal.StopScrolling();
                tile.Terminal.StopBootOutput();
            }
        };
        window.Closed += (_, _) =>
        {
            foreach (var (id, tile) in consoleTiles)
                consoleListeners.Remove((id, tile.Terminal));
            consoleTiles.Clear();
            consoleGrid = null;
        };

        foreach (var rowIds in ids.Chunk(columns))
        {
            var row = new TableRow { ScaleHeight = true };
            foreach (string id in rowIds)
            {
                var terminal = CreateDesignerTerminal(id);
                var heading = new Label();
                var tile = new ConsoleTile(terminal, heading);
                consoleTiles.Add(id, tile);
                consoleListeners.Add((id, terminal));
                RefreshConsoleTile(id, tile);
                var openDevice = new Button { Text = "Open Device" };
                openDevice.Click += (_, _) => OpenConsoles(id);
                var header = new TableLayout { Spacing = new Size(6, 0) };
                header.Rows.Add(new TableRow(new TableCell(heading, true), openDevice));
                var panel = new TableLayout
                {
                    Spacing = new Size(0, 4)
                };
                panel.Rows.Add(new TableRow(header));
                panel.Rows.Add(new TableRow(new TableCell(terminal, true)) { ScaleHeight = true });
                if (panel.ControlObject is Gtk.Widget widget) widget.SetSizeRequest(310, 215);
                row.Cells.Add(new TableCell(panel, true));
            }
            grid.Rows.Add(row);
        }

        GtkWindowControls.UseIndependentTitleBar(window, "console-grid");
        DeferDeviceWindowClose(window);
        window.Show();
    });

    private void RefreshConsoleTile(string id, ConsoleTile tile)
    {
        var device = designerDevices?.OfType<JsonObject>().FirstOrDefault(item => (string?)item["id"] == id);
        if (lab == null || device == null) return;
        string state = (string?)device["state"] ?? "";
        string name = (string?)device["name"] ?? id;
        string hostname = GtkNetworkDeviceConsole.ReadHostname(lab, id) ?? "";
        string identity = string.IsNullOrEmpty(hostname) || name == hostname ? name : $"{name} ({hostname})";
        string title = $"{identity} · {state}";
        if (tile.Heading.Text != title) tile.Heading.Text = title;
        GtkNetworkDeviceConsole.RefreshConsolePower(tile.Terminal, lab, id, state, (string?)device["kind"] ?? "");
    }
}
#endif
