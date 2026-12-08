#if !ETO_WPF
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json.Nodes;
using Eto.Drawing;
using Eto.Forms;

namespace ExamCreator_Eto.Forms;

internal sealed partial class NetworkTopologyDesigner
{
    private const BindingFlags RuntimeMethods = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
    private const string AnalyzerTitle = "Network Protocol Analyzer (event summaries)";
    internal (string Exam, string PracticeSet, string Question) AnalyzerExportId { get; init; } = ("", "", "");
    private bool? runtimeCaptureEnabled;
    private bool CaptureEnabled => simulationMode.SelectedIndex == 1;
    private object? RuntimeTopology => lab?.GetType().GetField("attempt", RuntimeMethods)?.GetValue(lab);
    private object? CallPortable(string method, params object[] args) =>
        lab?.GetType().GetMethod(method, RuntimeMethods)?.Invoke(lab, args);
    private object? CallRuntime(string type, string method, params object[] args) =>
        authoring.Assembly.GetType(authoring.Namespace + "." + type, throwOnError: true)!
            .GetMethod(method, RuntimeMethods)!.Invoke(null, args);

    private void ApplyCaptureMode()
    {
        if (!CaptureEnabled && toolWindows.TryGetValue(AnalyzerTitle, out var analyzer)) analyzer.Close();
        RefreshAnalyzerCapture();
        toolStatus.Text = CaptureEnabled ? "Simulation capture is enabled." : "Realtime mode. Capture is disabled.";
    }

    private void RefreshAnalyzerCapture()
    {
        bool enabled = CaptureEnabled && designerDevices?.Any(device =>
            (bool?)device?["power"] != true || (string?)device?["state"] == "On") == true;
        if (runtimeCaptureEnabled == enabled || RuntimeTopology is not { } topology) return;
        CallRuntime("TopologySimulationRuntime", "SetCaptureEnabled", topology, enabled);
        runtimeCaptureEnabled = enabled;
    }

    private void ShowRoutingAnalyzer() => Edit(() =>
    {
        if (!CaptureEnabled) return;
        if (Devices.Length > 0) EnsureLab();
        ShowTool(AnalyzerTitle, CreateAnalyzer, independent: true);
    });

