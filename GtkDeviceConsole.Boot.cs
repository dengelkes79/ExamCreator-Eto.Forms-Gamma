#if !ETO_WPF
using System;
using System.Linq;
using Eto.Forms;

namespace ExamCreator_Eto.Forms;

internal sealed partial class GtkDeviceConsole
{
    private static readonly string[] BootLines =
    [
        "System Bootstrap, CertExam Studio simulated {0}",
        "Copyright (c) CertExam Studio. Educational simulator.",
        "Initializing simulated platform and memory...",
        "POST: simulated hardware checks passed",
        "Locating simulated system image...",
        "Loading CertExam Studio {1} software...",
        "################################################ [OK]",
        "Initializing network interfaces...",
        "Checking simulated NVRAM for startup configuration..."
    ];

    private enum InitialSetup { None, Offer, Hostname, Save }
    private readonly UITimer bootTimer = new() { Interval = .25 };
    private int bootLine;
    private string bootDevice = "";
    private string defaultHostname = "";
    private bool awaitingReturn;
    private bool hadStartup;
    private InitialSetup setup;

    internal void StopBootOutput() => bootTimer.Stop();

    internal void SetPowerState(string state, string deviceType, Func<(bool Saved, string Motd, string Hostname)> bootResult)
    {
        if (state == powerState) return;
        string? previous = powerState;
        bool finished = state == "On" && previous == "Starting";
        var result = finished ? bootResult() : default;
        powerState = state;
        awaitingReturn = finished;
        setup = InitialSetup.None;
        terminal.ReadOnly = !CliReady;
        UpdateCursorVisibility();
        input = "";
        CancelPaste();
        bootTimer.Stop();

        if (previous == null)
            AppendTranscript("CertExam Studio simulated console\nType ? for help. Tab completes. Up/Down recalls commands. Ctrl+L clears.\n");
        if (state == "Off")
        {
            if (previous != null) AppendTranscript("Power switch: OFF\n");
            AppendTranscript("Device is powered off. Use the Physical tab to turn it on.\n");
        }
        else if (state == "Starting")
        {
            bootDevice = deviceType;
            bootLine = 0;
            AppendTranscript(previous == "Off" ? "Power switch: ON\n\n" : "\n");
            bootTimer.Start();
        }
        else if (finished)
        {
            // A console opened mid-boot may have missed some animation ticks.
            while (bootLine < BootLines.Length) AppendBootLine();
            hadStartup = result.Saved;
            defaultHostname = result.Hostname;
            if (!string.IsNullOrEmpty(result.Motd)) AppendTranscript("\n" + result.Motd + "\n\n");
            AppendTranscript(hadStartup
                ? "Startup configuration loaded.\nPress RETURN to get started!\n"
                : "No startup configuration found in simulated NVRAM.\nPress RETURN to begin initial setup.\n");
        }
        prompt = CurrentPrompt();
        Render();
    }

    private void WriteNextBootLine()
    {
        if (powerState != "Starting" || bootLine >= BootLines.Length)
        {
            bootTimer.Stop();
            return;
        }
        AppendBootLine();
        Render();
    }

    private void AppendBootLine() => AppendTranscript(
        string.Format(BootLines[bootLine++], bootDevice, bootDevice == "Cisco ASA" ? "ASA firewall" : "routing") + "\n");

    private void AcknowledgeBoot()
    {
        awaitingReturn = false;
        if (!hadStartup) setup = InitialSetup.Offer;
        terminal.ReadOnly = false;
        UpdateCursorVisibility();
        UpdatePrompt();
    }

    private string CurrentPrompt() => !CliReady ? "" : setup switch
    {
        InitialSetup.Offer => "Would you like to enter the initial configuration dialog? [yes/no]:",
        InitialSetup.Hostname => $"Enter host name [{defaultHostname}]:",
        InitialSetup.Save => "Save this basic configuration to simulated NVRAM? [yes/no]:",
        _ => getPrompt()
    };

    private void SubmitInitialSetup()
    {
        string answer = input.Trim();
        AppendTranscript(prompt + " " + input + "\n");
        input = "";
        bool yes = answer.Equals("yes", StringComparison.OrdinalIgnoreCase) || answer.Equals("y", StringComparison.OrdinalIgnoreCase);
        bool no = answer.Equals("no", StringComparison.OrdinalIgnoreCase) || answer.Equals("n", StringComparison.OrdinalIgnoreCase);
        if (setup == InitialSetup.Hostname)
        {
            string hostname = answer.Length == 0 ? defaultHostname : answer;
            if (hostname.Length > 63 || hostname.Any(c => !char.IsLetterOrDigit(c) && c != '-'))
                AppendTranscript("% Invalid hostname. Use letters, digits and hyphens (max 63 characters).\n");
            else
            {
                execute("enable");
                execute("configure terminal");
                string response;
                try { response = execute("hostname " + hostname); }
                finally { execute("end"); }
                if (response.StartsWith("%", StringComparison.Ordinal)) AppendTranscript(response.TrimEnd() + "\n");
                else setup = InitialSetup.Save;
            }
        }
        else if (!yes && !no)
            AppendTranscript("Please enter 'yes' or 'no'.\n");
        else if (setup == InitialSetup.Offer)
        {
            setup = yes ? InitialSetup.Hostname : InitialSetup.None;
            if (no) AppendTranscript("Initial configuration dialog skipped.\n");
        }
        else
        {
            if (yes)
            {
                execute("enable");
                string response;
                try { response = execute("write memory"); }
                finally { execute("disable"); }
                if (response.StartsWith("%", StringComparison.Ordinal))
                {
                    AppendTranscript(response.TrimEnd() + "\n");
                    Render();
                    return;
                }
            }
            setup = InitialSetup.None;
            AppendTranscript(yes ? "Basic configuration saved.\n" : "Basic configuration kept in running-config only.\n");
        }
        prompt = CurrentPrompt();
        Render();
    }
}
#endif
