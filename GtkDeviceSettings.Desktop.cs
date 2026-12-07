#if !ETO_WPF
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Eto.Drawing;
using Eto.Forms;

namespace ExamCreator_Eto.Forms;

internal sealed partial class GtkDeviceSettings
{
    private const BindingFlags HostMembers = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
    private System.Action? closeDesktopTool;
    private string hostKind = "";

    private (object Lab, object Topology, object Device) HostContext()
    {
        var lab = getLab?.Invoke() ?? throw new InvalidOperationException("This device's simulation is unavailable.");
        var topology = lab.GetType().GetField("attempt", HostMembers)!.GetValue(lab)!;
        var device = CallHost(lab, "Device", id)!;
        return (lab, topology, device);
    }

    private static Type HostType(object device, string name) => device.GetType().Assembly.GetType(device.GetType().Namespace + "." + name, true)!;
    private static object? CallHost(object target, string name, params object?[] args) =>
        target.GetType().GetMethod(name, HostMembers)!.Invoke(target, args);
    private static object? HostStatic(object device, string type, string method, params object?[] args) =>
        HostType(device, type).GetMethod(method, HostMembers)!.Invoke(null, args);
    private static object? Member(object target, string name) =>
        target.GetType().GetProperty(name, HostMembers)?.GetValue(target) ?? target.GetType().GetField(name, HostMembers)?.GetValue(target);

    private void SetDeviceTitle(JsonObject snapshot, string kind, bool hostWindow)
    {
        string name = Value(snapshot, "Name");
        if (hostWindow && (bool?)snapshot["UseDisplayName"] != true)
        {
            string cli = Value(snapshot["Cli"], "Hostname");
            if (!string.IsNullOrWhiteSpace(cli)) name = cli;
        }
        string type = kind switch
        {
            "DHCPServer" => "Windows DHCP Server",
            "WebServer" => "Web Server",
            "MailServer" => "Mail Server",
            "Printer" => "Printer",
            _ => "End Device"
        };
        Title = name + " — " + (hostWindow ? type : "Device Configuration");
    }

    private void CreateHostConfig(JsonObject snapshot, string kind)
    {
        hostKind = kind;
        hostName = Text(Value(snapshot["Cli"], "Hostname", Value(snapshot, "Name")));
        if (string.IsNullOrWhiteSpace(hostName.Text)) hostName.Text = Value(snapshot, "Name");
        addressTabs = new TabControl();
        var config = new DynamicLayout { Padding = 12, Spacing = new Size(6, 8) };
        config.AddRow(new Label { Text = "Hostname" });
        config.AddRow(hostName, Button("Save Hostname", () => RunHostAction(() =>
        {
            var (_, topology, device) = HostContext();
            string? error = (string?)HostStatic(device, "TopologyHostShell", "Rename", topology, device, hostName.Text.Trim());
            if (error != null) { status.Text = error; return; }
            HostChanged();
            status.Text = "Hostname saved.";
        })));
        addressHost = new Panel { Content = addressTabs };
        config.Add(addressHost, yscale: true);
        configPage = new TabPage { Text = "Config", Content = config };
        tabs.Pages.Add(configPage);
    }

    private void HostChanged()
    {
        var snapshot = Settings();
        SetDeviceTitle(snapshot, hostKind, true);
        string name = Value(snapshot["Cli"], "Hostname", Value(snapshot, "Name"));
        if (hostName != null && !hostName.HasFocus) hostName.Text = name;
        changed();
    }

    private void RunHostAction(System.Action action)
    {
        try { action(); }
        catch (Exception error) { if (!IsDisposed) status.Text = error.GetBaseException().Message; }
    }

