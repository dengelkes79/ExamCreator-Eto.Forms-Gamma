#if !ETO_WPF
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Eto.Drawing;
using Eto.Forms;

namespace ExamCreator_Eto.Forms;

internal sealed partial class NetworkTopologyDesigner
{
    private Button undoLayout = null!;
    private Button redoLayout = null!;
    private readonly Stack<HistoryEdit> undoLayouts = new();
    private readonly Stack<HistoryEdit> redoLayouts = new();
    private JsonObject? previousLayout;
    private abstract record HistoryEdit;
    private sealed record LayoutEdit(JsonObject Layout) : HistoryEdit;
    private sealed record PasteEdit(JsonObject[] Devices, JsonObject[] Links, HashSet<string> PreviousSelection) : HistoryEdit;

    private sealed record DeleteEdit(PasteEdit Group, (int Index, JsonObject Rule)[] Rules) : HistoryEdit;

    private static Button ToolbarButton(string text, string help, string icon, Action action)
    {
        var button = FlatAction(text, action);
        button.ToolTip = help;
        var theme = Gtk.IconTheme.Default;
        string name = theme.HasIcon(icon) ? icon : icon + "-symbolic";
        if (icon == "media-playback-start")
        {
            const string artwork = """
                <svg xmlns="http://www.w3.org/2000/svg" width="20" height="20" viewBox="0 0 20 20">
                  <circle cx="10" cy="10" r="9" fill="#20a53c"/>
                  <path d="M7 4 L15 10 L7 16 Z" fill="white"/>
                </svg>
                """;
            using var pixels = new Gdk.Pixbuf(System.Text.Encoding.UTF8.GetBytes(artwork));
            button.Image = new Bitmap(pixels.SaveToBuffer("png"));
        }
        else if (theme.HasIcon(name))
        {
            using var pixels = theme.LoadIcon(name, 20, Gtk.IconLookupFlags.UseBuiltin);
            button.Image = new Bitmap(pixels.SaveToBuffer("png"));
        }
        else
        {
            string glyph = icon switch
            {
                "document-new" => "▯", "folder-open" => "▱", "document-save" => "▣",
                "document-print" => "▤", "edit-undo" => "↶", "edit-redo" => "↷",
                "input-mouse" => "↖", "edit-select-all" => "□", "zoom-fit-best" => "⤢",
                "insert-link" => "╱", "insert-text" => "A", "utilities-terminal" => ">_",
                "network-workgroup" => "⌘", "edit-paste" => "▤",
                _ => "•"
            };
            button.Text = text.Length == 0 ? glyph : glyph + " " + text;
        }
        button.ImageNextToText = true;

        return button;
    }

    private void SelectAllDevices()
    {
        if (chooseCable) return;
        SetTool(null, false);
        canvas.SelectDevices(Devices.Select(device => (string)device["Id"]!).ToHashSet());
        canvas.Focus();
    }

    private readonly Scrollable canvasViewport = new()
    {
        Border = BorderType.None, ExpandContentWidth = true, ExpandContentHeight = true
    };
    private readonly Label zoomLabel = new() { Text = "Zoom: 100%" };
    private float canvasZoom = 1;
    private bool fitCanvas;

    private ContextMenu CreateCanvasViewMenu()
    {
        var menu = new ContextMenu();
        void ActionItem(string title, Action action)
        {
            var item = new ButtonMenuItem { Text = title };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }
        void ToggleItem(string title, Action<bool> apply, bool initial = false)
        {
            var item = new CheckMenuItem { Text = title, Checked = initial };
            item.CheckedChanged += (_, _) => apply(item.Checked);
            menu.Items.Add(item);
        }
        ActionItem("Zoom In (Ctrl++)", () => ChangeCanvasZoom(.25f));
        ActionItem("Zoom Out (Ctrl+-)", () => ChangeCanvasZoom(-.25f));
        ActionItem("Reset Zoom (Ctrl+0)", ResetCanvasZoom);
        ActionItem("Fit to View (Ctrl+1)", FitCanvasToView);
        menu.Items.Add(new SeparatorMenuItem());
        var preferences = LoadCanvasPreferences();
        canvas.ShowGrid = preferences.ShowGrid;
        canvas.SnapToGrid = preferences.SnapToGrid;
        ToggleItem("Show Grid", value =>
        {
            canvas.ShowGrid = value;
            canvas.Invalidate();
            Edit(() => UpdateCanvasPreferences(current => current with { ShowGrid = value }));
        }, preferences.ShowGrid);
        ToggleItem("Snap to Grid (20 px)", value =>
        {
            canvas.SnapToGrid = value;
            Edit(() => UpdateCanvasPreferences(current => current with { SnapToGrid = value }));
        }, preferences.SnapToGrid);
        menu.Items.Add(new SeparatorMenuItem());
        AddCanvasLabelOptions(menu);
        ActionItem("Reset Interface Label Positions", ResetInterfaceLabelPositions);
        ToggleItem("Lock All Equipment", SetEquipmentLocked);
        menu.Items.Add(new SeparatorMenuItem());
        ActionItem("Reset to Default View", ResetDockLayout);
        ActionItem("Open All Consoles", OpenConsoleGrid);
        return menu;
    }

