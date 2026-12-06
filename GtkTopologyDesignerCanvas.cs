#if !ETO_WPF
using System;

using System.Linq;
using System.Text.Json.Nodes;
using Eto.Drawing;
using Eto.Forms;

namespace ExamCreator_Eto.Forms;

internal sealed class TopologyDesignerCanvas : Drawable
{
    private readonly Color ink = Color.FromArgb(34, 65, 78);
    private readonly Color accent = Color.FromArgb(38, 111, 171);
    private readonly Color selectedColor = Color.FromArgb(222, 237, 249);
    private JsonObject[] devices = [];
    private JsonObject[] links = [];
    internal JsonObject[] TextLabels { get; set; } = [];
    internal JsonObject[] Shapes { get; set; } = [];
    internal string? ShapeTool { get; set; }
    private PointF? shapeStart;
    private PointF shapeEnd;
    internal event Action<string, PointF, PointF>? ShapePlaced;
    private JsonObject? selected;
    private PointF? dragOffset;
    private PointF? pressedAt;
    private bool dragged;
    private RectangleF world = new(0, 0, 1000, 650);

    internal string? DraggedComponent { get; set; }
    internal event Action<PointF>? PlaceDevice;
    internal event Action<string, PointF>? ComponentDropped;
    internal event Action<string>? DeviceClicked;
    internal event Action<string>? DeviceActivated;
    internal event Action<PointF>? CanvasClicked;
    internal bool CableMode { get; set; }
    internal bool ReadOnly { get; set; }
    internal System.Collections.Generic.IReadOnlyDictionary<string, bool>? LinkStates { get; set; }
    internal event Action? SelectionChanged;
    internal string? SelectedDeviceId => (string?)selected?["Id"];
    internal bool PlacementMode { get; set; }

    private readonly System.Collections.Generic.Dictionary<string, Bitmap> icons = new(StringComparer.Ordinal);
    private Func<string, byte[]?>? getArtwork;

    internal void SetArtworkProvider(Type authoring)
    {
        var method = authoring.GetMethod("ComponentArtwork")!;
        getArtwork = kind => (byte[]?)method.Invoke(null, new object[] { kind });
    }

