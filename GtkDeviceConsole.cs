#if !ETO_WPF
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Eto.Drawing;
using Eto.Forms;

namespace ExamCreator_Eto.Forms;

internal sealed partial class GtkDeviceConsole : Panel
{
    private readonly TextArea terminal = new() { Wrap = false };
    private readonly Gtk.TextView? nativeTerminal;
    private static Gtk.CssProvider? cursorStyle;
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
    private bool readingInput;
    private int renderVersion;
    private string? powerState;
    internal bool CliReady => powerState == null || powerState == "On" && !awaitingReturn;
    internal string DisplayText => terminal.Text;
    internal event Action? DisplayChanged;
    private readonly UITimer scrollTimer = new() { Interval = .04 };
    private bool scrollTimerDisposed;
    private int scrollPasses;

    internal GtkDeviceConsole(Func<string> getPrompt, Func<string, string> execute,
        Func<string, string?> commandHelp, Func<string, string> complete)
    {
        this.getPrompt = getPrompt;
        this.execute = execute;
        this.commandHelp = commandHelp;
        this.complete = complete;
        StyleTerminal(terminal);
        nativeTerminal = terminal.ControlObject as Gtk.TextView;
        if (nativeTerminal != null)
        {
            StyleCaret(nativeTerminal);
            nativeTerminal.WidgetEvent += OnNativeEvent;
            nativeTerminal.Mapped += OnTerminalMapped;
            nativeTerminal.Unmapped += OnTerminalUnmapped;
        }
        scrollTimer.Elapsed += (_, _) => ScrollToPrompt();
        bootTimer.Elapsed += (_, _) => RunConsoleAction(WriteNextBootLine);
        terminal.Shown += (_, _) => KeepCaretVisible();
        terminal.TextChanged += (_, _) => RunConsoleAction(() =>
        {
            if (rendering) return;
            readingInput = true;
            try { ReadInput(); }
            finally { readingInput = false; }
        });
        terminal.KeyDown += (_, e) => RunConsoleAction(() =>
        {
            if (terminalMenus && (e.Key == Keys.V && e.Modifiers == Keys.Control ||
                                  e.Key == Keys.Insert && e.Modifiers == Keys.Shift))
            {
                e.Handled = true;
                PreviewClipboard();
            }
            else if (e.Key == Keys.L && e.Modifiers == Keys.Control)
            {
                e.Handled = true;
                ClearScreen(preserveInput: false);
            }
            else if (e.Key == Keys.Escape ||
                     ((e.Key is Keys.D6 or Keys.Keypad6 || e.KeyChar == '^') && e.Modifiers == (Keys.Control | Keys.Shift)))
            {
                e.Handled = true;
                CancelPaste();
                if (IsSecret)
                {
                    input = "";
                    Render();
                }
            }
            else if (!CliReady)
            {
                bool clipboardShortcut = e.Modifiers == Keys.Control && e.Key is Keys.A or Keys.C;
                e.Handled = !clipboardShortcut;
                if (awaitingReturn && e.Key == Keys.Enter)
                {
                    AcknowledgeBoot();
                }
            }
            else if (pendingPaste.Count != 0 && !(e.Key == Keys.C && e.Modifiers == Keys.Control))
            {
                e.Handled = true;
            }
            else if ((e.KeyChar == '?' || (e.Key == Keys.Slash && e.Modifiers.HasFlag(Keys.Shift))) &&
                !IsSecret && setup == InitialSetup.None && ShowHelp(Math.Clamp(terminal.CaretIndex - Prefix.Length, 0, input.Length)))
            {
                e.Handled = true;
            }
            else if (e.Key == Keys.Tab && !IsSecret && setup == InitialSetup.None && terminal.CaretIndex == terminal.Text.Length)
            {
                e.Handled = true;
                input = complete(input);
                Render();
            }
            else if (e.Key == Keys.Z && e.Modifiers.HasFlag(Keys.Control) &&
                     prompt.Contains("(config", StringComparison.OrdinalIgnoreCase))
            {
                e.Handled = true;
                AppendTranscript(prompt + " " + input + "^Z" + Environment.NewLine);
                input = "";
                string response = execute("end");
                if (!string.IsNullOrWhiteSpace(response)) AppendTranscript(response.TrimEnd() + Environment.NewLine);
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
                if (!IsSecret && setup == InitialSetup.None) NavigateHistory(e.Key == Keys.Up ? -1 : 1);
            }
            else if (e.Key == Keys.Home)
            {
                e.Handled = true;
                int end = Math.Max(Prefix.Length, terminal.CaretIndex);
                if (e.Modifiers.HasFlag(Keys.Shift))
                    terminal.Selection = new Range<int>(Prefix.Length, end);
                else
                    terminal.CaretIndex = Prefix.Length;
                KeepCaretVisible();
            }
            else if (e.Key == Keys.End && e.Modifiers == Keys.None)
            {
                e.Handled = true;
                terminal.CaretIndex = terminal.Text.Length;
            }
            else if (e.Key == Keys.Left && terminal.CaretIndex <= Prefix.Length && string.IsNullOrEmpty(terminal.SelectedText))
            {
                e.Handled = true;
                terminal.CaretIndex = Prefix.Length;
            }
            else if (e.Key == Keys.C && e.Modifiers == Keys.Control)
            {
                e.Handled = true;
                if (!string.IsNullOrEmpty(terminal.SelectedText))
                    CopySelection();
                else
                {
                    CancelPaste();
                    if (!IsSecret) AppendTranscript(prompt + " " + input + "^C" + Environment.NewLine);
                    input = "";
                    Render();
                }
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
        });
        Content = terminal;
        UpdatePrompt();
    }

    private bool IsSecret => prompt.StartsWith("Password", StringComparison.OrdinalIgnoreCase);
    private string Prefix => transcript + (CliReady ? prompt + " " : "");
    private string VisibleInput => IsSecret ? new string('•', input.Length) : input;

    private static Gtk.CssProvider CreateCursorStyle()
    {
        var css = new Gtk.CssProvider();
        css.LoadFromData("textview, textview text { caret-color: #b2e8bd; }");
        var settings = Gtk.Settings.Default;
        settings.CursorBlink = true;
        if (settings.CursorBlinkTimeout == 0) settings.CursorBlinkTimeout = 10;
        return css;
    }

    internal static void StyleCaret(Gtk.TextView view)
    {
        cursorStyle ??= CreateCursorStyle();
        view.StyleContext.AddProvider(cursorStyle, 800);
    }

    internal static char KeypadDigit(Gtk.WidgetEventArgs e)
    {
        if (e.Event is not Gdk.EventKey key || key.Type != Gdk.EventType.KeyPress ||
            (key.State & (Gdk.ModifierType.ControlMask | Gdk.ModifierType.Mod1Mask | Gdk.ModifierType.SuperMask)) != 0)
            return '\0';

        // With Num Lock off, GTK sends keypad navigation keysyms for these keys.
        return key.Key switch
        {
            Gdk.Key.KP_0 or Gdk.Key.KP_Insert => '0',
            Gdk.Key.KP_1 or Gdk.Key.KP_End => '1',
            Gdk.Key.KP_2 or Gdk.Key.KP_Down => '2',
            Gdk.Key.KP_3 or Gdk.Key.KP_Page_Down => '3',
            Gdk.Key.KP_4 or Gdk.Key.KP_Left => '4',
            Gdk.Key.KP_5 or Gdk.Key.KP_Begin => '5',
            Gdk.Key.KP_6 or Gdk.Key.KP_Right => '6',
            Gdk.Key.KP_7 or Gdk.Key.KP_Home => '7',
            Gdk.Key.KP_8 or Gdk.Key.KP_Up => '8',
            Gdk.Key.KP_9 or Gdk.Key.KP_Page_Up => '9',
            _ => '\0'
        };

    }

    [GLib.ConnectBefore]
    private void OnNativeEvent(object sender, Gtk.WidgetEventArgs e)
    {
        if (terminalMenus && e.Event is Gdk.EventKey key && key.Type == Gdk.EventType.KeyPress)
        {
            const Gdk.ModifierType shortcutModifiers = Gdk.ModifierType.ControlMask | Gdk.ModifierType.ShiftMask |
                Gdk.ModifierType.Mod1Mask | Gdk.ModifierType.SuperMask;
            var modifiers = key.State & shortcutModifiers;
            if ((key.Key is Gdk.Key.v or Gdk.Key.V && modifiers == Gdk.ModifierType.ControlMask) ||
                (key.Key == Gdk.Key.Insert && modifiers == Gdk.ModifierType.ShiftMask))
            {
                e.RetVal = true;
                PreviewClipboard();
                return;
            }
        }
        if (!CliReady || pendingPaste.Count != 0) return;
        char digit = KeypadDigit(e);
        if (digit == '\0') return;
        e.RetVal = true;
        RunConsoleAction(() =>
        {
            var selection = terminal.Selection;
            int start = Math.Clamp(selection.Start - Prefix.Length, 0, input.Length);
            int end = Math.Clamp(selection.End - Prefix.Length, start, input.Length);
            if (selection.End < Prefix.Length) start = end = input.Length;
            input = input[..start] + digit + input[end..];
            Render(start + 1);
        });
    }

    private void UpdateCursorVisibility()
    {
        if (nativeTerminal != null) nativeTerminal.CursorVisible = CliReady;
    }

    private static void StyleTerminal(TextArea output)
    {
        var font = new Font(FontFamilies.Monospace, 14);
        var background = Color.FromArgb(19, 25, 32);
        var foreground = Color.FromArgb(178, 232, 189);
        output.Font = font;
        output.BackgroundColor = background;
        output.TextColor = foreground;
        output.Wrap = false;

    }

    internal void FocusInput()
    {
        terminal.Focus();
        UpdateCursorVisibility();
        terminal.CaretIndex = terminal.Text.Length;
    }

    internal void UpdatePrompt()
    {
        string next = CurrentPrompt();
        if (prompt == next) return;
        if (IsSecret) input = "";
        prompt = next;
        Render();
    }

    internal void RecordConfiguration(string message)
    {
        if (!string.IsNullOrWhiteSpace(message)) AppendSyslog(message);
    }

    internal void AppendSyslog(string messages)
    {
        if (string.IsNullOrWhiteSpace(messages)) return;
        int caret = Math.Clamp(terminal.CaretIndex - Prefix.Length, 0, input.Length);
        AppendTranscript(messages.TrimEnd() + Environment.NewLine);
        Render(caret);
    }

    private void ReadInput()
    {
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
            if (setup == InitialSetup.None && edited == input.Insert(mark, "?") && ShowHelp(mark)) return;
            input = edited;
            if (text != prefix + input) Render();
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
        AppendTranscript(prompt + " " + query + "?" + Environment.NewLine + response.TrimEnd() + Environment.NewLine);
        Render(caret);
        return true;
    }

    private void NavigateHistory(int direction)
    {
        if (historyIndex == history.Count) historyDraft = input;
        historyIndex = Math.Clamp(historyIndex + direction, 0, history.Count);
        input = historyIndex < history.Count ? history[historyIndex] : historyDraft;
        Render();
    }

    private bool Submit()
    {
        if (setup != InitialSetup.None)
        {
            SubmitInitialSetup();
            return false;
        }
        string command = input;
        bool secret = IsSecret;
        string response;
        bool executed = true;
        try { response = execute(command); }
        catch (Exception error)
        {
            response = error.GetBaseException().Message;
            GtkExceptionPopup.Report(ParentWindow, "Console command failed", error);
            executed = false;
        }
        AppendTranscript(prompt + (secret ? "" : " " + command) + Environment.NewLine);
        if (!string.IsNullOrWhiteSpace(response)) AppendTranscript(response.TrimEnd() + Environment.NewLine);
        if (!secret && !string.IsNullOrWhiteSpace(command)) history.Add(command);
        historyIndex = history.Count;
        historyDraft = input = "";
        prompt = getPrompt();
        Render();
        return executed && !IsSecret && !response.Contains("[confirm]", StringComparison.OrdinalIgnoreCase);
    }

    private void KeepCaretVisible()
    {
        if (scrollTimerDisposed || !terminal.Loaded) return;
        // A new transcript or prompt can change the scroll bounds over several GTK layout passes.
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
            if (nativeTerminal != null && nativeTerminal.Handle != IntPtr.Zero)
            {
                nativeTerminal.WidgetEvent -= OnNativeEvent;
                nativeTerminal.Mapped -= OnTerminalMapped;
                nativeTerminal.Unmapped -= OnTerminalUnmapped;
            }
            scrollTimer.Dispose();
            bootTimer.Dispose();
            pasteTimer.Dispose();
        }
        base.Dispose(disposing);
    }

