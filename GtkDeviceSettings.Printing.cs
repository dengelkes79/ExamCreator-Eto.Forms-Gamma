#if !ETO_WPF
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using Eto.Drawing;
using Eto.Forms;

namespace ExamCreator_Eto.Forms;

internal sealed partial class GtkDeviceSettings
{
    private static readonly ConditionalWeakTable<object, List<string>> InstalledPrinters = new();
    private Form? printersWindow;

    private void ShowPrinters()
    {
        if (printersWindow is { } existing)
        {
            if (existing.WindowState == WindowState.Minimized) existing.WindowState = WindowState.Normal;
            existing.BringToFront();
            return;
        }
        var (_, topology, source) = HostContext();
        var installed = InstalledPrinters.GetOrCreateValue(source);
        var window = new Form
        {
            Title = Title.Split(" — ", StringSplitOptions.None)[0] + " — Printers",
            Owner = this, ClientSize = new Size(580, 430), MinimumSize = new Size(485, 340)
        };
        var address = Text();
        var message = new Label { Text = "No printers installed.", Wrap = WrapMode.Word };
        var printers = new GridView { ShowHeader = true };
        printers.Columns.Add(new GridColumn { HeaderText = "Printer", Expand = true, DataCell = new TextBoxCell(0) });
        printers.Columns.Add(new GridColumn { HeaderText = "IPv4 address", Width = 150, DataCell = new TextBoxCell(1) });
        var print = new Button { Text = "Print Test Page" };
        var remove = new Button { Text = "Remove Printer" };
        string ResolvePrinter(string ip)
        {
            if (Member(topology, "Devices") is not IEnumerable devices) return "Network printer";
            foreach (object device in devices)
            {
                if (Member(device, "Kind") as string != "Printer" || Member(device, "Cli") is not { } cli ||
                    Member(cli, "Running") is not IDictionary ports) continue;
                if (ports.Values.Cast<object>().Any(port => string.Equals(Member(port, "Address") as string, ip, StringComparison.Ordinal)))
                    return Member(device, "DisplayHostname") as string ?? "Network printer";
            }
            return "Network printer";
        }
        void Refresh(string? selected = null)
        {
            printers.DataStore = installed.Select(ip => new[] { ResolvePrinter(ip), ip }).ToArray();
            printers.SelectedRow = installed.Count == 0 ? -1 : Math.Max(0, installed.IndexOf(selected ?? ""));
            print.Enabled = remove.Enabled = printers.SelectedRow >= 0;
        }

        printers.SelectionChanged += (_, _) =>
        {
            print.Enabled = remove.Enabled = printers.SelectedRow >= 0;
            message.Text = "";
        };
        print.Click += (_, _) =>
        {
            if (printers.SelectedItem is not string[] row) return;
            try
            {
                var args = new object?[] { topology, source, row[1], null };
                object? page = HostStatic(source, "TopologyPrinter", "PrintTestPage", args);
                message.Text = page == null ? (string?)args[3] ?? "Printing did not complete."
                    : $"Job {Member(page, "Number")} completed on {Member(page, "Printer")}.";
            }
            catch (Exception error) { message.Text = error.GetBaseException().Message; }
        };
        remove.Click += (_, _) =>
        {
            if (printers.SelectedItem is not string[] row) return;
            installed.Remove(row[1]);
            Refresh();
            message.Text = $"Printer {row[1]} removed from this PC.";
        };
        void Add()
        {
            string ip = address.Text.Trim();
            if (ip.Count(character => character == '.') != 3 || !IPAddress.TryParse(ip, out var value) ||
                value.AddressFamily != AddressFamily.InterNetwork ||
                value.Equals(IPAddress.Any) || value.GetAddressBytes()[0] >= 224)
            {
                message.Text = "Enter a unicast IPv4 address.";
                return;
            }
            ip = value.ToString();
            bool present = installed.Contains(ip);
            if (!present) installed.Add(ip);
            Refresh(ip);
            address.Text = "";
            message.Text = present ? $"Printer {ip} is already installed." : $"Printer {ip} added.";
        }
        address.KeyDown += (_, e) => { if (e.Key == Keys.Enter) Add(); };
        var layout = new DynamicLayout { Padding = 14, Spacing = new Size(8, 8) };
        layout.AddRow(new Label { Text = "Printers", Font = SystemFonts.Bold(18) });
        layout.AddRow(new Label { Text = "Add a printer by IPv4 address" });
        layout.AddRow(address, Button("Add Printer", Add));
        layout.Add(printers, yscale: true);
        layout.AddRow(print, remove, null);
        layout.AddRow(message);
        window.Content = layout;
        Refresh();
        if (installed.Count == 0) message.Text = "No printers installed.";
        printersWindow = window;
        window.Closed += (_, _) => printersWindow = null;
        window.Show();
    }

    private void AddPrinterTabs()
    {
        var queue = new ListBox();
        var pages = new ListBox { Width = 154 };
        var preview = new Label { Text = "Printed pages appear here.", Font = SystemFonts.Default(13), Wrap = WrapMode.Word };
        var sheet = new Panel { BackgroundColor = Colors.White, Padding = 20, Content = preview };
        var tray = new StackLayout
        {
            Padding = 10, Orientation = Orientation.Horizontal, Spacing = 10, VerticalContentAlignment = VerticalAlignment.Stretch,
            Items = { pages, new StackLayoutItem(new Scrollable { Content = sheet, ExpandContentWidth = true }, true) }
        };
        tabs.Pages.Add(new TabPage { Text = "Print Queue", Content = queue });
        tabs.Pages.Add(new TabPage { Text = "Output Tray", Content = tray });
        object[] output = [];
        void Preview()
        {
            int selected = pages.SelectedIndex;
            if ((uint)selected >= output.Length) { preview.Text = "Printed pages appear here."; return; }
            var page = output[selected];
            preview.Text = $"Printer Test Page\n\nPrinter   {Member(page, "Printer")}\nAddress   {Member(page, "Address")}\n" +
                $"Source PC   {Member(page, "Source")}\nJob   {Member(page, "Number")}\nPrinted   {Member(page, "PrintedAt"):g}";
        }
        pages.SelectedIndexChanged += (_, _) => Preview();
        void Refresh()
        {
            var (_, topology, device) = HostContext();
            var next = ((IEnumerable)HostStatic(device, "TopologyPrinter", "Output", topology, device)!).Cast<object>().ToArray();
            if (output.Length == next.Length &&
                (next.Length == 0 || Equals(Member(output[^1], "Number"), Member(next[^1], "Number")))) return;
            output = next;
            queue.DataStore = output.Select(page => $"Job {Member(page, "Number")}  ·  {Member(page, "Source")}  ·  Completed").ToArray();
            pages.DataStore = output.Select(page => $"Test page {Member(page, "Number")}").ToArray();
            pages.SelectedIndex = output.Length - 1;
            Preview();
        }
        var timer = new UITimer { Interval = .5 };
        timer.Elapsed += (_, _) => RunHostAction(Refresh);
        Shown += (_, _) => { RunHostAction(Refresh); timer.Start(); };
        Closing += (_, _) => { if (!timer.IsDisposed) timer.Stop(); };
        Closed += (_, _) => { if (!timer.IsDisposed) timer.Dispose(); };
    }
}
#endif
