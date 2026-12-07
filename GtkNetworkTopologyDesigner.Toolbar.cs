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
    private readonly Stack<JsonObject> undoLayouts = new();
    private readonly Stack<JsonObject> redoLayouts = new();
    private JsonObject? previousLayout;

    private static Button ToolbarButton(string text, string help, string icon, Action action)
    {
        var button = FlatAction(text, action);
        button.ToolTip = help;
        var theme = Gtk.IconTheme.Default;
        string name = theme.HasIcon(icon) ? icon : icon + "-symbolic";
        if (icon is "media-playback-start" or "media-playback-pause" or "media-playback-stop")
        {
            var image = new Bitmap(20, 20, PixelFormat.Format32bppRgba);
            using var graphics = new Graphics(image);
            var ink = Color.FromArgb(29, 35, 42);
            if (icon == "media-playback-start")
            {
                if (text.Length > 0)
                {
                    graphics.FillEllipse(Color.FromArgb(32, 165, 60), 1, 1, 18, 18);
                    ink = Colors.White;
                }
                graphics.FillPolygon(ink, new[] { new PointF(7, 4), new PointF(15, 10), new PointF(7, 16) });
            }
            else if (icon == "media-playback-pause")
            {
                graphics.FillRectangle(ink, 5, 4, 3, 12);
                graphics.FillRectangle(ink, 12, 4, 3, 12);
            }
            else graphics.FillRectangle(ink, 5, 5, 10, 10);
            button.Image = image;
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
            var image = new Bitmap(20, 20, PixelFormat.Format32bppRgba);
            using var graphics = new Graphics(image);
            using var font = SystemFonts.Bold(12);
            var size = graphics.MeasureString(font, glyph);
            graphics.DrawText(font, Color.FromArgb(32, 40, 50), (20 - size.Width) / 2, (20 - size.Height) / 2, glyph);
            button.Image = image;
        }
        button.ImageNextToText = true;

        return button;
    }

    private void ConfigureLayoutHistory()
    {
        canvas.MouseUp += (_, _) => RecordLayout();
        undoLayout.ToolTip = "Undo layout edit (Ctrl+Z)";
        redoLayout.ToolTip = "Redo layout edit (Ctrl+Y or Ctrl+Shift+Z)";
        canvas.KeyDown += (_, e) =>
        {
            if (chooseCable) return;
            if (e.Key == Keys.Delete && e.Modifiers == Keys.None &&
                Devices.FirstOrDefault(device => (string?)device["Id"] == canvas.SelectedDeviceId) is { } selectedDevice)
            {
                e.Handled = true;
                DeleteCanvasItem(selectedDevice);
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
            points[(string)device["Id"]!] = new JsonArray(device["X"]?.DeepClone(), device["Y"]?.DeepClone());
        return new JsonObject
        {
            ["Positions"] = points,
            ["DrawingShapes"] = working["DrawingShapes"]?.DeepClone(),
            ["CanvasLabels"] = working["CanvasLabels"]?.DeepClone()
        };
    }

    private void RecordLayout()
    {
        var current = CaptureLayout();
        if (previousLayout == null || JsonNode.DeepEquals(previousLayout, current)) return;
        undoLayouts.Push(previousLayout);
        redoLayouts.Clear();
        previousLayout = current;
        RefreshHistoryButtons();
    }

    private void RestoreLayout(Stack<JsonObject> source, Stack<JsonObject> destination)
    {
        if (chooseCable) return;
        if (!source.TryPop(out var layout)) return;
        destination.Push(CaptureLayout());
        var positions = layout["Positions"]!.AsObject();
        foreach (var device in Devices)
        {
            if (positions[(string)device["Id"]!] is not JsonArray position) continue;
            device["X"] = position[0]?.DeepClone();
            device["Y"] = position[1]?.DeepClone();
        }
        working["DrawingShapes"] = layout["DrawingShapes"]?.DeepClone();
        working["CanvasLabels"] = layout["CanvasLabels"]?.DeepClone();
        RefreshTopology();
        previousLayout = CaptureLayout();
        RefreshHistoryButtons();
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
        canvas.Fit();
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
