#if !ETO_WPF
using System;
using System.Collections.Generic;

using System.Linq;
using System.Text.Json.Nodes;
using Eto.Drawing;
using Eto.Forms;

namespace ExamCreator_Eto.Forms;

internal sealed class TopologyDesignerCanvas : Drawable
{
    private readonly Color ink = Color.FromArgb(34, 65, 78);
    private readonly Color accent = Color.FromArgb(38, 111, 171);
    private readonly Font deviceFont = new(SystemFont.Bold, 12);
    private readonly Font powerBadgeFont = new(SystemFont.Bold, 9);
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
    internal event Action<string, PointF>? DeviceContextRequested;
    internal event Action<PointF>? CanvasClicked;
    internal bool CableMode { get; set; }
    private string? cablePreviewSource;
    private PointF? cablePreviewPointer;
    internal bool DeleteMode { get; set; }
    internal bool LabelMode { get; set; }
    internal event Action<JsonObject>? DeleteItem;
    internal event Action<JsonObject>? EditLabel;
    internal bool ReadOnly { get; set; }
    internal IReadOnlyDictionary<string, bool>? LinkStates { get; private set; }
    internal IReadOnlyDictionary<string, string> PowerStates { get; private set; } = new Dictionary<string, string>();
    private IReadOnlyDictionary<string, string?> hostnames = new Dictionary<string, string?>();
    private bool paintFailed;
    internal event Action<Exception>? DrawFailed;

    internal bool UpdateRuntimeState(IReadOnlyDictionary<string, bool>? links, IReadOnlyDictionary<string, string> power,
        IReadOnlyDictionary<string, string?> currentHostnames)
    {
        bool labelsChanged = !SameState(PowerStates, power) || !SameState(hostnames, currentHostnames);
        if (!labelsChanged && SameState(LinkStates, links)) return false;
        LinkStates = links;
        PowerStates = power;
        hostnames = currentHostnames;
        Invalidate();
        return labelsChanged;
    }

    internal void ClearRuntimeState() => UpdateRuntimeState(null, new Dictionary<string, string>(), new Dictionary<string, string?>());

    internal string? DeviceHostname(JsonObject device)
    {
        if (!GtkNetworkDeviceConsole.HasTopologyHostname((string?)device["Kind"])) return null;
        return hostnames.GetValueOrDefault((string)device["Id"]!) ?? (string?)device["Cli"]?["Hostname"];
    }