    private void OnTerminalMapped(object? sender, EventArgs e) => KeepCaretVisible();

    private void OnTerminalUnmapped(object? sender, EventArgs e) => StopScrolling();

    private void ScrollToPrompt()
    {
        if (nativeTerminal == null || nativeTerminal.Handle == IntPtr.Zero || !nativeTerminal.IsMapped)
        {
            StopScrolling();
            return;
        }

        var adjustment = GetVerticalAdjustment(nativeTerminal.Handle);
        if (adjustment != IntPtr.Zero && terminal.CaretIndex >= Prefix.Length)
        {
            double bottom = Math.Max(GetAdjustmentLower(adjustment),
                GetAdjustmentUpper(adjustment) - GetAdjustmentPageSize(adjustment));
            if (GetAdjustmentValue(adjustment) < bottom - 1) SetAdjustmentValue(adjustment, bottom);
        }
        if (--scrollPasses == 0) StopScrolling();
    }

    [DllImport("libgtk-3.so.0", EntryPoint = "gtk_scrollable_get_vadjustment")]
    private static extern IntPtr GetVerticalAdjustment(IntPtr view);

    [DllImport("libgtk-3.so.0", EntryPoint = "gtk_adjustment_get_lower")]
    private static extern double GetAdjustmentLower(IntPtr adjustment);