    private void AddHostDesktop(string kind)
    {
        var toolHost = new Panel();
        var toolTitle = new Label { Text = "Desktop", Font = SystemFonts.Bold(13) };
        var shortcuts = new StackLayout { Spacing = 5, Padding = 8, HorizontalContentAlignment = HorizontalAlignment.Stretch };
        var tools = new Dictionary<string, (Control View, System.Action? Close)>();
        string? activeTool = null;
        var closeTool = new Button { Text = "Close tool", Enabled = false };
        void ShowTool(string title, Func<Control> create)
        {
            Application.Instance.AsyncInvoke(() =>
            {
                if (IsDisposed || lifetime.IsCancellationRequested) return;
                RunHostAction(() =>
                {
                    if (!tools.TryGetValue(title, out var open))
                    {
                        closeDesktopTool = null;
                        open = (create(), closeDesktopTool);
                        tools.Add(title, open);
                    }
                    if (!ReferenceEquals(toolHost.Content, open.View)) toolHost.Content = open.View;
                    activeTool = title;
                    toolTitle.Text = title;
                    closeTool.Enabled = true;
                });
            });
        }
        closeTool.Click += (_, _) => Application.Instance.AsyncInvoke(() =>
        {
            if (IsDisposed || lifetime.IsCancellationRequested) return;
            if (activeTool != null && tools.Remove(activeTool, out var open)) open.Close?.Invoke();
            activeTool = null;
            toolHost.Content = null;
            closeTool.Enabled = false;
            toolTitle.Text = "Desktop";
        });
        var launchers = new List<Button>
        {
            Button("IP Configuration", () => tabs.SelectedIndex = tabs.Pages.IndexOf(configPage!)),
            Button(kind == "DNSServer" ? "Linux Terminal" : "Command Prompt",
                () => ShowTool(kind == "DNSServer" ? "Linux Terminal" : "Command Prompt", () => HostTerminal(false)))
        };
        if (kind == "Laptop") launchers.Add(Button("Wi-Fi", () => ShowTool("Wi-Fi", WifiPage)));
        if (kind != "DNSServer") launchers.Add(Button("Bash Terminal", () => ShowTool("Bash Terminal", () => HostTerminal(true))));
        if (IsPc(kind))
        {
            launchers.Add(Button("Web Browser", () => ShowTool("Web Browser", BrowserPage)));
            launchers.Add(Button("Packet Sniffer", () => ShowTool("Packet Sniffer", CapturePage)));
            launchers.Add(Button("Email", () => ShowTool("Email", () => MailClientPage(Settings()))));
            launchers.Add(Button("Printers", () => RunHostAction(ShowPrinters)));
        }
        launchers.Add(Button("SSH / Telnet", () => ShowTool("SSH / Telnet", RemotePage)));
        var (_, _, device) = HostContext();
        if ((bool)HostStatic(device, "TopologyPcTraffic", "Supported", device)!)
            launchers.Add(Button("Traffic Generator", () => ShowTool("Traffic Generator", TrafficPage)));
        foreach (var button in launchers) shortcuts.Items.Add(button);
        var navigation = new Scrollable { Width = 165, Content = shortcuts, ExpandContentWidth = true, Border = BorderType.None };
        var toolbar = new StackLayout
        {
            Orientation = Orientation.Horizontal, Spacing = 5, VerticalContentAlignment = VerticalAlignment.Center,
            Items = { new StackLayoutItem(toolTitle, true), closeTool }
        };
        var workspace = new StackLayout
        {
            Padding = 8, Spacing = 8, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Items = { toolbar, new StackLayoutItem(toolHost, true) }
        };
        var layout = new StackLayout { Orientation = Orientation.Horizontal, VerticalContentAlignment = VerticalAlignment.Stretch,
            Items = { navigation, new StackLayoutItem(workspace, true) } };
        var desktop = new TabPage { Text = "Desktop", Content = layout };
        tabs.Pages.Add(desktop);
        tabs.SelectedIndex = tabs.Pages.Count - 1;
        Closing += (_, _) =>
        {
            foreach (var open in tools.Values) RunHostAction(() => open.Close?.Invoke());
            tools.Clear();
        };
    }

