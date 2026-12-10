#if !ETO_WPF
using System;
using System.IO;
using System.Text.Json;
using Eto.Drawing;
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

    private CanvasPreferences visibleLabelPreferences = new();
    private Action<CanvasPreferences>? synchronizeLabelMenu;

    private void ApplyCanvasLabels(CanvasPreferences preferences)
    {
        visibleLabelPreferences = preferences;
        canvas.ShowDeviceNames = preferences.DeviceNames;
        canvas.ShowCliHostnames = preferences.CliHostnames;
        canvas.ShowLinkIndicators = preferences.LinkIndicators;
        canvas.ShowCableTypeLabels = preferences.CableTypes;
        canvas.ShowInterfaceLabels(preferences.InterfaceLabels == InterfaceLabelMode.Always);
        canvas.ShowInterfaceLabelsOnHover(preferences.InterfaceLabels == InterfaceLabelMode.Hover);
        synchronizeLabelMenu?.Invoke(preferences);
        canvas.Invalidate();
    }

    private void ChangeCanvasLabels(Func<CanvasPreferences, CanvasPreferences> update) => Edit(() =>
    {
        UpdateCanvasPreferences(update);
        ApplyCanvasLabels(LoadCanvasPreferences());
    });

    private void AddCanvasLabelOptions(ContextMenu menu)
    {
        bool synchronizing = false;
        CheckMenuItem AddToggle(string title, Func<CanvasPreferences, bool, CanvasPreferences> update)
        {
            var item = new CheckMenuItem { Text = title };
            item.CheckedChanged += (_, _) =>
            {
                if (!synchronizing) ChangeCanvasLabels(current => update(current, item.Checked));
            };
            menu.Items.Add(item);
            return item;
        }

        var names = AddToggle("Show Device Names", (current, value) => current with { DeviceNames = value });
        var hostnames = AddToggle("Show CLI Hostnames", (current, value) => current with { CliHostnames = value });
        var indicators = AddToggle("Show Link Indicators", (current, value) => current with { LinkIndicators = value });
        var cableTypes = AddToggle("Show Cable Type Labels", (current, value) => current with { CableTypes = value });
        var always = AddToggle("Show Interface Labels", (current, value) => current with
        {
            InterfaceLabels = value ? InterfaceLabelMode.Always : InterfaceLabelMode.Hidden
        });
        var hover = AddToggle("Show Interface Labels on Hover", (current, value) => current with
        {
            InterfaceLabels = value ? InterfaceLabelMode.Hover : InterfaceLabelMode.Hidden
        });
        synchronizeLabelMenu = preferences =>
        {
            synchronizing = true;
            try
            {
                names.Checked = preferences.DeviceNames;
                hostnames.Checked = preferences.CliHostnames;
                indicators.Checked = preferences.LinkIndicators;
                cableTypes.Checked = preferences.CableTypes;
                always.Checked = preferences.InterfaceLabels == InterfaceLabelMode.Always;
                hover.Checked = preferences.InterfaceLabels == InterfaceLabelMode.Hover;
            }
            finally { synchronizing = false; }
        };
        ApplyCanvasLabels(LoadCanvasPreferences());
    }

    private void ShowDesignerPreferences() => ShowTool("Designer Preferences", () =>
    {
        var initial = visibleLabelPreferences;
        var names = new CheckBox { Text = "Show device names", Checked = initial.DeviceNames };
        var hostnames = new CheckBox { Text = "Show CLI hostnames", Checked = initial.CliHostnames };
        var indicators = new CheckBox { Text = "Show link indicators", Checked = initial.LinkIndicators };
        var cableTypes = new CheckBox { Text = "Show cable type labels", Checked = initial.CableTypes };
        var interfaces = new DropDown
        {
            DataStore = new[] { "Hidden", "Always visible", "On cable hover" },
            SelectedIndex = (int)initial.InterfaceLabels
        };
        var window = new Form { Title = "Designer Preferences", ClientSize = new Size(390, 245) };
        var options = new DynamicLayout { Padding = 12, Spacing = new Size(6, 7) };
        options.Add(names);
        options.Add(hostnames);
        options.Add(indicators);
        options.Add(cableTypes);
        options.AddRow(new Label { Text = "Interface labels" }, interfaces);
        var apply = Button("Apply", () => Edit(() =>
        {
            UpdateCanvasPreferences(current => current with
            {
                DeviceNames = names.Checked == true,
                CliHostnames = hostnames.Checked == true,
                LinkIndicators = indicators.Checked == true,
                CableTypes = cableTypes.Checked == true,
                InterfaceLabels = (InterfaceLabelMode)Math.Max(0, interfaces.SelectedIndex)
            });
            ApplyCanvasLabels(LoadCanvasPreferences());
            window.Close();
        }));
        var content = new DynamicLayout { Padding = 10, Spacing = new Size(8, 8) };
        content.Add(new GroupBox { Text = "Canvas labels", Content = options }, yscale: true);
        content.AddRow(null, apply, Button("Cancel", window.Close));
        window.Content = content;
        return window;
    });
}
#endif