    private void ResetInterfaceLabelPositions() => Edit(() =>
    {
        if (!CanEditEquipment()) return;
        foreach (var link in Links)
            foreach (string key in TopologyDesignerCanvas.InterfaceOffsetKeys)
                if (link[key] != null) link[key] = 0f;
        canvas.Invalidate();
        RecordLayout();
    });

    private void SetEquipmentLocked(bool locked)
    {
        canvas.EquipmentLocked = locked;
        SetTool(null, false);
        if (locked) toolStatus.Text = "Equipment is locked.";
    }

    private bool CanEditEquipment()
    {
        if (!canvas.EquipmentLocked) return true;
        toolStatus.Text = "Unlock equipment to edit the topology.";
        return false;
    }

    private void ApplyCanvasZoom()
    {
        if (fitCanvas && canvasViewport.Width > 36 && canvasViewport.Height > 36)
            canvasZoom = Math.Min(3, canvas.FitZoom(new Size(canvasViewport.Width - 2, canvasViewport.Height - 2)));
        canvas.SetNavigationZoom(canvasZoom);
        zoomLabel.Text = $"Zoom: {canvasZoom * 100:0}%";
    }

    private void RestoreCanvasNavigation()
    {
        var preferences = LoadCanvasPreferences();
        canvasZoom = float.IsFinite(preferences.CanvasZoom) ? Math.Clamp(preferences.CanvasZoom, .25f, 3f) : 1f;
        fitCanvas = preferences.FitCanvas;
        RefreshCanvasBounds();

        var position = new Point(Math.Max(0, preferences.CanvasScrollX), Math.Max(0, preferences.CanvasScrollY));
        if (!fitCanvas && position != Point.Empty)
            Shown += (_, _) => Application.Instance.AsyncInvoke(() =>
            {
                // GTK applies scroll offsets only after the zoomed content has been allocated.
                if (!designerClosing && !canvasViewport.IsDisposed && !fitCanvas)
                    canvasViewport.ScrollPosition = position;
            });
        Closing += (_, e) =>
        {
            if (!e.Cancel && canvasViewport.Loaded && !canvasViewport.IsDisposed)
                SaveCanvasNavigation();
        };
    }