    internal Bitmap? ComponentIcon(string? kind)
    {
        if (kind == null) return null;
        if (icons.TryGetValue(kind, out var cached)) return cached;
        Bitmap image;
        if (getArtwork?.Invoke(kind) is { } bytes)
        {
            using var stream = new System.IO.MemoryStream(bytes);
            image = new Bitmap(stream);
        }
        else
        {
            // Alpha uses this equipment outline when a component has no bitmap.
            image = new Bitmap(48, 48, PixelFormat.Format32bppRgba);
            using var graphics = new Graphics(image);
            using var outline = new Pen(Color.FromArgb(56, 79, 110), 2);
            graphics.FillRectangle(Color.FromArgb(213, 232, 250), 11, 5, 26, 38);
            graphics.DrawRectangle(outline, 11, 5, 26, 38);
            foreach (int y in new[] { 14, 25, 36 }) graphics.DrawLine(outline, 15, y, 33, y);
        }
        icons[kind] = image;
        return image;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            foreach (var icon in icons.Values) icon.Dispose();
        base.Dispose(disposing);
    }
    internal TopologyDesignerCanvas()
    {
        BackgroundColor = Color.FromArgb(216, 217, 219);
        Paint += (_, e) => DrawTopology(e.Graphics);
        if (ControlObject is Gtk.Widget native)
        {
            Gtk.Drag.DestSet(native, Gtk.DestDefaults.All,
                new[] { new Gtk.TargetEntry("UTF8_STRING", (Gtk.TargetFlags)0, 0) }, Gdk.DragAction.Copy);
            native.DragDataReceived += (_, e) =>
            {
                if (ReadOnly || DraggedComponent is not { } kind || e.SelectionData.Text != kind) return;
                ComponentDropped?.Invoke(kind, ToWorld(new PointF(e.X, e.Y)));
            };
        }
        MouseDown += (_, e) =>
        {
            if (!e.Buttons.HasFlag(MouseButtons.Primary)) return;
            PointF position = ToWorld(e.Location);
            pressedAt = null;
            dragged = false;
            if (ShapeTool != null)
            {
                shapeStart = shapeEnd = ToWorld(e.Location);
                return;
            }
            if (PlacementMode)
            {
                PlaceDevice?.Invoke(position);
                return;
            }

            selected = devices.Reverse().FirstOrDefault(device =>
            {
                var center = ToScreen(DevicePosition(device));
                return Math.Abs(center.X - e.Location.X) < 31 && Math.Abs(center.Y - e.Location.Y) < 27;
            });
            dragOffset = null;
            if (selected != null)
            {
                var center = DevicePosition(selected);
                dragOffset = new PointF(position.X - center.X, position.Y - center.Y);
                if (CableMode)
                    DeviceClicked?.Invoke((string)selected["Id"]!);
                else
                    pressedAt = e.Location;
            }
            SelectionChanged?.Invoke();
            if (selected == null && !CableMode) CanvasClicked?.Invoke(position);
            Invalidate();
        };
        MouseMove += (_, e) =>
        {
            if (shapeStart.HasValue && e.Buttons.HasFlag(MouseButtons.Primary))
            {
                shapeEnd = ToWorld(e.Location);
                Invalidate();
                return;
            }
            if (!e.Buttons.HasFlag(MouseButtons.Primary))
            {
                dragOffset = null;
                return;
            }
            if (selected == null || dragOffset is not { } offset || pressedAt is not { } down) return;
            if (!dragged && Math.Abs(e.Location.X - down.X) + Math.Abs(e.Location.Y - down.Y) < 5) return;
            dragged = true;
            if (ReadOnly) return;
            var position = ToWorld(e.Location);
            SetLocation(selected, new PointF(
                Math.Clamp(position.X - offset.X, world.Left, world.Right),
                Math.Clamp(position.Y - offset.Y, world.Top, world.Bottom)));
            Invalidate();
        };
        MouseUp += (_, _) =>
        {
            if (ShapeTool is { } kind && shapeStart is { } first)
            {
                shapeStart = null;
                ShapePlaced?.Invoke(kind, first, shapeEnd);
                Invalidate();
                return;
            }
            bool activate = pressedAt.HasValue && !dragged && SelectedDeviceId != null;
            dragOffset = null;
            pressedAt = null;
            if (activate && SelectedDeviceId is { } id) DeviceActivated?.Invoke(id);
        };
        SizeChanged += (_, _) => Invalidate();
    }

    internal static void SetLocation(JsonObject device, PointF point)
    {
        device["X"] = point.X;
        device["Y"] = point.Y;
    }

    internal void SetTopology(JsonObject[] nodes, JsonObject[] cables)
    {
        string? selectedId = SelectedDeviceId;
        devices = nodes;
        links = cables;
        selected = devices.FirstOrDefault(node => selectedId != null && (string?)node["Id"] == selectedId);
        Invalidate();
    }

    internal void SelectDevice(string id)
    {
        selected = devices.FirstOrDefault(device => (string?)device["Id"] == id);
        SelectionChanged?.Invoke();
        Invalidate();
    }

    internal void Fit()
    {
        if (devices.Length == 0)
        {
            world = new RectangleF(0, 0, 1000, 650);
        }
        else
        {
            var points = devices.Select(DevicePosition).ToArray();
            float left = points.Min(p => p.X), right = points.Max(p => p.X);
            float top = points.Min(p => p.Y), bottom = points.Max(p => p.Y);
            world = new RectangleF(left - 70, top - 65, Math.Max(550, right - left + 140), Math.Max(370, bottom - top + 130));
            world.X = (left + right - world.Width) / 2;
            world.Y = (top + bottom - world.Height) / 2;
        }
        Invalidate();
    }

    private static PointF DevicePosition(JsonObject device) => new((float?)device["X"] ?? 0, (float?)device["Y"] ?? 0);
    private float Scale => Math.Max(.05f, Math.Min((Width - 36f) / world.Width, (Height - 36f) / world.Height));
    private PointF Offset => new((Width - world.Width * Scale) / 2, (Height - world.Height * Scale) / 2);
    private PointF ToScreen(PointF point) =>
        new((point.X - world.X) * Scale + Offset.X, (point.Y - world.Y) * Scale + Offset.Y);
    private PointF ToWorld(PointF point) =>
        new((point.X - Offset.X) / Scale + world.X, (point.Y - Offset.Y) / Scale + world.Y);

