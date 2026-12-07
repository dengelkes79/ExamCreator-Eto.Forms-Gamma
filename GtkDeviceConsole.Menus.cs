#if !ETO_WPF
using System;
using System.Collections.Generic;
using System.IO;
using Eto.Drawing;
using Eto.Forms;

namespace ExamCreator_Eto.Forms;

internal sealed partial class GtkDeviceConsole
{
    private bool terminalMenus;
    private bool clipboardReadPending;
    private Form? pastePreview;
    private readonly Queue<string> pendingPaste = new();
    private readonly UITimer pasteTimer = new() { Interval = .04 };
    private StreamWriter? log;
    private bool logPaused;

    internal void AddWindowMenus(Form window, Func<Form[]> peers, Action showDevice)
    {
        terminalMenus = true;
        var menus = new MenuBar();
        SubMenuItem Group(string label)
        {
            var menu = new SubMenuItem { Text = label };
            menus.Items.Add(menu);
            return menu;
        }
        ButtonMenuItem Item(SubMenuItem parent, string label, Action action)
        {
            var item = new ButtonMenuItem { Text = label };
            item.Click += (_, _) => RunConsoleAction(action);
            parent.Items.Add(item);
            return item;
        }

        string title = window.Title;
        void UpdateLogTitle() => window.Title = title + (log == null ? "" : logPaused ? " [PAUSED]" : " [REC]");
        var file = Group("&File");
        Item(file, "&Export Transcript…", () =>
        {
            if (ChooseLogPath(window, "Export console transcript", "Transcript_" + LogName) is { } path)
                File.WriteAllText(path, transcript + prompt + " ");
        });
        file.Items.Add(new SeparatorMenuItem());
        var start = Item(file, "&Log…", () =>
        {
            if (ChooseLogPath(window, "Start console logging", LogName) is not { } path) return;
            try
            {
                log = new StreamWriter(path) { AutoFlush = true };
                log.WriteLine("CertExam Studio simulated console transcript");
                log.WriteLine("Device: " + title);
                log.WriteLine("Logging started: " + DateTimeOffset.Now.ToString("O"));
                log.WriteLine("---");
                UpdateLogTitle();
            }
            catch
            {
                StopLogging();
                throw;
            }
        });
        var pause = Item(file, "Pause Logging", () =>
        {
            logPaused = !logPaused;
            UpdateLogTitle();
        });
        var stop = Item(file, "Stop Logging", () =>
        {
            StopLogging();
            UpdateLogTitle();
        });
        file.Opening += (_, _) =>
        {
            start.Enabled = log == null;
            pause.Enabled = stop.Enabled = log != null;
            pause.Text = logPaused ? "Resume Logging" : "Pause Logging";
        };
        file.Items.Add(new SeparatorMenuItem());
        Item(file, "&Close", window.Close);

        var edit = Group("&Edit");
        Item(edit, "&Copy", CopySelection);
        Item(edit, "&Paste…", PreviewClipboard);
        Item(edit, "Select All", terminal.SelectAll);
        Item(edit, "Cancel Selection", () => terminal.CaretIndex = terminal.Text.Length);
        var clear = Item(edit, "Clear Screen", () => ClearScreen(preserveInput: true));
        edit.Opening += (_, _) => clear.Enabled = pendingPaste.Count == 0;

        var setup = Group("&Setup");
        var fontSize = new SubMenuItem { Text = "Font Size" };
        setup.Items.Add(fontSize);
        foreach (int size in new[] { 12, 14, 16, 18, 20, 24 })
            Item(fontSize, size + " pt", () => terminal.Font = new Font(FontFamilies.Monospace, size));
        var colors = new SubMenuItem { Text = "Colors" };
        setup.Items.Add(colors);
        Item(colors, "Green on Dark", () =>
        {
            terminal.TextColor = Color.FromArgb(178, 232, 189);
            terminal.BackgroundColor = Color.FromArgb(19, 25, 32);
        });
        Item(colors, "White on Black", () =>
        {
            terminal.TextColor = Colors.White;
            terminal.BackgroundColor = Colors.Black;
        });

        var control = Group("&Control");
        Item(control, "Physical device and power", showDevice);
        Item(control, "Interrupt Command / Cancel Pending Paste", CancelPaste);
        var windows = Group("&Window");
        windows.Items.Add(new SeparatorMenuItem());
        windows.Opening += (_, _) =>
        {
            windows.Items.Clear();
            foreach (var peer in peers())
                Item(windows, peer.Title.Replace("&", "&&", StringComparison.Ordinal), () =>
                {
                    if (peer.WindowState == WindowState.Minimized) peer.WindowState = WindowState.Normal;
                    peer.BringToFront();
                });
            windows.Items.Add(new SeparatorMenuItem());
            Item(windows, "Minimize All", () =>
            {
                foreach (var peer in peers()) peer.WindowState = WindowState.Minimized;
            });
            Item(windows, "Restore All", () =>
            {
                foreach (var peer in peers())
                    if (peer.WindowState == WindowState.Minimized) peer.WindowState = WindowState.Normal;
            });
        };

        var help = Group("&Help");
        Item(help, "Keyboard Shortcuts", () => MessageBox.Show(window,
            "Ctrl+V or right-click: editable paste preview\nCtrl+C: copy selection or cancel pending paste\n" +
            "Esc / Ctrl+Shift+6: cancel pending paste\nTab: complete command\nUp/Down: command history\n" +
            "Ctrl+L: clear screen\nCtrl+Z: leave configuration mode", "Console Help"));
        Item(help, "About", () => MessageBox.Show(window,
            "CertExam Studio simulated terminal.\nTera Term-inspired controls.", "About Console"));

        window.Menu = menus;
        terminal.MouseDown += (_, e) =>
        {
            if (e.Buttons != MouseButtons.Alternate) return;
            e.Handled = true;
            PreviewClipboard();
        };
        pasteTimer.Elapsed += (_, _) => PumpPaste();
        window.Closing += (_, _) =>
        {
            pastePreview?.Close();
            CancelPaste();
        };
        window.Closed += (_, _) => RunConsoleAction(StopLogging);
    }