    private static bool SameState<T>(IReadOnlyDictionary<string, T>? old, IReadOnlyDictionary<string, T>? current) =>
        ReferenceEquals(old, current) || old != null && current != null && old.Count == current.Count &&
        old.All(item => current.TryGetValue(item.Key, out var value) && EqualityComparer<T>.Default.Equals(item.Value, value));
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
        {
            foreach (var icon in icons.Values) icon.Dispose();
            deviceFont.Dispose();
            powerBadgeFont.Dispose();
        }
        base.Dispose(disposing);
    }
    internal TopologyDesignerCanvas()
    {
        BackgroundColor = Color.FromArgb(216, 217, 219);
        Paint += (_, e) =>
        {
            if (paintFailed) return;
            try { DrawTopology(e.Graphics); }
            catch (Exception error)
            {
                paintFailed = true;
                Console.Error.WriteLine($"GTK topology canvas failed: {error}");
                DrawFailed?.Invoke(error);
            }
        };
        if (ControlObject is Gtk.Widget native)
        {
            native.CanFocus = true;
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
            if (!ReadOnly && e.Buttons is MouseButtons.Primary or MouseButtons.Alternate) Focus();
            if (!CableMode && e.Buttons == MouseButtons.Alternate && DeviceContextRequested != null && HitDevice(e.Location) is { } target)
            {
                string id = (string)target["Id"]!;
                SelectDevice(id);
                e.Handled = true;
                DeviceContextRequested.Invoke(id, e.Location);
                return;
            }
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

            if (LabelMode && HitLabel(e.Location) is { } label)
            {
                EditLabel?.Invoke(label);
                return;
            }
            if (DeleteMode)
            {
                var item = HitLabel(e.Location) ?? HitDevice(e.Location) ?? links.Reverse().FirstOrDefault(link =>
                    TryLinkPoints(link, out var from, out var to) && NearLine(e.Location, from, to))
                    ?? Shapes.Reverse().FirstOrDefault(shape =>
                    {
                        var a = ToScreen(ShapePoint(shape, "1"));
                        var b = ToScreen(ShapePoint(shape, "2"));
                        return (string?)shape["Kind"] == "Line" ? NearLine(e.Location, a, b) :
                            e.Location.X >= Math.Min(a.X, b.X) && e.Location.X <= Math.Max(a.X, b.X) &&
                            e.Location.Y >= Math.Min(a.Y, b.Y) && e.Location.Y <= Math.Max(a.Y, b.Y);
                    });
                if (item != null) DeleteItem?.Invoke(item);
                return;
            }
            selected = HitDevice(e.Location);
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
            if (cablePreviewSource != null)
            {
                cablePreviewPointer = e.Location;
                Invalidate();
            }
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

    internal void SetCablePreviewSource(string? id)
    {
        cablePreviewSource = id;
        cablePreviewPointer = null;
        Invalidate();
    }

    internal static void SetLocation(JsonObject device, PointF point)
    {
        device["X"] = point.X;
        device["Y"] = point.Y;
    }

    internal void SetTopology(JsonObject[] nodes, JsonObject[] cables)
    {
        string? selectedId = SelectedDeviceId;
        paintFailed = false;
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
        var points = devices.Select(DevicePosition).Concat(TextLabels.Select(DevicePosition))
            .Concat(Shapes.SelectMany(shape => new[] { ShapePoint(shape, "1"), ShapePoint(shape, "2") })).ToArray();
        if (points.Length == 0)
        {
            world = new RectangleF(0, 0, 1000, 650);
        }
        else
        {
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

    private JsonObject? HitDevice(PointF point) => devices.Reverse().FirstOrDefault(device =>
    {
        var center = ToScreen(DevicePosition(device));
        return Math.Abs(center.X - point.X) < 31 && Math.Abs(center.Y - point.Y) < 27;
    });

    private JsonObject? HitLabel(PointF point) => TextLabels.Reverse().FirstOrDefault(label =>
    {
        var origin = ToScreen(DevicePosition(label));
        string[] lines = LabelLines((string?)label["Text"] ?? "");
        using var font = LabelFont(label);
        float width = lines.Max(line => font.MeasureString(line).Width);
        return point.X >= origin.X && point.X <= origin.X + width &&
            point.Y >= origin.Y && point.Y <= origin.Y + lines.Length * font.LineHeight;
    });

    private Font LabelFont(JsonObject label) =>
        new(SystemFont.Default, Math.Clamp(((float?)label["FontSize"] ?? 16) * Scale, 8, 72));

    private static string[] LabelLines(string text) => text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
    private static PointF ShapePoint(JsonObject shape, string suffix) =>
        new((float?)shape["X" + suffix] ?? 0, (float?)shape["Y" + suffix] ?? 0);

    private bool TryLinkPoints(JsonObject link, out PointF from, out PointF to)
    {
        var left = devices.FirstOrDefault(device => (string?)device["Id"] == (string?)link["FromId"]);
        var right = devices.FirstOrDefault(device => (string?)device["Id"] == (string?)link["ToId"]);
        from = left == null ? default : ToScreen(DevicePosition(left));
        to = right == null ? default : ToScreen(DevicePosition(right));
        return left != null && right != null;
    }

    private static bool NearLine(PointF point, PointF a, PointF b)
    {
        float dx = b.X - a.X, dy = b.Y - a.Y;
        float t = Math.Clamp(((point.X - a.X) * dx + (point.Y - a.Y) * dy) / Math.Max(1, dx * dx + dy * dy), 0, 1);
        return MathF.Abs(point.X - a.X - t * dx) < 5 && MathF.Abs(point.Y - a.Y - t * dy) < 5;
    }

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
        if (cablePreviewSource is { } source && cablePreviewPointer is { } pointer && positions.TryGetValue(source, out var origin))
        {
            using var preview = new Pen(accent, 1.5f) { DashStyle = DashStyles.Dash };
            g.DrawLine(preview, origin, pointer);
        }
        foreach (var link in links)
        {
            if (!positions.TryGetValue((string)link["FromId"]!, out var from) ||
                !positions.TryGetValue((string)link["ToId"]!, out var to)) continue;
            using var cable = new Pen(ink, 3);
            var caption = (string?)link["Label"];
            if (!string.IsNullOrWhiteSpace(caption) && caption is not ("Ethernet" or "Serial"))
            {
                float x = (from.X + to.X) / 2 + ((float?)link["LabelOffsetX"] ?? 0) * Scale;
                float y = (from.Y + to.Y) / 2 + ((float?)link["LabelOffsetY"] ?? 0) * Scale;
                using var captionFont = new Font(SystemFont.Default, 10);
                foreach (var line in LabelLines(caption))
                {
                    g.DrawText(captionFont, ink, x, y + 8, line);
                    y += captionFont.LineHeight;
                }
            }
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
            using var font = LabelFont(label);
            float y = point.Y;
            foreach (var line in LabelLines((string?)label["Text"] ?? ""))
            {
                g.DrawText(font, ink, point.X, y, line);
                y += font.LineHeight;
            }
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
                g.DrawText(deviceFont, Colors.White, x - 5, y - 9, "?");
            }
            string name = (string?)device["Name"] ?? "";
            if (PowerStates.TryGetValue((string)device["Id"]!, out string? power))
            {
                var color = power switch
                {
                    "On" => Color.FromArgb(29, 111, 54),
                    "Off" => Color.FromArgb(161, 39, 45),
                    _ => Color.FromArgb(144, 86, 0)
                };
                var size = g.MeasureString(powerBadgeFont, power);
                float left = x - (size.Width + 12) / 2, top = y - 39;
                g.FillRectangle(color, left, top, size.Width + 12, size.Height + 3);
                g.DrawText(powerBadgeFont, Colors.White, left + 6, top + 1, power);
            }
            float labelX = x + ((float?)device["NameOffsetX"] ?? 0) * Scale;
            float labelY = y + 23 + ((float?)device["NameOffsetY"] ?? 0) * Scale;
            var nameSize = g.MeasureString(deviceFont, name);
            g.DrawText(deviceFont, ink, labelX - nameSize.Width / 2, labelY, name);
            if (DeviceHostname(device) is { Length: > 0 } hostname)
            {
                string cliLabel = "CLI: " + hostname;
                g.DrawText(deviceFont, ink, labelX - g.MeasureString(deviceFont, cliLabel).Width / 2,
                    labelY + nameSize.Height, cliLabel);
            }
        }
    }
}
#endif

