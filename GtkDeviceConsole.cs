#if !ETO_WPF
using System;
using System.Collections.Generic;
using Eto.Drawing;
using Eto.Forms;

namespace ExamCreator_Eto.Forms;

internal sealed class GtkDeviceConsole : Panel
{
    private readonly TextArea terminal = new() { Wrap = false };
    private readonly List<string> history = new();
    private readonly Func<string> getPrompt;
    private readonly Func<string, string> execute;
    private readonly Func<string, string?> commandHelp;
    private readonly Func<string, string> complete;
    private string transcript = "";
    private string prompt = "";
    private string input = "";
    private string historyDraft = "";
    private int historyIndex;
    private bool rendering;
    private readonly UITimer scrollTimer = new() { Interval = .04 };
    private int scrollPasses;
    private bool scrollTimerDisposed;

    internal GtkDeviceConsole(Func<string> getPrompt, Func<string, string> execute,
        Func<string, string?> commandHelp, Func<string, string> complete)
    {
        this.getPrompt = getPrompt;
        this.execute = execute;
        this.commandHelp = commandHelp;
        this.complete = complete;
        StyleTerminal(terminal);
        scrollTimer.Elapsed += (_, _) => ScrollToPrompt();
        if (terminal.ControlObject is Gtk.Widget widget)
        {
            widget.Mapped += (_, _) => KeepCaretVisible();
            widget.Unmapped += (_, _) => StopScrolling();
        }
        terminal.TextChanged += (_, _) => ReadInput();
        terminal.KeyDown += (_, e) =>
        {
            if ((e.KeyChar == '?' || (e.Key == Keys.Slash && e.Modifiers.HasFlag(Keys.Shift))) &&
                !IsSecret && ShowHelp(Math.Clamp(terminal.CaretIndex - Prefix.Length, 0, input.Length)))
            {
                e.Handled = true;
            }
            else if (e.Key == Keys.Tab && !IsSecret && terminal.CaretIndex == terminal.Text.Length)
            {
                e.Handled = true;
                input = complete(input);
                Render();
            }
            else if (e.Key == Keys.Z && e.Modifiers.HasFlag(Keys.Control) &&
                     prompt.Contains("(config", StringComparison.OrdinalIgnoreCase))
            {
                e.Handled = true;
                transcript += prompt + " " + input + "^Z" + Environment.NewLine;
                input = "";
                string response = execute("end");
                if (!string.IsNullOrWhiteSpace(response)) transcript += response.TrimEnd() + Environment.NewLine;
                prompt = getPrompt();
                Render();
            }
            else if (e.Key == Keys.Enter)
            {
                e.Handled = true;
                Submit();
            }
            else if (e.Key is Keys.Up or Keys.Down)
            {
                e.Handled = true;
                if (!IsSecret) NavigateHistory(e.Key == Keys.Up ? -1 : 1);
            }
            else if (e.Key == Keys.Home && e.Modifiers == Keys.None)
            {
                e.Handled = true;
                terminal.CaretIndex = Prefix.Length;
                KeepCaretVisible();
            }
            else if (e.Key == Keys.C && e.Modifiers.HasFlag(Keys.Control) &&
                     string.IsNullOrEmpty(terminal.SelectedText))
            {
                e.Handled = true;
                if (!IsSecret) transcript += prompt + " " + input + "^C" + Environment.NewLine;
                input = "";
                Render();
            }
            else if (terminal.CaretIndex < Prefix.Length &&
                     ((e.KeyChar is { } character && !char.IsControl(character)) ||
                       (e.Key == Keys.V && e.Modifiers.HasFlag(Keys.Control))))
            {
                terminal.CaretIndex = terminal.Text.Length;
            }
            else if (e.Key == Keys.Backspace && terminal.CaretIndex <= Prefix.Length &&
                     string.IsNullOrEmpty(terminal.SelectedText))
            {
                e.Handled = true;
            }
        };
        Content = terminal;
        UpdatePrompt();
    }

    private bool IsSecret => prompt.StartsWith("Password", StringComparison.OrdinalIgnoreCase);
    private string Prefix => transcript + prompt + " ";
    private string VisibleInput => IsSecret ? new string('•', input.Length) : input;

    private static void StyleTerminal(TextArea output)
    {
        var font = new Font(FontFamilies.Monospace, 11);
        var background = Color.FromArgb(20, 24, 27);
        var foreground = Color.FromArgb(225, 239, 228);
        output.Font = font;
        output.BackgroundColor = background;
        output.TextColor = foreground;
        output.Wrap = false;

    }

    internal void FocusInput()
    {
        terminal.Focus();
        terminal.CaretIndex = terminal.Text.Length;
    }

    internal void UpdatePrompt()
    {
        string next = getPrompt();
        if (prompt == next) return;
        if (IsSecret) input = "";
        prompt = next;
        Render();
    }