    private Control HostTerminal(bool bash)
    {
        var (_, topology, device) = HostContext();
        var shellType = HostType(device, "TopologyHostShell");
        var shell = Activator.CreateInstance(shellType, HostMembers, null, [topology, device, bash], null)!;
        var output = HostOutput();
        var stop = new Button { Text = "Stop", Enabled = false };
        var history = new List<string>();
        int historyIndex = 0;
        CancellationTokenSource? command = null;
        bool closed = false;
        bool rendering = false;
        string draft = "";
        string Prompt() => (string?)Member(shell, "Prompt") ?? "";
        string prefix = Prompt();
        output.Text = prefix;
        output.ReadOnly = false;
        var terminalView = output.ControlObject as Gtk.TextView;
        [GLib.ConnectBefore]
        void OnKeypad(object sender, Gtk.WidgetEventArgs e)
        {
            if (command != null || closed) return;
            char digit = GtkDeviceConsole.KeypadDigit(e);
            if (digit == '\0') return;

            e.RetVal = true;
            var selection = output.Selection;
            int start = Math.Clamp(selection.Start - prefix.Length, 0, draft.Length);
            int end = Math.Clamp(selection.End - prefix.Length, start, draft.Length);
            if (selection.End < prefix.Length) start = end = draft.Length;
            draft = draft[..start] + digit + draft[end..];
            RenderDraft(start + 1);
        }

        if (terminalView != null)
        {
            GtkDeviceConsole.StyleCaret(terminalView);
            terminalView.CursorVisible = true;
            terminalView.WidgetEvent += OnKeypad;
        }

        void RenderDraft(int? caret = null)
        {
            rendering = true;
            try
            {
                GtkDeviceConsole.UpdateTerminalText(output, prefix + draft, prefix.Length + (caret ?? draft.Length));
            }
            finally { rendering = false; }
            GtkDeviceConsole.ScrollToCaret(terminalView);
        }

        output.TextChanged += (_, _) =>
        {
            if (command != null || closed || rendering) return;
            string text = output.Text;
            if (text.StartsWith(prefix, StringComparison.Ordinal))
            {
                string edited = text[prefix.Length..];
                draft = edited.Replace("\r", "").Replace('\n', ' ');
                if (edited == draft) return;
            }
            // GTK is still processing the buffer edit within TextChanged.
            Application.Instance.AsyncInvoke(() =>
            {
                if (!closed && !output.IsDisposed && command == null && output.Text == text) RenderDraft();
            });
        };

        async Task RunCommand()
        {
            if (command != null || string.IsNullOrWhiteSpace(draft)) return;
            string line = draft.Trim();
            draft = "";
            history.Add(line);
            historyIndex = history.Count;
            using var active = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            command = active;
            output.ReadOnly = true;
            if (terminalView != null) terminalView.CursorVisible = false;
            stop.Enabled = true;
            string submitted = prefix + line + Environment.NewLine;
            GtkDeviceConsole.UpdateTerminalText(output, submitted, submitted.Length);
            GtkDeviceConsole.ScrollToCaret(terminalView);
            try
            {
                void Write(string part) => Application.Instance.Invoke(() =>
                {
                    if (!closed && !active.IsCancellationRequested && !output.IsDisposed) Append(output, part);
                });
                var task = (Task)CallHost(shell, "ExecuteAsync", line, active.Token, (System.Action<string>)Write)!;
                await task;
                if (closed || IsDisposed) return;
                var result = Member(task, "Result")!;
                if ((bool?)Member(result, "Clear") == true) output.Text = "";
                if (Member(result, "Output") is string text && text.Length > 0) Append(output, text.TrimEnd() + Environment.NewLine);
                if ((bool?)Member(result, "Changed") == true) HostChanged();
                if (Member(result, "Ping") is { } ping)
                    await (Task)CallHost(shell, "RunPingAsync", ping, (System.Action<string>)(part => Write(part + Environment.NewLine)), active.Token)!;
                if (!closed && !IsDisposed && Member(result, "RemoteCommand") is string)
                    Append(output, "Open SSH / Telnet from Desktop to connect." + Environment.NewLine);
            }
            catch (OperationCanceledException) { if (!closed && !IsDisposed) Append(output, "^C" + Environment.NewLine); }
            catch (Exception error) { if (!closed && !IsDisposed) Append(output, error.GetBaseException().Message + Environment.NewLine); }
            finally
            {
                if (!closed && !IsDisposed)
                {
                    prefix = output.Text + Prompt();
                    RenderDraft();
                    output.ReadOnly = false;
                    if (terminalView != null) terminalView.CursorVisible = true;
                    stop.Enabled = false;
                    if (output.Visible) output.Focus();
                }
                command = null;
            }
        }

        closeDesktopTool = () =>
        {
            closed = true;
            if (terminalView != null && !output.IsDisposed) terminalView.WidgetEvent -= OnKeypad;
            command?.Cancel();
        };
        stop.Click += (_, _) => command?.Cancel();
        output.KeyDown += async (_, e) =>
        {
            if (e.Key == Keys.C && e.Modifiers == Keys.Control && command != null && string.IsNullOrEmpty(output.SelectedText))
            {
                e.Handled = true;
                command.Cancel();
            }
            else if (e.Key == Keys.Enter)
            {
                e.Handled = true;
                await RunCommand();
            }
            else if (command == null && e.Key is Keys.Up or Keys.Down)
            {
                e.Handled = true;
                historyIndex = Math.Clamp(historyIndex + (e.Key == Keys.Up ? -1 : 1), 0, history.Count);
                draft = historyIndex < history.Count ? history[historyIndex] : "";
                RenderDraft();
            }
            else if (command == null && output.CaretIndex < prefix.Length &&
                     (e.KeyChar is { } character && !char.IsControl(character) || e.Key == Keys.V && e.Modifiers == Keys.Control))
            {
                output.CaretIndex = output.Text.Length;
            }
        };
        var controls = new StackLayout { Orientation = Orientation.Horizontal, Items = { stop } };
        var layout = new StackLayout
        {
            Spacing = 6, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Items = { new StackLayoutItem(output, true), controls }
        };
        layout.Shown += (_, _) => { output.Focus(); output.CaretIndex = output.Text.Length; };
        return layout;
    }

