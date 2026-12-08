#if !ETO_WPF
using System;
using System.IO;
using System.Text.Json;
using Eto.Forms;

namespace ExamCreator_Eto.Forms;

internal sealed partial class NetworkTopologyDesigner
{
    private enum InterfaceLabelMode { Hidden, Always, Hover }

    private sealed record CanvasPreferences(
        bool DeviceNames = true, bool CliHostnames = true, bool LinkIndicators = true,
        bool CableTypes = false, InterfaceLabelMode InterfaceLabels = InterfaceLabelMode.Hidden,
        float CanvasZoom = 1, bool FitCanvas = false, bool ShowGrid = false, bool SnapToGrid = false,
        int CanvasScrollX = 0, int CanvasScrollY = 0);

    private static string CanvasPreferencesPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "CertExamStudio-Gamma", "canvas-label-preferences.json");

    private static CanvasPreferences LoadCanvasPreferences()
    {
        try
        {
            if (File.Exists(CanvasPreferencesPath))
                return JsonSerializer.Deserialize<CanvasPreferences>(File.ReadAllText(CanvasPreferencesPath)) ?? new();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            Console.Error.WriteLine($"Could not read canvas preferences: {error.Message}");
        }
        return new();
    }

    private void UpdateCanvasPreferences(Func<CanvasPreferences, CanvasPreferences> update)
    {
        string path = CanvasPreferencesPath;
        string directory = Path.GetDirectoryName(path)!;
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(directory);
            // A second open designer may have changed a different option.
            File.WriteAllText(temporary, JsonSerializer.Serialize(update(LoadCanvasPreferences())));
            File.Move(temporary, path, overwrite: true);
        }
        finally { File.Delete(temporary); }
    }

    private void AddCanvasLabelOptions(ContextMenu menu)
    {
        var preferences = LoadCanvasPreferences();
        void AddToggle(string title, bool initial, Action<bool> apply,
            Func<CanvasPreferences, bool, CanvasPreferences> update)
        {
            apply(initial);
            var item = new CheckMenuItem { Text = title, Checked = initial };
            item.CheckedChanged += (_, _) => Edit(() =>
            {
                apply(item.Checked);
                canvas.Invalidate();
                UpdateCanvasPreferences(current => update(current, item.Checked));
            });
            menu.Items.Add(item);
        }

        AddToggle("Show Device Names", preferences.DeviceNames, value => canvas.ShowDeviceNames = value,
            (current, value) => current with { DeviceNames = value });
        AddToggle("Show CLI Hostnames", preferences.CliHostnames, value => canvas.ShowCliHostnames = value,
            (current, value) => current with { CliHostnames = value });
        AddToggle("Show Link Indicators", preferences.LinkIndicators, value => canvas.ShowLinkIndicators = value,
            (current, value) => current with { LinkIndicators = value });
        AddToggle("Show Cable Type Labels", preferences.CableTypes, value => canvas.ShowCableTypeLabels = value,
            (current, value) => current with { CableTypes = value });

        var always = new CheckMenuItem { Text = "Show Interface Labels" };
        var hover = new CheckMenuItem { Text = "Show Interface Labels on Hover" };
        bool updating = false;
        void ApplyMode(InterfaceLabelMode mode)
        {
            updating = true;
            try
            {
                always.Checked = mode == InterfaceLabelMode.Always;
                hover.Checked = mode == InterfaceLabelMode.Hover;
            }
            finally { updating = false; }
            canvas.ShowInterfaceLabels(always.Checked);
            canvas.ShowInterfaceLabelsOnHover(hover.Checked);
        }

        void ChangeMode(InterfaceLabelMode mode)
        {
            if (updating) return;
            Edit(() =>
            {
                ApplyMode(mode);
                UpdateCanvasPreferences(current => current with { InterfaceLabels = mode });
            });
        }

        ApplyMode(preferences.InterfaceLabels);
        always.CheckedChanged += (_, _) => ChangeMode(always.Checked ? InterfaceLabelMode.Always : InterfaceLabelMode.Hidden);
        hover.CheckedChanged += (_, _) => ChangeMode(hover.Checked ? InterfaceLabelMode.Hover : InterfaceLabelMode.Hidden);
        menu.Items.Add(always);
        menu.Items.Add(hover);
    }
}
#endif