    internal void AppendSyslog(string messages)
    {
        if (string.IsNullOrWhiteSpace(messages)) return;
        int caret = Math.Clamp(terminal.CaretIndex - Prefix.Length, 0, input.Length);
        transcript += messages.TrimEnd() + Environment.NewLine;
        Render();
        terminal.CaretIndex = Prefix.Length + caret;
    }

    private void ReadInput()
    {
        if (rendering) return;
        string text = terminal.Text ?? "";
        string prefix = Prefix;
        if (!text.StartsWith(prefix, StringComparison.Ordinal))
        {
            Render();
            return;
        }

        string edited = text[prefix.Length..].Replace("\r\n", " ").Replace('\r', ' ').Replace('\n', ' ');
        if (!IsSecret)
        {
            int mark = Math.Clamp(terminal.CaretIndex - prefix.Length - 1, 0, input.Length);
            if (edited == input.Insert(mark, "?") && ShowHelp(mark)) return;
            input = edited;
            if (text != prefix + input) Render();
            else KeepCaretVisible();
            return;
        }

        // GTK edits the visible bullets. Map that edit back to the private input.
        string previous = VisibleInput;
        int start = 0;
        while (start < previous.Length && start < edited.Length && previous[start] == edited[start]) start++;
        int suffix = 0;
        while (suffix < previous.Length - start && suffix < edited.Length - start &&
               previous[^(suffix + 1)] == edited[^(suffix + 1)]) suffix++;
        input = input[..start] + edited.Substring(start, edited.Length - start - suffix) + input[(input.Length - suffix)..];
        Render();
    }

    private bool ShowHelp(int caret)
    {
        string query = input[..caret];
        string? response = commandHelp(query);
        if (response == null) return false;
        transcript += prompt + " " + query + "?" + Environment.NewLine + response.TrimEnd() + Environment.NewLine;
        Render();
        terminal.CaretIndex = Prefix.Length + caret;
        return true;
    }

    private void NavigateHistory(int direction)
    {
        if (historyIndex == history.Count) historyDraft = input;
        historyIndex = Math.Clamp(historyIndex + direction, 0, history.Count);
        input = historyIndex < history.Count ? history[historyIndex] : historyDraft;
        Render();
    }

    internal void Submit()
    {
        string command = input;
        bool secret = IsSecret;
        string response;
        try { response = execute(command); }
        catch (Exception error) { response = error.GetBaseException().Message; }
        transcript += prompt + (secret ? "" : " " + command) + Environment.NewLine;
        if (!string.IsNullOrWhiteSpace(response)) transcript += response.TrimEnd() + Environment.NewLine;
        if (!secret && !string.IsNullOrWhiteSpace(command)) history.Add(command);
        historyIndex = history.Count;
        historyDraft = input = "";
        prompt = getPrompt();
        Render();
    }

    private void KeepCaretVisible()
    {
        if (scrollTimerDisposed || !terminal.Loaded) return;
        // GTK updates a large TextView in batches after replacing its buffer.
        scrollPasses = 3;
        scrollTimer.Start();
    }

    internal void StopScrolling()
    {
        scrollPasses = 0;
        if (!scrollTimerDisposed) scrollTimer.Stop();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !scrollTimerDisposed)
        {
            StopScrolling();
            scrollTimerDisposed = true;
            scrollTimer.Dispose();
        }
        base.Dispose(disposing);
    }

    private Gtk.ScrolledWindow? GetMappedScroller()
    {
        if (scrollTimerDisposed || IsDisposed || terminal.IsDisposed || terminal.ControlObject is not Gtk.Widget widget ||
            widget.Handle == IntPtr.Zero || !widget.IsMapped) return null;
        for (Gtk.Widget? parent = widget; parent != null; parent = parent.Parent)
            if (parent is Gtk.ScrolledWindow scroller && scroller.Handle != IntPtr.Zero && scroller.IsMapped)
                return scroller;
        return null;
    }

    private void ScrollToPrompt()
    {
        if (scrollPasses <= 0) return;
        try
        {
            if (GetMappedScroller()?.Vadjustment is not { } vertical || vertical.Handle == IntPtr.Zero)
            {
                StopScrolling();
                return;
            }

            vertical.Value = Math.Max(vertical.Lower, vertical.Upper - vertical.PageSize);
            if (--scrollPasses == 0) scrollTimer.Stop();
        }
        catch (Exception error)
        {
            StopScrolling();
            Console.Error.WriteLine($"GTK console autoscroll failed: {error}");
        }
    }

    private void Render()
    {
        rendering = true;
        try
        {
            terminal.Text = Prefix + VisibleInput;
            terminal.CaretIndex = terminal.Text.Length;
        }
        finally { rendering = false; }
        KeepCaretVisible();
    }
}
#endif