    private static TextArea HostOutput() => new() { ReadOnly = true, Wrap = false,
        Font = new Font(FontFamilies.Monospace, 11), BackgroundColor = Color.FromArgb(19, 25, 32),
        TextColor = Color.FromArgb(178, 232, 189) };

    private static void Append(TextArea output, string text)
    {
        output.Append(text);
        output.CaretIndex = output.Text.Length;
    }

    private Control CapturePage()
    {
        var (_, topology, device) = HostContext();
        var output = HostOutput();
        var start = new Button { Text = "Start Capture" };
        var stop = new Button { Text = "Stop Capture", Enabled = false };
        var timer = new UITimer { Interval = .4 };
        long last = 0;
        void Enable(bool enabled) => HostStatic(device, "SimulatedSpanJournal", "SetPcCapture", topology, id, enabled);
        void Stop()
        {
            timer.Stop();
            Enable(false);
            start.Enabled = true;
            stop.Enabled = false;
        }
        timer.Elapsed += (_, _) => RunHostAction(() =>
        {
            var frames = (IEnumerable)HostStatic(device, "SimulatedSpanJournal", "ReceiveSince", topology, id, last)!;
            foreach (object frame in frames)
            {
                last = Math.Max(last, (long)Member(frame, "ObservationId")!);
                Append(output, $"{Member(frame, "Time")}  {Member(frame, "Protocol")}  {Member(frame, "SourceIp")} → {Member(frame, "DestinationIp")}  {Member(frame, "Description")}" + Environment.NewLine);
            }
        });
        start.Click += (_, _) => RunHostAction(() =>
        {
            last = (long)HostStatic(device, "SimulatedSpanJournal", "LatestId", topology)!;
            Enable(true);
            start.Enabled = false;
            stop.Enabled = true;
            timer.Start();
        });
        stop.Click += (_, _) => RunHostAction(Stop);
        closeDesktopTool = () => { Stop(); timer.Dispose(); };
        var layout = new DynamicLayout { Spacing = new Size(6, 6) };
        layout.AddRow(start, stop, Button("Clear", () => output.Text = ""), Button("Save Output…", () => SaveHostText(output.Text)), null);
        layout.Add(output, yscale: true);
        return layout;
    }

