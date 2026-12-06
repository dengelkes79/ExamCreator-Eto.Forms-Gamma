#if !ETO_WPF
using System;
using System.Collections.Generic;
using Eto.Drawing;
using Eto.Forms;

namespace ExamCreator_Eto.Forms;

internal sealed class GtkDeviceConsole : Panel
{
    private readonly TextArea transcript = new() { ReadOnly = true };
    private readonly TextBox input = new();
    private readonly Label prompt = new();
    private readonly List<string> history = new();
    private readonly Func<string> getPrompt;
    private readonly Func<string, string> execute;
    private int historyIndex;

    internal GtkDeviceConsole(Func<string> getPrompt, Func<string, string> execute)
    {
        this.getPrompt = getPrompt;
        this.execute = execute;
        StyleTerminal(transcript, input);
        prompt.BackgroundColor = TerminalBackground;
        prompt.TextColor = TerminalForeground;
        prompt.Font = input.Font;
        input.KeyDown += (_, e) =>
        {
            if (e.Key == Keys.Enter)
            {
                e.Handled = true;
                Submit();
            }
            else if (e.Key == Keys.Up || e.Key == Keys.Down)
            {
                e.Handled = true;
                historyIndex = Math.Clamp(historyIndex + (e.Key == Keys.Up ? -1 : 1), 0, history.Count);
                input.Text = historyIndex < history.Count ? history[historyIndex] : "";
                input.CaretIndex = input.Text.Length;
            }
        };
        Content = new TableLayout
        {
            BackgroundColor = TerminalBackground,
            Rows =
            {
                new TableRow(new TableCell(transcript, true)) { ScaleHeight = true },
                new TableRow(new TableLayout
                {
                    BackgroundColor = TerminalBackground, Padding = new Padding(6, 2),
                    Rows = { new TableRow(prompt, new TableCell(input, true)) }
                })
            }
        };
        UpdatePrompt();
    }

    private static Color TerminalBackground => Color.FromArgb(20, 24, 27);
    private static Color TerminalForeground => Color.FromArgb(225, 239, 228);

    internal static void StyleTerminal(TextArea output, TextBox input)
    {
        var font = new Font(FontFamilies.Monospace, 11);
        output.Font = input.Font = font;
        output.BackgroundColor = input.BackgroundColor = TerminalBackground;
        output.TextColor = input.TextColor = TerminalForeground;
        output.Wrap = false;
    }

    internal void FocusInput() => input.Focus();
    internal void UpdatePrompt() => prompt.Text = getPrompt();

    internal void Submit()
    {
        string command = input.Text ?? "";
        string before = prompt.Text;
        string response;
        try { response = execute(command); }
        catch (Exception error) { response = error.GetBaseException().Message; }
        bool secret = before.StartsWith("Password", StringComparison.OrdinalIgnoreCase);
        transcript.Append(before + (secret ? "" : " " + command) + Environment.NewLine, true);
        if (!string.IsNullOrWhiteSpace(response)) transcript.Append(response.TrimEnd() + Environment.NewLine, true);
        if (!string.IsNullOrWhiteSpace(command) && !secret)
            history.Add(command);
        historyIndex = history.Count;
        input.Text = "";
        UpdatePrompt();
    }
}
#endif