    private static string LogName => $"Console_{DateTime.Now:yyyyMMdd_HHmmss}.log";

    private static string? ChooseLogPath(Form owner, string title, string fileName)
    {
        using var picker = new SaveFileDialog { Title = title, FileName = fileName };
        picker.Filters.Add(new FileFilter("Log files", ".log"));
        picker.Filters.Add(new FileFilter("Text files", ".txt"));
        return picker.ShowDialog(owner) == DialogResult.Ok ? picker.FileName : null;
    }

    private void RunConsoleAction(Action action)
    {
        try { action(); }
        catch (Exception error)
        {
            GtkExceptionPopup.Report(ParentWindow, "Console action failed", error);
        }
    }

    private void CopySelection()
    {
        if (string.IsNullOrEmpty(terminal.SelectedText)) return;
        using var clipboard = new Clipboard();
        clipboard.Text = terminal.SelectedText;
    }

    private void PreviewClipboard() => RunConsoleAction(() =>
    {
        if (ParentWindow is not Form owner || owner.IsDisposed) return;
        if (!CliReady || setup != InitialSetup.None)
        {
            MessageBox.Show(owner, "Wait for the device to boot and finish any initial setup before pasting.", "Console Paste");
            return;
        }
        if (pastePreview is { } existing)
        {
            if (existing.WindowState == WindowState.Minimized) existing.WindowState = WindowState.Normal;
            existing.BringToFront();
            return;
        }
        if (clipboardReadPending || nativeTerminal is not { } widget) return;
        var clipboard = Gtk.Clipboard.GetForDisplay(widget.Display, Gdk.Atom.Intern("CLIPBOARD", false));
        clipboardReadPending = true;
        try
        {
            clipboard.RequestText((_, text) => RunConsoleAction(() =>
            {
                clipboardReadPending = false;
                if (IsDisposed || owner.IsDisposed || !owner.Visible || !CliReady || setup != InitialSetup.None) return;
                if (string.IsNullOrEmpty(text))
                {
                    MessageBox.Show(owner, "The clipboard does not contain text.", "Console Paste");
                    return;
                }
                ShowPastePreview(owner, text);
            }));
        }
        catch
        {
            clipboardReadPending = false;
            throw;
        }
    });