    private void SaveHostText(string text)
    {
        using var file = new SaveFileDialog { FileName = "device-output.txt" };
        file.Filters.Add(new FileFilter("Text files", ".txt"));
        if (file.ShowDialog(this) == DialogResult.Ok) File.WriteAllText(file.FileName, text);
    }

    private static System.Action<T> TrafficReporter<T>(System.Action<object> report) => probe => report(probe!);

    private Control TrafficPage()
    {
        var destination = Text();
        var count = Text("5");
        var interval = Text("1000");
        var output = HostOutput();
        var start = new Button { Text = "Start" };
        var stop = new Button { Text = "Stop", Enabled = false };
        CancellationTokenSource? request = null;
        bool closed = false;
        start.Click += async (_, _) =>
        {
            if (request != null) return;
            using var current = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            request = current;
            try
            {
                var (_, topology, device) = HostContext();
                var options = new object?[] { destination.Text, count.Text, interval.Text, null };
                string? error = (string?)HostStatic(device, "TopologyPcTraffic", "Parse", options);
                if (!string.IsNullOrEmpty(error) || options[3] == null) { status.Text = error ?? "Invalid traffic settings."; return; }
                start.Enabled = false;
                stop.Enabled = true;
                var traffic = options[3]!;
                var method = traffic.GetType().GetMethod("RunAsync", HostMembers)!;
                var probeType = method.GetParameters()[2].ParameterType.GetGenericArguments()[0];
                var reporter = GetType().GetMethod(nameof(TrafficReporter), HostMembers)!.MakeGenericMethod(probeType).Invoke(null,
                    [(System.Action<object>)(probe => Application.Instance.AsyncInvoke(() =>
                    {
                        if (!closed && !output.IsDisposed) Append(output, $"Probe {Member(probe, "Sequence")}: " +
                            ((bool?)Member(probe, "Replied") == true ? "reply" : "no reply") + Environment.NewLine);
                    }))]);
                await (Task)method.Invoke(traffic, [topology, device, reporter, current.Token])!;
            }
            catch (OperationCanceledException) { }
            catch (Exception error) { if (!closed && !IsDisposed) status.Text = error.GetBaseException().Message; }
            finally
            {
                request = null;
                if (!closed && !IsDisposed) { start.Enabled = true; stop.Enabled = false; }
            }
        };
        stop.Click += (_, _) => request?.Cancel();
        closeDesktopTool = () => { closed = true; request?.Cancel(); };
        var layout = new DynamicLayout { Spacing = new Size(5, 6) };
        layout.AddRow(new Label { Text = "Destination IP" }, destination);
        layout.AddRow(new Label { Text = "Count" }, count);
        layout.AddRow(new Label { Text = "Interval (ms)" }, interval);
        layout.AddRow(start, stop, null);
        layout.Add(output, yscale: true);
        return layout;
    }

