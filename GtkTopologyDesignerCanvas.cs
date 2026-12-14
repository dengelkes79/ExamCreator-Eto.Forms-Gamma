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
    private readonly Font interfaceFont = new(SystemFont.Default, 10);
    private sealed record InterfaceLabel(JsonObject Link, string End, string Text, RectangleF Bounds);
    private (InterfaceLabel Label, PointF Pointer, PointF Offset)? interfaceDrag;
    internal bool ShowDeviceNames { get; set; } = true;
    internal bool ShowCliHostnames { get; set; } = true;
    internal bool ShowLinkIndicators { get; set; } = true;
    internal bool ShowCableTypeLabels { get; set; }
    internal bool InterfaceLabelsVisible { get; private set; }
    private bool interfaceLabelsOnHover;
    private JsonObject? hoveredCable;
    internal static readonly string[] InterfaceOffsetKeys = ["FromOffsetX", "FromOffsetY", "ToOffsetX", "ToOffsetY"];

    internal void ShowInterfaceLabels(bool visible)
    {
        InterfaceLabelsVisible = visible;
        if (!visible) interfaceDrag = null;
        Invalidate();
    }

    internal void ShowInterfaceLabelsOnHover(bool enabled)
    {
        interfaceLabelsOnHover = enabled;
        hoveredCable = null;
        Invalidate();
    }

    private void SetHoveredCable(JsonObject? link)
    {
        if (ReferenceEquals(hoveredCable, link)) return;
        hoveredCable = link;
        Invalidate();
    }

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
    private JsonObject? selectedText;
    private (JsonObject Item, PointF Pointer, PointF Origin, bool Caption)? textDrag;
    internal JsonObject? SelectedTextLabel => selectedText != null && TextLabels.Contains(selectedText) ? selectedText : null;
    private readonly HashSet<JsonObject> selectedDevices = new();
    private (JsonObject Device, PointF Position)[] dragOrigins = [];
    private PointF? boxStart;
    private PointF boxEnd;
    private PointF? pressedAt;
    private PointF dragAnchor;
    private bool dragged;
    private RectangleF world = new(0, 0, 1000, 650);

    internal string? DraggedComponent { get; set; }
    internal event Action<PointF>? PlaceDevice;
    internal event Action<string, PointF>? ComponentDropped;
    internal event Action<string>? DeviceClicked;
    internal event Action<string>? DeviceActivated;
    internal event Action<string, PointF>? DeviceContextRequested;
    internal event Action<string, PointF>? LinkContextRequested;
    internal event Action<PointF>? CanvasClicked;
    internal bool CableMode { get; set; }
    private string? cablePreviewSource;
    private PointF? cablePreviewPointer;
    internal bool DeleteMode { get; set; }
    internal bool LabelMode { get; set; }
    internal event Action<JsonObject>? DeleteItem;
    internal event Action<JsonObject>? EditLabel;
    internal bool ReadOnly { get; set; }
    internal bool EquipmentLocked { get; set; }
    internal bool ShowGrid { get; set; }
    internal bool SnapToGrid { get; set; }
    private const float GridSpacing = 20;

    internal PointF SnapPosition(PointF point) => SnapToGrid
        ? new PointF(Snap(point.X), Snap(point.Y)) : point;

    private static float Snap(float coordinate) => MathF.Round(coordinate / GridSpacing) * GridSpacing;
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
            interfaceFont.Dispose();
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
            try { DrawTopology(e.Graphics, e.ClipRectangle); }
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
                if (ReadOnly || EquipmentLocked || DraggedComponent is not { } kind || e.SelectionData.Text != kind) return;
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
            if (!ReadOnly && !CableMode && e.Buttons == MouseButtons.Alternate && HitLink(e.Location) is { } cable)
            {
                e.Handled = true;
                LinkContextRequested?.Invoke((string)cable["Id"]!, e.Location);
                return;
            }
            if (!e.Buttons.HasFlag(MouseButtons.Primary)) return;
            PointF position = ToWorld(e.Location);
            interfaceDrag = null;
            textDrag = null;
            selectedText = null;
            pressedAt = null;
            dragged = false;
            if (ShapeTool == "Text Box" && HitLabel(e.Location) is { } box && TextBoxSize(box) != null)
            {
                EditLabel?.Invoke(box);
                return;
            }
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
                var item = HitLabel(e.Location) ?? HitDevice(e.Location) ?? HitLink(e.Location)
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
            if (!ReadOnly && !CableMode && !LabelMode)
            {
                if (HitLabel(e.Location) is { } annotation)
                {
                    BeginTextDrag(annotation, position, caption: false);
                    e.Handled = true;
                    return;
                }
                if (!EquipmentLocked && HitDeviceCaption(e.Location) is { } device)
                {
                    BeginTextDrag(device, position, caption: true);
                    e.Handled = true;
                    return;
                }
            }
            if (!ReadOnly && !EquipmentLocked && !CableMode && !LabelMode &&
                HitInterfaceLabel(e.Location) is { } endpointLabel)
            {
                interfaceDrag = (endpointLabel, position, InterfaceOffset(endpointLabel.Link, endpointLabel.End));
                e.Handled = true;
                return;
            }
            var hit = HitDevice(e.Location);
            dragOrigins = [];
            boxStart = null;
            if (hit == null ? !e.Modifiers.HasFlag(Keys.Shift) || CableMode || LabelMode :
                CableMode || !selectedDevices.Contains(hit))
            {
                selectedDevices.Clear();
                if (hit != null) selectedDevices.Add(hit);
            }
            selected = hit;
            if (hit != null)
            {
                if (CableMode) DeviceClicked?.Invoke((string)hit["Id"]!);
                else
                {
                    pressedAt = e.Location;
                    dragAnchor = DevicePosition(hit);
                    dragOrigins = selectedDevices.Select(device => (device, DevicePosition(device))).ToArray();
                }
            }
            else if (!CableMode)
            {
                if (LabelMode) CanvasClicked?.Invoke(position);
                else if (!ReadOnly) boxStart = boxEnd = e.Location;
            }
            SelectionChanged?.Invoke();
            Invalidate();
        };
        MouseLeave += (_, _) => SetHoveredCable(null);
        MouseMove += (_, e) =>
        {
            if (interfaceLabelsOnHover && !InterfaceLabelsVisible && !e.Buttons.HasFlag(MouseButtons.Primary))
                SetHoveredCable(CableMode || DeleteMode || HitDevice(e.Location) != null ? null : HitLink(e.Location));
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
            if (!e.Buttons.HasFlag(MouseButtons.Primary)) return;
            if (textDrag is { } annotationDrag)
            {
                if (!EquipmentLocked)
                {
                    var pointer = ToWorld(e.Location);
                    var initialPosition = annotationDrag.Origin;
                    var next = new PointF(initialPosition.X + pointer.X - annotationDrag.Pointer.X,
                        initialPosition.Y + pointer.Y - annotationDrag.Pointer.Y);
                    if (annotationDrag.Caption)
                    {
                        annotationDrag.Item["NameOffsetX"] = next.X;
                        annotationDrag.Item["NameOffsetY"] = next.Y;
                    }
                    else SetLocation(annotationDrag.Item, SnapPosition(next));
                    Invalidate();
                }
                return;
            }
            if (interfaceDrag is { } labelDrag)
            {
                if (!EquipmentLocked)
                {
                    var pointer = ToWorld(e.Location);
                    labelDrag.Label.Link[labelDrag.Label.End + "OffsetX"] = labelDrag.Offset.X + pointer.X - labelDrag.Pointer.X;
                    labelDrag.Label.Link[labelDrag.Label.End + "OffsetY"] = labelDrag.Offset.Y + pointer.Y - labelDrag.Pointer.Y;
                    Invalidate();
                }
                return;
            }
            if (boxStart.HasValue)
            {
                boxEnd = e.Location;
                Invalidate();
                return;
            }
            if (dragOrigins.Length == 0 || pressedAt is not { } down) return;
            if (!dragged && Math.Abs(e.Location.X - down.X) + Math.Abs(e.Location.Y - down.Y) < 5) return;
            dragged = true;
            if (ReadOnly || EquipmentLocked) return;
            var position = ToWorld(e.Location);
            var origin = ToWorld(down);
            float dx = SnapDelta(position.X - origin.X, dragAnchor.X,
                Math.Min(0, world.Left - dragOrigins.Min(item => item.Position.X)),
                Math.Max(0, world.Right - dragOrigins.Max(item => item.Position.X)));
            float dy = SnapDelta(position.Y - origin.Y, dragAnchor.Y,
                Math.Min(0, world.Top - dragOrigins.Min(item => item.Position.Y)),
                Math.Max(0, world.Bottom - dragOrigins.Max(item => item.Position.Y)));
            foreach (var (device, start) in dragOrigins)
                SetLocation(device, new PointF(start.X + dx, start.Y + dy));
            Invalidate();
        };
        MouseUp += (_, e) =>
        {
            if (textDrag.HasValue)
            {
                textDrag = null;
                e.Handled = true;
                return;
            }
            if (interfaceDrag.HasValue)
            {
                interfaceDrag = null;
                e.Handled = true;
                return;
            }
            if (ShapeTool is { } kind && shapeStart is { } first)
            {
                shapeStart = null;
                ShapePlaced?.Invoke(kind, first, ToWorld(e.Location));
                Invalidate();
                return;
            }
            if (boxStart is { } corner)
            {
                boxEnd = e.Location;
                var rectangle = SelectionBox(corner, boxEnd);
                boxStart = null;
                if (rectangle.Width >= 5 || rectangle.Height >= 5)
                    foreach (var device in devices)
                    {
                        var center = ToScreen(DevicePosition(device));
                        if (rectangle.Intersects(new RectangleF(center.X - 27 * SymbolZoom, center.Y - 22 * SymbolZoom, 54 * SymbolZoom, 44 * SymbolZoom)))
                            selectedDevices.Add(device);
                    }
                selected = devices.FirstOrDefault(selectedDevices.Contains);
                SelectionChanged?.Invoke();
                Invalidate();
                return;
            }
            bool activate = pressedAt.HasValue && !dragged && selectedDevices.Count == 1;
            dragOrigins = [];
            pressedAt = null;
            if (activate && SelectedDeviceId is { } id) DeviceActivated?.Invoke(id);
        };
        SizeChanged += (_, _) => Invalidate();
    }

    private void BeginTextDrag(JsonObject item, PointF pointer, bool caption)
    {
        selected = null;
        selectedDevices.Clear();
        selectedText = caption ? null : item;
        if (!EquipmentLocked)
            textDrag = (item, pointer, caption ? DeviceCaptionOffset(item) : DevicePosition(item), caption);
        SelectionChanged?.Invoke();
        Invalidate();
    }

    private float SnapDelta(float delta, float anchor, float minimum, float maximum)
    {
        if (!SnapToGrid) return Math.Clamp(delta, minimum, maximum);
        float first = MathF.Ceiling((anchor + minimum) / GridSpacing) * GridSpacing;
        float last = MathF.Floor((anchor + maximum) / GridSpacing) * GridSpacing;
        return first <= last ? Math.Clamp(Snap(anchor + delta), first, last) - anchor : 0;
    }

    private static RectangleF SelectionBox(PointF a, PointF b) =>
        new(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Abs(a.X - b.X), Math.Abs(a.Y - b.Y));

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
        var selectedIds = selectedDevices.Select(node => (string?)node["Id"]).ToHashSet();
        paintFailed = false;
        devices = nodes;
        links = cables;
        if (hoveredCable != null && !links.Contains(hoveredCable)) hoveredCable = null;
        interfaceDrag = null;
        textDrag = null;
        selectedDevices.Clear();
        foreach (var node in nodes.Where(node => selectedIds.Contains((string?)node["Id"]))) selectedDevices.Add(node);
        selected = devices.FirstOrDefault(node => selectedId != null && (string?)node["Id"] == selectedId);
        Invalidate();
    }

    internal HashSet<string> SelectedDeviceIds() =>
        selectedDevices.Select(device => (string)device["Id"]!).ToHashSet();

    internal void SelectDevices(HashSet<string> ids)
    {
        selectedText = null;
        selectedDevices.Clear();
        foreach (var device in devices.Where(device => ids.Contains((string)device["Id"]!)))
            selectedDevices.Add(device);
        selected = devices.FirstOrDefault(selectedDevices.Contains);
        SelectionChanged?.Invoke();
        Invalidate();
    }

    internal void SelectDevice(string id) => SelectDevices(new HashSet<string> { id });


    internal void Fit()
    {
        var points = devices.Select(DevicePosition).Concat(TextLabels.SelectMany(label =>
        {
            var origin = DevicePosition(label);
            return TextBoxSize(label) is { } box
                ? new[] { origin, new PointF(origin.X + box.Width, origin.Y + box.Height) }
                : new[] { origin };
        }))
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
    internal float FitZoom(Size viewport) =>
        Math.Max(.05f, Math.Min((viewport.Width - 36f) / world.Width, (viewport.Height - 36f) / world.Height));

    private float? navigationZoom;
    internal void SetNavigationZoom(float zoom)
    {
        navigationZoom = zoom;
        MinimumSize = new Size((int)Math.Ceiling(world.Width * zoom + 36), (int)Math.Ceiling(world.Height * zoom + 36));
        Invalidate();
    }

    private float SymbolZoom => navigationZoom ?? 1;
    private float Scale => navigationZoom ?? FitZoom(Size);
    private PointF Offset => new((Width - world.Width * Scale) / 2, (Height - world.Height * Scale) / 2);
    internal PointF ToScreen(PointF point) =>
        new((point.X - world.X) * Scale + Offset.X, (point.Y - world.Y) * Scale + Offset.Y);
    private PointF ToWorld(PointF point) =>
        new((point.X - Offset.X) / Scale + world.X, (point.Y - Offset.Y) / Scale + world.Y);

    private JsonObject? HitDevice(PointF point) => devices.Reverse().FirstOrDefault(device =>
    {
        var center = ToScreen(DevicePosition(device));
        return Math.Abs(center.X - point.X) < 31 * SymbolZoom && Math.Abs(center.Y - point.Y) < 27 * SymbolZoom;
    });

    private JsonObject? HitLabel(PointF point) =>
        TextLabels.Reverse().FirstOrDefault(label => LabelBounds(label).Contains(point));

    private RectangleF LabelBounds(JsonObject label)
    {
        var origin = ToScreen(DevicePosition(label));
        if (TextBoxSize(label) is { } box)
            return new RectangleF(origin.X, origin.Y, box.Width * Scale, box.Height * Scale);
        string[] lines = LabelLines((string?)label["Text"] ?? "");
        using var font = LabelFont(label);
        return new RectangleF(origin.X, origin.Y, lines.Max(line => font.MeasureString(line).Width),
            lines.Length * font.LineHeight);
    }

    private static PointF DeviceCaptionOffset(JsonObject device) =>
        new((float?)device["NameOffsetX"] ?? 0, (float?)device["NameOffsetY"] ?? 0);

    private JsonObject? HitDeviceCaption(PointF point)
    {
        foreach (var device in devices.Reverse())
        {
            var icon = ToScreen(DevicePosition(device));
            var offset = DeviceCaptionOffset(device);
            float x = icon.X + offset.X * Scale;
            float y = icon.Y + 23 * SymbolZoom + offset.Y * Scale;
            foreach (string caption in DeviceCaptions(device))
            {
                var size = deviceFont.MeasureString(caption);
                float width = size.Width * SymbolZoom, height = size.Height * SymbolZoom;
                if (new RectangleF(x - width / 2, y, width, height).Contains(point)) return device;
                y += height;
            }
        }
        return null;
    }

    internal static SizeF? TextBoxSize(JsonObject? label)
    {
        if (label?["BoxWidth"] is not JsonValue width || label["BoxHeight"] is not JsonValue height ||
            !width.TryGetValue<float>(out float w) || !height.TryGetValue<float>(out float h) ||
            !float.IsFinite(w) || !float.IsFinite(h) || w <= 0 || h <= 0)
            return null;
        return new SizeF(w, h);
    }

    private Font LabelFont(JsonObject label, float drawingScale = 1) =>
        new(SystemFont.Default, Math.Clamp(CanvasLabelFontSize(label) * Scale, 8, 72) / drawingScale);

    internal static float CanvasLabelFontSize(JsonObject? label)
    {
        // Parsed JSON numbers and live JsonValues can have different CLR numeric types.
        if (label?["FontSize"] is not JsonValue value) return 16;
        if (value.TryGetValue<float>(out var single) && float.IsFinite(single))
            return Math.Clamp(single, 8, 72);
        if (value.TryGetValue<double>(out var number) && double.IsFinite(number))
            return (float)Math.Clamp(number, 8, 72);
        if (value.TryGetValue<int>(out var integer))
            return Math.Clamp(integer, 8, 72);
        return 16;
    }

    private static IEnumerable<string> WrapTextBox(string text, Font font, float width)
    {
        if (width <= 0) yield break;
        foreach (string paragraph in LabelLines(text))
        {
            string line = "";
            foreach (string word in paragraph.Split(' '))
            {
                string candidate = line.Length == 0 ? word : line + " " + word;
                if (font.MeasureString(candidate).Width <= width)
                {
                    line = candidate;
                    continue;
                }
                if (line.Length != 0) yield return line;
                line = "";
                var symbols = System.Globalization.StringInfo.GetTextElementEnumerator(word);
                while (symbols.MoveNext())
                {
                    string symbol = symbols.GetTextElement();
                    if (line.Length != 0 && font.MeasureString(line + symbol).Width > width)
                    {
                        yield return line;
                        line = "";
                    }
                    line += symbol;
                }
            }
            yield return line;
        }
    }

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

    private static PointF InterfaceOffset(JsonObject link, string end) =>
        new((float?)link[end + "OffsetX"] ?? 0, (float?)link[end + "OffsetY"] ?? 0);

    private IEnumerable<InterfaceLabel> InterfaceLabels()
    {
        if (!InterfaceLabelsVisible && (!interfaceLabelsOnHover || hoveredCable == null)) yield break;
        foreach (var link in links)
        {
            if (!InterfaceLabelsVisible && !ReferenceEquals(link, hoveredCable)) continue;
            if (!TryLinkPoints(link, out var from, out var to)) continue;
            for (int side = 0; side < 2; side++)
            {
                string end = side == 0 ? "From" : "To";
                string port = (string?)link[end + "Interface"] ?? "";
                if (port.Length == 0) continue;
                string text = NetworkTopologyDesigner.ShortPort(port);
                if (port.StartsWith("Serial", StringComparison.OrdinalIgnoreCase) && (bool?)link["SerialDceAtFrom"] is { } dce)
                    text += dce == (side == 0) ? " (DCE)" : " (DTE)";
                float fraction = side == 0 ? .26f : .74f;
                var offset = InterfaceOffset(link, end);
                var size = interfaceFont.MeasureString(text);
                yield return new InterfaceLabel(link, end, text, new RectangleF(
                    from.X + (to.X - from.X) * fraction + offset.X * Scale,
                    from.Y + (to.Y - from.Y) * fraction - 19 * SymbolZoom + offset.Y * Scale,
                    (size.Width + 6) * SymbolZoom, (size.Height + 2) * SymbolZoom));
            }
        }
    }

    private InterfaceLabel? HitInterfaceLabel(PointF point) =>
        InterfaceLabels().LastOrDefault(label => label.Bounds.Contains(point));

    private JsonObject? HitLink(PointF point) => links.Reverse().FirstOrDefault(link =>
        TryLinkPoints(link, out var from, out var to) && NearLine(point, from, to));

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

    private void DrawTopology(Graphics g, RectangleF clip)
    {
        if (ShowGrid)
        {
            var first = ToWorld(new PointF(clip.Left, clip.Top));
            var last = ToWorld(new PointF(clip.Right, clip.Bottom));
            using var grid = new Pen(Color.FromArgb(188, 195, 201));
            for (float x = MathF.Ceiling(first.X / GridSpacing) * GridSpacing; x <= last.X; x += GridSpacing)
            {
                float column = ToScreen(new PointF(x, 0)).X;
                g.DrawLine(grid, column, clip.Top, column, clip.Bottom);
            }
            for (float y = MathF.Ceiling(first.Y / GridSpacing) * GridSpacing; y <= last.Y; y += GridSpacing)
            {
                float row = ToScreen(new PointF(0, y)).Y;
                g.DrawLine(grid, clip.Left, row, clip.Right, row);
            }
        }
        using var border = new Pen(Color.FromArgb(123, 130, 139));
        g.DrawRectangle(border, 0, 0, Width - 1, Height - 1);
        if (devices.Length == 0 && Shapes.Length == 0 && TextLabels.Length == 0 && shapeStart == null)
        {
            g.DrawText(SystemFonts.Default(), ink, 24, 24, "Drag a component here, or select it and click the canvas.");
            return;
        }
        using (g.SaveTransformState())
        {
            g.ScaleTransform(SymbolZoom);
            DrawContents(g, SymbolZoom);
        }
        using (g.SaveTransformState())
        {
            g.ScaleTransform(SymbolZoom);
            foreach (var label in InterfaceLabels())
            {
                var bounds = new RectangleF(label.Bounds.X / SymbolZoom, label.Bounds.Y / SymbolZoom,
                    label.Bounds.Width / SymbolZoom, label.Bounds.Height / SymbolZoom);
                g.FillRectangle(Colors.WhiteSmoke, bounds);
                g.DrawText(interfaceFont, ink, bounds.X + 3, bounds.Y + 1, label.Text);
            }
        }
        if (SelectedTextLabel is { } selectedLabel)
        {
            var bounds = LabelBounds(selectedLabel);
            using var outline = new Pen(accent) { DashStyle = DashStyles.Dash };
            g.DrawRectangle(outline, bounds.X - 2, bounds.Y - 2, bounds.Width + 4, bounds.Height + 4);
        }
        if (boxStart is { } corner)
        {
            var rectangle = SelectionBox(corner, boxEnd);
            g.FillRectangle(Color.FromArgb(38, 111, 171, 45), rectangle);
            using var outline = new Pen(accent) { DashStyle = DashStyles.Dash };
            g.DrawRectangle(outline, rectangle);
        }
    }

    private IEnumerable<string> DeviceCaptions(JsonObject device)
    {
        if (ShowDeviceNames && (string?)device["Name"] is { Length: > 0 } name) yield return name;
        if (ShowCliHostnames && DeviceHostname(device) is { Length: > 0 } hostname) yield return "CLI: " + hostname;
    }

    private string? CableCaption(JsonObject link)
    {
        string? caption = (string?)link["Label"];
        if (string.IsNullOrWhiteSpace(caption))
            caption = ((string?)link["FromInterface"])?.StartsWith("Serial", StringComparison.OrdinalIgnoreCase) == true
                ? "Serial" : "Ethernet";
        string type = caption.Trim();
        bool isCableType = type.Equals("Ethernet", StringComparison.OrdinalIgnoreCase) ||
            type.Equals("Serial", StringComparison.OrdinalIgnoreCase);
        return isCableType && !ShowCableTypeLabels ? null : caption;
    }

    private Color? LinkIndicator(JsonObject link) =>
        ShowLinkIndicators && LinkStates?.TryGetValue((string?)link["Id"] ?? "", out bool up) == true
            ? up ? Color.FromArgb(39, 145, 75) : Color.FromArgb(194, 63, 57)
            : null;

    private void DrawContents(Graphics g, float zoom)
    {
        PointF PaintPoint(PointF position)
        {
            var screen = ToScreen(position);
            return new PointF(screen.X / zoom, screen.Y / zoom);
        }

        foreach (var shape in Shapes)
        {
            PointF first = new((float?)shape["X1"] ?? 0, (float?)shape["Y1"] ?? 0);
            PointF last = new((float?)shape["X2"] ?? 0, (float?)shape["Y2"] ?? 0);
            DrawShape(g, (string?)shape["Kind"] ?? "Rectangle", PaintPoint(first), PaintPoint(last));
        }
        if (ShapeTool is { } drawing && shapeStart is { } start)
            DrawShape(g, drawing, PaintPoint(start), PaintPoint(shapeEnd));
        var positions = devices.ToDictionary(device => (string)device["Id"]!, device => PaintPoint(DevicePosition(device)));
        if (cablePreviewSource is { } source && cablePreviewPointer is { } pointer && positions.TryGetValue(source, out var origin))
        {
            using var preview = new Pen(accent, 1.5f) { DashStyle = DashStyles.Dash };
            g.DrawLine(preview, origin, new PointF(pointer.X / zoom, pointer.Y / zoom));
        }
        foreach (var link in links)
        {
            if (!positions.TryGetValue((string)link["FromId"]!, out var from) ||
                !positions.TryGetValue((string)link["ToId"]!, out var to)) continue;
            using var cable = new Pen(ink, 3);
            if (CableCaption(link) is { } caption)
            {
                float x = (from.X + to.X) / 2 + ((float?)link["LabelOffsetX"] ?? 0) * Scale / zoom;
                float y = (from.Y + to.Y) / 2 + ((float?)link["LabelOffsetY"] ?? 0) * Scale / zoom;
                using var captionFont = new Font(SystemFont.Default, 10);
                foreach (var line in LabelLines(caption))
                {
                    g.DrawText(captionFont, ink, x, y + 8, line);
                    y += captionFont.LineHeight;
                }
            }
            g.DrawLine(cable, from, to);
            if (LinkIndicator(link) is { } light)
            {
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
            var point = PaintPoint(DevicePosition(label));
            using var font = LabelFont(label, zoom);
            if (TextBoxSize(label) is { } box)
            {
                float width = box.Width * Scale / zoom, height = box.Height * Scale / zoom;
                g.FillRectangle(Colors.White, point.X, point.Y, width, height);
                g.DrawRectangle(Color.FromArgb(138, 151, 167), point.X, point.Y, width, height);
                float textY = point.Y + 3;
                foreach (var line in WrapTextBox((string?)label["Text"] ?? "", font, width - 8))
                {
                    if (textY + font.LineHeight > point.Y + height) break;
                    g.DrawText(font, ink, point.X + 4, textY, line);
                    textY += font.LineHeight;
                }
                continue;
            }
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
            if (selectedDevices.Contains(device)) g.FillRectangle(selectedColor, x - 27, y - 22, 54, 44);
            if (ComponentIcon(kind) is { } image)
                g.DrawImage(image, x - 26, y - 26, 52, 52);
            else
            {
                g.FillRectangle(accent, x - 17, y - 11, 34, 22);
                g.DrawText(deviceFont, Colors.White, x - 5, y - 9, "?");
            }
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
            var captionOffset = DeviceCaptionOffset(device);
            float labelX = x + captionOffset.X * Scale / zoom;
            float labelY = y + 23 + captionOffset.Y * Scale / zoom;
            foreach (string caption in DeviceCaptions(device))
            {
                var size = g.MeasureString(deviceFont, caption);
                g.DrawText(deviceFont, ink, labelX - size.Width / 2, labelY, caption);
                labelY += size.Height;
            }
        }
    }
}
#endif