    [DllImport("libgtk-3.so.0", EntryPoint = "gtk_adjustment_get_upper")]
    private static extern double GetAdjustmentUpper(IntPtr adjustment);

    [DllImport("libgtk-3.so.0", EntryPoint = "gtk_adjustment_get_page_size")]
    private static extern double GetAdjustmentPageSize(IntPtr adjustment);

    [DllImport("libgtk-3.so.0", EntryPoint = "gtk_adjustment_set_value")]
    private static extern void SetAdjustmentValue(IntPtr adjustment, double value);

    [DllImport("libgtk-3.so.0", EntryPoint = "gtk_adjustment_get_value")]
    private static extern double GetAdjustmentValue(IntPtr adjustment);

    internal static void ScrollToCaret(Gtk.TextView? view)
    {
        if (view == null || view.Handle == IntPtr.Zero || !view.IsMapped) return;
        // Keep these GTK-owned pointers within this call instead of wrapping them as GObjects.
        var buffer = GetTextBuffer(view.Handle);
        ScrollToMark(view.Handle, GetInsertMark(buffer), 0, false, 0, 0);
    }

    internal static void UpdateTerminalText(TextArea area, string text, int caret)
    {
        string previous = area.Text;
        if (previous != text)
        {
            int start = 0;
            while (start < previous.Length && start < text.Length && previous[start] == text[start]) start++;
            if (start > 0 && char.IsHighSurrogate(previous[start - 1])) start--;
            area.Selection = new Range<int>(start, previous.Length);
            area.SelectedText = text[start..];
        }
        if (area.CaretIndex != caret) area.CaretIndex = caret;
    }