    private Control RemotePage()
    {
        var protocol = Select(["SSH", "Telnet"]);
        var address = Text();
        var username = Text();
        var password = new PasswordBox();
        var output = HostOutput();
        var command = new TextBox { Enabled = false };
        var send = new Button { Text = "Send", Enabled = false };
        var disconnect = new Button { Text = "Disconnect", Enabled = false };
        var connect = new Button { Text = "Connect" };
        object? context = null;
        object? session = null;
        void Disconnect()
        {
            if (context is IDisposable disposable) disposable.Dispose();
            else if (session is IDisposable remote) remote.Dispose();
            context = session = null;
            connect.Enabled = true;
            disconnect.Enabled = command.Enabled = send.Enabled = false;
        }
        connect.Click += (_, _) => RunHostAction(() =>
        {
            var (_, topology, source) = HostContext();
            var selected = Selected(protocol).ToLowerInvariant();
            var args = new object?[] { topology, source, address.Text.Trim(), selected, username.Text,
                password.Text, null, null, true, selected == "ssh" ? 22 : 23 };
            password.Text = "";
            bool ok = (bool)HostStatic(source, "TopologyRemoteAccess", "TryOpen", args)!;
            if (!ok) { Append(output, (string?)args[7] + Environment.NewLine); return; }
            session = args[6]!;
            try
            {
                context = Activator.CreateInstance(HostType(source, "TopologyTerminalContext"), HostMembers, null,
                    [Member(session, "Target"), topology, changed, session], null);
            }
            catch { Disconnect(); throw; }
            Append(output, "Connected to " + address.Text + Environment.NewLine);
            connect.Enabled = false;
            disconnect.Enabled = command.Enabled = send.Enabled = true;
            command.Focus();
        });
        void Send() => RunHostAction(() =>
        {
            if (context == null || session == null) return;
            var state = new object?[] { null };
            if (!(bool)CallHost(session, "IsConnected", state)!)
            {
                Append(output, (string?)state[0] + Environment.NewLine);
                Disconnect();
                return;
            }
            string line = command.Text.Trim();
            command.Text = "";
            if (line.Equals("exit", StringComparison.OrdinalIgnoreCase) && Member(context, "Engine") is { } root &&
                ((string?)Member(root, "Prompt") ?? "").IndexOf('(') < 0)
            {
                Disconnect();
                Append(output, "Disconnected." + Environment.NewLine);
                return;
            }
            var engine = Member(context, "Engine")!;
            CallHost(session, "Touch");
            string response = (string?)CallHost(engine, "Execute", line) ?? "";
            Append(output, (string?)Member(engine, "Prompt") + " " + line + Environment.NewLine + response.TrimEnd() + Environment.NewLine);
            if (changedDevice != null && Member(session, "Target") is { } target && Member(target, "Id") is string targetId)
                changedDevice(targetId);
            else changed();
        });
        send.Click += (_, _) => Send();
        command.KeyDown += (_, e) => { if (e.Key == Keys.Enter) Send(); };
        disconnect.Click += (_, _) => RunHostAction(Disconnect);
        closeDesktopTool = Disconnect;
        var layout = new DynamicLayout { Spacing = new Size(6, 6) };
        layout.AddRow(new Label { Text = "Protocol" }, protocol, new Label { Text = "Destination" }, address);
        layout.AddRow(new Label { Text = "Username" }, username, new Label { Text = "Password" }, password);
        layout.AddRow(connect, disconnect, null);
        layout.Add(output, yscale: true);
        layout.AddRow(command, send);
        return layout;
    }

    private void AddHostSyslog()
    {
        var output = HostOutput();
        void Refresh() => RunHostAction(() =>
        {
            var (_, topology, device) = HostContext();
            var entries = HostStatic(device, "TopologySyslog", "Entries", topology, device, "", -1, null);
            output.Text = (string?)HostStatic(device, "TopologySyslog", "Csv", entries) ?? "";
        });
        var layout = new DynamicLayout { Padding = 8, Spacing = new Size(6, 6) };
        layout.AddRow(Button("Refresh", Refresh), Button("Save Output…", () => RunHostAction(() => SaveHostText(output.Text))), null);
        layout.Add(output, yscale: true);
        tabs.Pages.Add(new TabPage { Text = "Syslog", Content = layout });
        tabs.SelectedIndex = tabs.Pages.Count - 1;
        Refresh();
    }
}
#endif