    private Form CreateAnalyzer()
    {
        var window = new Form { Title = AnalyzerTitle, ClientSize = new Size(1140, 650), MinimumSize = new Size(780, 430) };
        var exam = AnalyzerField(65);
        var practice = AnalyzerField(180);
        var question = AnalyzerField(76);
        (exam.Text, practice.Text, question.Text) = AnalyzerExportId;
        var routeOrder = AnalyzerOptions("Oldest first", "Newest first");
        var spanOrder = AnalyzerOptions("Oldest first", "Newest first");
        var host = AnalyzerField(110, "Hostname");
        var routeFilter = AnalyzerOptions("All", "EIGRP", "OSPF (O)", "OSPFv3 (O3)", "BGP (B)", "RIP (V)", "RIPng (R6)", "IS-IS (I)", "REDISTRIBUTION (X)");
        routeOrder.Width = 115;
        routeFilter.Width = 160;
        var routeQuery = AnalyzerField(150, "Search routing events");
        var routing = new TextArea { ReadOnly = true, Wrap = false, Font = new Font(FontFamilies.Monospace, 10) };
        var sources = new List<(string Label, string Id, string Port)> { ("All interfaces", "*", "*") };
        sources.AddRange(Devices.SelectMany(device => DevicePorts(device)
            .Select(port => (DisplayDevice(device) + " / " + port, (string?)device["Cli"]?["Hostname"] ?? (string)device["Name"]!, port))));
        var source = AnalyzerOptions(sources.Select(item => item.Label).ToArray());
        var direction = AnalyzerOptions("Both", "RX", "TX");
        var family = AnalyzerOptions("All traffic", "IPv4", "IPv6");
        source.Width = 220;
        direction.Width = 70;
        family.Width = 95;
        spanOrder.Width = 115;
        var spanHost = AnalyzerField(120, "Hostname");
        var spanQuery = AnalyzerField(160, "Search capture");
        var span = new GridView { ShowHeader = true, Height = 125 };
        string[] headings = ["No.", "Probe", "Time", "Source IP", "Destination IP", "Observed link", "Protocol", "Info"];
        int[] widths = [60, 65, 105, 125, 125, 220, 85, 175];
        for (int i = 0; i < headings.Length; i++)
            span.Columns.Add(new GridColumn { HeaderText = headings[i], DataCell = new TextBoxCell(i), Width = widths[i],
                AutoSize = false, Resizable = true, Expand = i == headings.Length - 1 });
        var details = new TextArea { ReadOnly = true, Wrap = false, Height = 65,
            Font = new Font(FontFamilies.Monospace, 10) };
        span.SelectionChanged += (_, _) => details.Text = span.SelectedItem is string[] row
            ? string.Join(Environment.NewLine, headings.Zip(row, (label, value) => label + ": " + value))
            : "Select a simulated transmission to inspect its recorded fields.";
        bool paused = false;
        string[] frameFields = ["ObservationId", "ProbeId", "Time", "SourceIp", "DestinationIp", "SourceDevice",
            "SourcePort", "DestinationDevice", "DestinationPort", "Protocol", "Description"];
        string[][] spanRows = [];
        string routeHeader = "NETWORK EVENT SUMMARIES — simulated protocol state changes" + Environment.NewLine
            + "Timestamp              | Type | ACTIVE age | Event details" + Environment.NewLine;
        routing.Text = routeHeader;
        details.Text = "Select a simulated transmission to inspect its recorded fields.";
        void Refresh(bool force = false)
        {
            if (!CaptureEnabled || (paused && !force)) return;
            string routeText = routeHeader;
            string[][] rows = [];
            if (RuntimeTopology is { } topology)
            {
                string? events = (string?)CallRuntime("TopologyAnalyzerEvents", "Display", topology,
                    AnalyzerSelection(routeFilter), "", "", routeQuery.Text.Trim(), routeOrder.SelectedIndex == 1, host.Text.Trim());
                if (!string.IsNullOrWhiteSpace(events)) routeText = events;
                var selected = sources[Math.Max(0, source.SelectedIndex)];
                var frames = ((IEnumerable)CallRuntime("SimulatedSpanJournal", "Snapshot", topology, selected.Id,
                    selected.Port, AnalyzerSelection(direction), spanQuery.Text.Trim())!).Cast<object>();
                var records = frames.Select(frame =>
                {
                    var type = frame.GetType();
                    return frameFields.Select(field => (type.GetProperty(field, RuntimeMethods)?.GetValue(frame) ?? type.GetField(field, RuntimeMethods)?.GetValue(frame)) switch
                    {
                        DateTime time => time.ToString("HH:mm:ss.fff"),
                        { } value => value.ToString() ?? "",
                        _ => ""
                    }).ToArray();
                }).Where(record =>
                    (family.SelectedIndex == 0 ||
                     family.SelectedIndex == 1 && (record[3].Contains('.') || record[4].Contains('.')) ||
                     family.SelectedIndex == 2 && (record[3].Contains(':') || record[4].Contains(':'))) &&
                    (string.IsNullOrWhiteSpace(spanHost.Text) ||
                     record[5].Contains(spanHost.Text.Trim(), StringComparison.OrdinalIgnoreCase) ||
                     record[7].Contains(spanHost.Text.Trim(), StringComparison.OrdinalIgnoreCase)));
                if (spanOrder.SelectedIndex == 1) records = records.Reverse();
                rows = records.Select(record => new[] { record[0], record[1], record[2], record[3], record[4],
                    $"{record[5]} / {record[6]} → {record[7]} / {record[8]}", record[9], record[10] }).ToArray();
            }
            if (routing.Text != routeText) routing.Text = routeText;
            if (!rows.Select(row => string.Join('\t', row)).SequenceEqual(spanRows.Select(row => string.Join('\t', row))))
            {
                string? selectedId = (span.SelectedItem as string[])?[0];
                spanRows = rows;
                span.DataStore = rows;
                if (selectedId != null) span.SelectedRow = Array.FindIndex(rows, row => row[0] == selectedId);
            }
        }
        foreach (var option in new[] { routeOrder, routeFilter, source, direction, family, spanOrder })
            option.SelectedIndexChanged += (_, _) => Refresh(true);
        foreach (var filter in new[] { host, routeQuery, spanHost, spanQuery })
            filter.TextChanged += (_, _) => Refresh(true);

        string exportPrefix()
        {
            var numberedExam = System.Text.RegularExpressions.Regex.Match(exam.Text.Trim(), @"^(?:Exam\s*|E)?([0-9]+)$",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            string examId = numberedExam.Success ? "E" + numberedExam.Groups[1].Value : exam.Text;
            return string.Join("-", new[] { examId, practice.Text, "Q" + question.Text }
                .Select(part => new string(part.Where(character => char.IsLetterOrDigit(character) || character is '-' or '_').ToArray())));
        }
        void Export(string name, string content)
        {
            using var picker = new SaveFileDialog { Title = "Export " + name, FileName = $"{exportPrefix()}-{name}-{DateTime.Now:yyyyMMdd-HHmmss}.txt" };
            picker.Filters.Add(new FileFilter("Text files", ".txt"));
            if (picker.ShowDialog(window) == DialogResult.Ok) File.WriteAllText(picker.FileName, content);
        }
        void Clear(string journal)
        {
            if (RuntimeTopology is { } topology)
            {
                CallRuntime(journal, "Clear", topology);
                if (journal == "ProtocolEventJournal") CallRuntime("TopologyEigrpRouting", "ClearPacketEvents", topology);
            }
            Refresh(true);
        }
        var pause = new Button { Text = "Pause display" };
        pause.Click += (_, _) =>
        {
            paused = !paused;
            pause.Text = paused ? "Resume display" : "Pause display";
            if (!paused) Refresh();
        };
        var routes = AnalyzerPage();
        routes.Items.Add(AnalyzerRow(routeOrder, host, routeFilter, routeQuery, pause, Button("Refresh", () => Refresh(true))));
        routes.Items.Add(AnalyzerRow(Button("Export Routing Events…", () => Edit(() => Export("Routing", routing.Text))),
            Button("Clear Routing Events", () => Edit(() => Clear("ProtocolEventJournal")))));
        routes.Items.Add(new Label { Text = "Looking for ping/ICMP? Open SPAN Capture. Routing Events exports protocol state changes only.", Wrap = WrapMode.Word });
        routes.Items.Add(new StackLayoutItem(routing, true));
        var capture = AnalyzerPage();
        capture.Items.Add(AnalyzerRow(new Label { Text = "Monitor source:" }, source, new Label { Text = "Direction:" }, direction, family, spanOrder));
        capture.Items.Add(AnalyzerRow(spanHost, spanQuery,
            Button("Export Capture…", () => Edit(() => Export("SPAN", string.Join(Environment.NewLine,
                new[] { string.Join('\t', headings) }.Concat(spanRows.Select(row => string.Join('\t', row))))))),
            Button("Clear Capture", () => Edit(() => Clear("SimulatedSpanJournal")))));
        capture.Items.Add(new Label { Text = "Simulated switch, ping/ICMP, and traceroute observations.", Wrap = WrapMode.Word });
        capture.Items.Add(new StackLayoutItem(span, true));
        capture.Items.Add(new StackLayoutItem(details, true));
        var tabs = new TabControl { Pages = { new TabPage { Text = "Routing Events", Content = routes },
            new TabPage { Text = "SPAN Capture", Content = capture } } };
        var layout = AnalyzerPage();
        var exportFields = AnalyzerRow(new Label { Text = "Export ID   Exam:" }, exam, new Label { Text = "Practice set:" }, practice,
            new Label { Text = "Question:" }, question);
        var exportHeader = AnalyzerRow(exportFields);
        exportHeader.Items.Add(new StackLayoutItem(new Label
        {
            Text = "Example: E1-Exam-A-Test-Q19. Used in both export tabs.", Wrap = WrapMode.Word
        }, true));
        layout.Items.Add(exportHeader);
        layout.Items.Add(new StackLayoutItem(tabs, true));
        window.Content = layout;
        var refresh = new UITimer { Interval = .75 };
        bool hidePending = false;
        refresh.Elapsed += (_, _) =>
        {
            if (hidePending || !window.Visible) return;
            try { Refresh(); }
            catch (Exception error)
            {
                refresh.Stop();
                GtkExceptionPopup.Report(window, "Routing Analyzer refresh failed", error);
                details.Text = error.GetBaseException().Message;
            }
        };
        void ResumeRefresh()
        {
            if (!window.Visible || hidePending || refresh.IsDisposed) return;
            Edit(() => Refresh(true));
            refresh.Start();
        }
        if (window.ControlObject is Gtk.Widget nativeWindow)
            nativeWindow.Shown += (_, _) => ResumeRefresh();
        window.Closing += (_, e) =>
        {
            if (!refresh.IsDisposed) refresh.Stop();
            if (designerClosing) return;
            // Reuse the native controls when the user dismisses this modeless tool.
            e.Cancel = true;
            if (hidePending) return;
            hidePending = true;
            Application.Instance.AsyncInvoke(() =>
            {
                hidePending = false;
                if (!window.IsDisposed && !designerClosing) window.Visible = false;
            });
        };
        window.Closed += (_, _) => refresh.Dispose();
        return window;
    }

    private static StackLayout AnalyzerPage() => new()
    {
        Padding = 8, Spacing = 6, HorizontalContentAlignment = HorizontalAlignment.Stretch
    };

    private static StackLayout AnalyzerRow(params Control[] controls)
    {
        var row = new StackLayout { Orientation = Orientation.Horizontal, Spacing = 6, VerticalContentAlignment = VerticalAlignment.Center };
        foreach (var control in controls) row.Items.Add(control);
        return row;
    }

    private static TextBox AnalyzerField(int width, string placeholder = "")
    {
        var field = new TextBox { Width = width, PlaceholderText = placeholder };
        if (field.ControlObject is Gtk.Entry entry) entry.WidthChars = 1;
        return field;
    }

    private static DropDown AnalyzerOptions(params string[] options) => new() { DataStore = options, SelectedIndex = 0 };
    private static string AnalyzerSelection(DropDown choice) => (string?)choice.SelectedValue ?? "";
}
#endif