    [DllImport("libgtk-3.so.0", EntryPoint = "gtk_text_view_get_buffer")]
    private static extern IntPtr GetTextBuffer(IntPtr view);

    [DllImport("libgtk-3.so.0", EntryPoint = "gtk_text_buffer_get_insert")]
    private static extern IntPtr GetInsertMark(IntPtr buffer);

    [DllImport("libgtk-3.so.0", EntryPoint = "gtk_text_view_scroll_to_mark")]
    private static extern void ScrollToMark(IntPtr view, IntPtr mark, double margin, [MarshalAs(UnmanagedType.Bool)] bool align, double x, double y);

    private void Render(int? inputCaret = null)
    {
        int version = ++renderVersion;
        if (readingInput)
        {
            // GTK still owns iterators into the buffer while emitting TextChanged.
            Application.Instance.AsyncInvoke(() =>
            {
                if (version == renderVersion && !IsDisposed && !terminal.IsDisposed)
                    RunConsoleAction(() => Render(inputCaret));
            });
            return;
        }
        rendering = true;
        try
        {
            string prefix = Prefix;
            string text = prefix + VisibleInput;
            int caret = inputCaret is int index
                ? prefix.Length + Math.Clamp(index, 0, input.Length)
                : text.Length;
            UpdateTerminalText(terminal, text, caret);
        }
        finally { rendering = false; }
        DisplayChanged?.Invoke();
        KeepCaretVisible();
    }
}
#endif