    private void ShowPastePreview(Form owner, string text)
    {
        var dialog = new Form { Title = "Paste preview", ClientSize = new Size(700, 480), Owner = owner };
        var preview = new TextArea { Text = text, Wrap = false, Font = new Font(FontFamilies.Monospace, 14) };
        var send = new Button { Text = "Send" };
        var cancel = new Button { Text = "Cancel" };
        send.Click += (_, _) => RunConsoleAction(() =>
        {
            PasteText(preview.Text);
            dialog.Close();
            terminal.Focus();
        });
        cancel.Click += (_, _) => dialog.Close();
        dialog.KeyDown += (_, e) => { if (e.Key == Keys.Escape) dialog.Close(); };
        var layout = new DynamicLayout { Padding = 12, Spacing = new Size(8, 8) };
        layout.AddRow(new Label { Text = "Review or edit the clipboard text. Multiple commands run in order.", Wrap = WrapMode.Word });
        layout.Add(preview, yscale: true);
        layout.AddRow(null, send, cancel);
        dialog.Content = layout;
        dialog.Shown += (_, _) => preview.Focus();
        pastePreview = dialog;
        dialog.Closed += (_, _) => pastePreview = null;
        dialog.Show();
    }

    private void PasteText(string text)
    {
        if (!CliReady || string.IsNullOrEmpty(text)) return;
        string normalized = text.Replace("\r\n", "\n").Replace('\r', '\n');
        if (IsSecret)
        {
            input += normalized.Replace("\n", "");
            Render();
            return;
        }

        if (!normalized.Contains('\n'))
        {
            var selection = terminal.Selection;
            if (selection.Start < Prefix.Length) terminal.CaretIndex = terminal.Text.Length;
            terminal.SelectedText = normalized;
            terminal.CaretIndex = terminal.Text.Length;
            return;
        }

        foreach (string line in normalized.TrimEnd('\n').Split('\n')) pendingPaste.Enqueue(line.TrimEnd());
        pasteTimer.Start();
    }

    private void PumpPaste()
    {
        if (IsSecret || !pendingPaste.TryDequeue(out string? line))
        {
            CancelPaste();
            return;
        }
        input += line;
        if (!Submit() || pendingPaste.Count == 0) CancelPaste();
    }

    private void CancelPaste()
    {
        pendingPaste.Clear();
        if (!pasteTimer.IsDisposed) pasteTimer.Stop();
    }

    private void ClearScreen(bool preserveInput)
    {
        if (pendingPaste.Count != 0) return;
        transcript = "";
        if (!preserveInput) input = "";
        Render();
    }

    private void AppendTranscript(string text)
    {
        transcript += text;
        if (log == null || logPaused) return;
        try
        {
            foreach (string line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries))
                log.WriteLine($"[{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss.fff zzz}] {line.TrimEnd('\r')}");
        }
        catch (IOException error)
        {
            // A failed log must not stop the simulation or lose console output.
            RunConsoleAction(() =>
            {
                StopLogging();
                throw error;
            });
        }
    }

    private void StopLogging()
    {
        if (log is not { } writer) return;
        log = null;
        logPaused = false;
        using (writer)
        {
            writer.WriteLine("---");
            writer.WriteLine("Logging stopped: " + DateTimeOffset.Now.ToString("O"));
        }
    }
}
#endif