    private void SaveCanvasNavigation()
    {
        var position = canvasViewport.ScrollPosition;
        try
        {
            UpdateCanvasPreferences(current => current with
            {
                CanvasZoom = canvasZoom, FitCanvas = fitCanvas,
                CanvasScrollX = position.X, CanvasScrollY = position.Y
            });
        }
        catch (Exception error) when (error is System.IO.IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"Could not save canvas navigation: {error.Message}");
        }
    }

    private void RefreshCanvasBounds()
    {
        canvas.Fit();
        ApplyCanvasZoom();
    }

    private void SaveCanvasZoom() => Edit(() =>
        UpdateCanvasPreferences(current => current with { CanvasZoom = canvasZoom, FitCanvas = fitCanvas }));

    private void ChangeCanvasZoom(float step)
    {
        fitCanvas = false;
        canvasZoom = Math.Clamp(MathF.Round((canvasZoom + step) * 4) / 4, .25f, 3f);
        ApplyCanvasZoom();
        SaveCanvasZoom();
    }

    private void ResetCanvasZoom()
    {
        fitCanvas = false;
        canvasZoom = 1;
        RefreshCanvasBounds();
        SaveCanvasZoom();
    }

    private void FitCanvasToView()
    {
        fitCanvas = true;
        RefreshCanvasBounds();
        canvasViewport.ScrollPosition = Point.Empty;
        SaveCanvasZoom();
    }

    private bool HandleZoomShortcut(KeyEventArgs e)
    {
        if (e.Modifiers is not (Keys.Control or (Keys.Control | Keys.Shift))) return false;
        switch (e.Key)
        {
            case Keys.Equal or Keys.Add:
                ChangeCanvasZoom(.25f);
                break;
            case Keys.Minus or Keys.Subtract:
                ChangeCanvasZoom(-.25f);
                break;
            case Keys.D0 or Keys.Keypad0:
                ResetCanvasZoom();
                break;
            case Keys.D1 or Keys.Keypad1:
                FitCanvasToView();
                break;
            default:
                return false;
        }
        e.Handled = true;
        return true;
    }

    private void ConfigureLayoutHistory()
    {
        canvas.MouseUp += (_, _) => RecordLayout();
        undoLayout.ToolTip = "Undo (Ctrl+Z)";
        redoLayout.ToolTip = "Redo (Ctrl+Y or Ctrl+Shift+Z)";
        canvas.KeyDown += (_, e) =>
        {
            if (HandleZoomShortcut(e)) return;
            if (chooseCable) return;
            if (e.Modifiers == Keys.Control && e.Key == Keys.A)
            {
                e.Handled = true;
                SelectAllDevices();
                return;
            }
            if (e.Modifiers == Keys.Control && e.Key is Keys.C or Keys.X or Keys.V)
            {
                e.Handled = true;
                if (e.Key == Keys.C) CopyTopologySelection();
                else if (e.Key == Keys.X) DeleteSelectedDevices(cut: true);
                else PasteTopologySelection();
                return;
            }
            if (e.Key == Keys.Delete && e.Modifiers == Keys.None && canvas.SelectedTextLabel is { } label)
            {
                e.Handled = true;
                DeleteCanvasItem(label);
            }
            else if (e.Key == Keys.Delete && e.Modifiers == Keys.None &&
                canvas.SelectedDeviceId != null)
            {
                e.Handled = true;
                DeleteSelectedDevices();
            }
            else if (e.Key == Keys.Z && e.Modifiers == Keys.Control && undoLayout.Enabled)
            {
                e.Handled = true;
                undoLayout.PerformClick();
            }
            else if ((e.Key == Keys.Y && e.Modifiers == Keys.Control ||
                      e.Key == Keys.Z && e.Modifiers == (Keys.Control | Keys.Shift)) && redoLayout.Enabled)
            {
                e.Handled = true;
                redoLayout.PerformClick();
            }
        };
        ClearLayoutHistory();
    }

    private JsonObject CaptureLayout()
    {
        var points = new JsonObject();
        foreach (var device in Devices)
            points[(string)device["Id"]!] = new JsonArray(device["X"]?.DeepClone(), device["Y"]?.DeepClone(),
                device["NameOffsetX"]?.DeepClone(), device["NameOffsetY"]?.DeepClone());
        var interfaceOffsets = new JsonObject();
        foreach (var link in Links)
            interfaceOffsets[(string)link["Id"]!] = new JsonArray(TopologyDesignerCanvas.InterfaceOffsetKeys
                .Select(key => (JsonNode?)JsonValue.Create((float?)link[key] ?? 0)).ToArray());
        return new JsonObject
        {
            ["Positions"] = points,
            ["InterfaceOffsets"] = interfaceOffsets,
            ["DrawingShapes"] = working["DrawingShapes"]?.DeepClone(),
            ["CanvasLabels"] = working["CanvasLabels"]?.DeepClone()
        };
    }

    private void RecordLayout()
    {
        var current = CaptureLayout();
        if (previousLayout == null || JsonNode.DeepEquals(previousLayout, current)) return;
        undoLayouts.Push(new LayoutEdit(previousLayout));
        redoLayouts.Clear();
        previousLayout = current;
        RefreshHistoryButtons();
    }

    private void RestoreHistory(Stack<HistoryEdit> source, Stack<HistoryEdit> destination, bool undo) => Edit(() =>
    {
        if (chooseCable || !CanEditEquipment() || !source.TryPeek(out var entry)) return;
        HistoryEdit reverse;
        if (entry is PasteEdit paste)
        {
            if (undo) UndoGroupPaste(paste);
            else ApplyGroupPaste(paste);
            reverse = paste;
        }
        else if (entry is DeleteEdit deletion)
        {
            if (undo) RestoreDeletedDevices(deletion);
            else RemoveDeviceGroup(deletion.Group);
            reverse = deletion;
        }
        else
        {
            reverse = new LayoutEdit(CaptureLayout());
            RestoreLayout(((LayoutEdit)entry).Layout);
        }
        source.Pop();
        destination.Push(reverse);
        previousLayout = CaptureLayout();
        RefreshHistoryButtons();
    });

    private void RestoreLayout(JsonObject layout)
    {
        var positions = layout["Positions"]!.AsObject();
        foreach (var device in Devices)
        {
            if (positions[(string)device["Id"]!] is not JsonArray position) continue;
            device["X"] = position[0]?.DeepClone();
            device["Y"] = position[1]?.DeepClone();
            RestoreOffset("NameOffsetX", position[2]);
            RestoreOffset("NameOffsetY", position[3]);
            void RestoreOffset(string key, JsonNode? value)
            {
                if (value == null) device.Remove(key);
                else device[key] = value.DeepClone();
            }
        }
        foreach (var link in Links)
        {
            if (layout["InterfaceOffsets"]?[(string)link["Id"]!] is not JsonArray offsets) continue;
            for (int index = 0; index < TopologyDesignerCanvas.InterfaceOffsetKeys.Length; index++)
            {
                string key = TopologyDesignerCanvas.InterfaceOffsetKeys[index];
                if (link[key] != null || (float?)offsets[index] != 0) link[key] = offsets[index]?.DeepClone();
            }
        }
        working["DrawingShapes"] = layout["DrawingShapes"]?.DeepClone();
        working["CanvasLabels"] = layout["CanvasLabels"]?.DeepClone();
        RefreshTopology();
    }

    private void ClearLayoutHistory()
    {
        undoLayouts.Clear();
        redoLayouts.Clear();
        previousLayout = CaptureLayout();
        RefreshHistoryButtons();
    }

    private void RefreshHistoryButtons()
    {
        undoLayout.Enabled = undoLayouts.Count > 0;
        redoLayout.Enabled = redoLayouts.Count > 0;
    }

    private void NewTopology() => Edit(() =>
    {
        if (Devices.Length > 0 && MessageBox.Show(this, "Replace the current topology with a blank canvas?",
                "New Topology", MessageBoxButtons.YesNo) != DialogResult.Yes) return;
        CloseConsoles();
        RunLab("DisconnectAdapters");
        lab = null;
        canvas.ClearRuntimeState();
        working = new JsonObject { ["Devices"] = new JsonArray(), ["Links"] = new JsonArray() };
        SetTool(null, false);
        RefreshTopology();
        ClearLayoutHistory();
        RefreshCanvasBounds();
    });

    private void PrintTopology() => Edit(() =>
    {
        if (canvas.ControlObject is not Gtk.Widget widget) return;
        using var surface = new Cairo.ImageSurface(Cairo.Format.Argb32, widget.AllocatedWidth, widget.AllocatedHeight);
        using (var graphics = new Cairo.Context(surface)) widget.Draw(graphics);
        using var print = new Gtk.PrintOperation { JobName = "Network Topology", NPages = 1 };
        print.DrawPage += (_, args) =>
        {
            var page = args.Context;
            using var graphics = page.CairoContext;
            double scale = Math.Min(page.Width / surface.Width, page.Height / surface.Height);
            graphics.Translate((page.Width - scale * surface.Width) / 2, (page.Height - scale * surface.Height) / 2);
            graphics.Scale(scale, scale);
            graphics.SetSourceSurface(surface, 0, 0);
            graphics.Paint();
        };
        print.Run(Gtk.PrintOperationAction.PrintDialog, (Gtk.Window)ControlObject);
    });
}
#endif