    private void DrawShape(Graphics g, string kind, PointF a, PointF b)
    {
        using var stroke = new Pen(accent, 2);
        var bounds = new RectangleF(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y),
            Math.Abs(a.X - b.X), Math.Abs(a.Y - b.Y));
        if (kind == "Line") g.DrawLine(stroke, a, b);
        else if (kind is "Ellipse" or "Circle") g.DrawEllipse(stroke, bounds);
        else g.DrawRectangle(stroke, bounds);
    }

    private void DrawTopology(Graphics g)
    {
        using var border = new Pen(Color.FromArgb(123, 130, 139));
        g.DrawRectangle(border, 0, 0, Width - 1, Height - 1);
        if (devices.Length == 0 && Shapes.Length == 0 && TextLabels.Length == 0 && shapeStart == null)
        {
            g.DrawText(SystemFonts.Default(), ink, 24, 24, "Drag a component here, or select it and click the canvas.");
            return;
        }
        foreach (var shape in Shapes)
        {
            PointF first = new((float?)shape["X1"] ?? 0, (float?)shape["Y1"] ?? 0);
            PointF last = new((float?)shape["X2"] ?? 0, (float?)shape["Y2"] ?? 0);
            DrawShape(g, (string?)shape["Kind"] ?? "Rectangle", ToScreen(first), ToScreen(last));
        }
        if (ShapeTool is { } drawing && shapeStart is { } start)
            DrawShape(g, drawing, ToScreen(start), ToScreen(shapeEnd));
        var positions = devices.ToDictionary(device => (string)device["Id"]!, device => ToScreen(DevicePosition(device)));
        foreach (var link in links)
        {
            if (!positions.TryGetValue((string)link["FromId"]!, out var from) ||
                !positions.TryGetValue((string)link["ToId"]!, out var to)) continue;
            using var cable = new Pen(ink, 2);
            g.DrawLine(cable, from, to);
            if (LinkStates?.TryGetValue((string?)link["Id"] ?? "", out bool up) == true)
            {
                var light = up ? Color.FromArgb(39, 145, 75) : Color.FromArgb(194, 63, 57);
                float distance = Math.Max(1, MathF.Sqrt(MathF.Pow(to.X - from.X, 2) + MathF.Pow(to.Y - from.Y, 2)));
                foreach (float fraction in new[] { Math.Min(.4f, 29 / distance), Math.Max(.6f, 1 - 29 / distance) })
                {
                    float x = from.X + (to.X - from.X) * fraction;
                    float y = from.Y + (to.Y - from.Y) * fraction;
                    g.FillEllipse(light, x - 4, y - 4, 8, 8);
                }
            }
        }

        foreach (var label in TextLabels)
        {
            var point = ToScreen(DevicePosition(label));
            g.DrawText(SystemFonts.Default(), ink, point.X, point.Y, (string?)label["Text"] ?? "");
        }
        foreach (var device in devices)
        {
            var point = positions[(string)device["Id"]!];
            var kind = ((string?)device["Kind"], (string?)device["ComponentModel"]) switch
            {
                ("Layer3Switch", "CiscoNexus") => "NexusSwitch",
                ("Layer3Switch", "Cisco3650") => "Catalyst3650",
                ("Switch", "Cisco2960") => "Catalyst2960",
                ("Router", "Cisco2811" or "Cisco2911") => (string?)device["ComponentModel"],
                var pair => pair.Item1
            };
            float x = point.X, y = point.Y;
            if (ReferenceEquals(device, selected)) g.FillRectangle(selectedColor, x - 27, y - 22, 54, 44);
            if (ComponentIcon(kind) is { } image)
                g.DrawImage(image, x - 26, y - 26, 52, 52);
            else
            {
                g.FillRectangle(accent, x - 17, y - 11, 34, 22);
                g.DrawText(SystemFonts.Bold(), Colors.White, x - 5, y - 9, "?");
            }
            string name = (string?)device["Name"] ?? "";
            var font = SystemFonts.Bold();
            g.DrawText(font, ink, x - g.MeasureString(font, name).Width / 2, y + 23, name);
        }
    }
}
#endif

