#if !ETO_WPF
using System;
using System.Collections.Generic;
using Eto.Drawing;
using Eto.Forms;

namespace ExamCreator_Eto.Forms;

internal sealed partial class NetworkTopologyDesigner
{
    private const int ComponentsWidth = 250;
    private const int InspectorWidth = 300;
    private const double SummaryShare = .65;

    private sealed class DesignerPane(string title, Control content, Size floatingSize)
    {
        internal string Title { get; } = title;
        internal Control Content { get; } = content;
        internal Size FloatingSize { get; } = floatingSize;
        internal Panel Dock { get; } = new() { Content = content };
        internal Form? Floating { get; set; }
        internal bool TransferPending { get; set; }
    }

    private enum DockTarget { Left, UpperRight, LowerRight, Float }

    private readonly List<DesignerPane> designerPanes = new();
    private readonly DesignerPane[] dockSlots = new DesignerPane[3];
    private StackLayout dockGuides = null!;
    private DesignerPane? draggedPane;
    private DockTarget? dropTarget;
    private Bitmap? dragPreview;
    private PointF dragOffset;
    private Point? floatingLocation;
    private Splitter componentsSplit = null!;
    private Splitter inspectorSplit = null!;
    private Splitter summarySplit = null!;

    private DesignerPane RegisterPane(string title, Control content, Size floatingSize)
    {
        var pane = new DesignerPane(title, content, floatingSize);
        designerPanes.Add(pane);
        return pane;
    }

    private Control CreateDockLayout(DesignerPane components, DesignerPane summary, DesignerPane ip)
    {
        dockSlots[0] = components;
        dockSlots[1] = summary;
        dockSlots[2] = ip;
        summarySplit = new Splitter
        {
            Orientation = Orientation.Vertical,
            FixedPanel = SplitterFixedPanel.None, RelativePosition = SummaryShare,
            Panel1 = summary.Dock, Panel2 = ip.Dock,
            Panel1MinimumSize = 120, Panel2MinimumSize = 120
        };
        inspectorSplit = new Splitter
        {
            Orientation = Orientation.Horizontal,
            FixedPanel = SplitterFixedPanel.Panel2, RelativePosition = InspectorWidth,
            Panel1 = canvasViewport, Panel2 = summarySplit,
            Panel1MinimumSize = 180, Panel2MinimumSize = 175
        };
        componentsSplit = new Splitter
        {
            Orientation = Orientation.Horizontal,
            FixedPanel = SplitterFixedPanel.Panel1, Position = ComponentsWidth,
            Panel1 = components.Dock, Panel2 = inspectorSplit,
            Panel1MinimumSize = 175, Panel2MinimumSize = 180
        };
        return componentsSplit;
    }

    private Control CreateDockGuides()
    {
        dockGuides = new StackLayout
        {
            Orientation = Orientation.Horizontal, Spacing = 6, Visible = false
        };
        AddGuide("Dock left", DockTarget.Left);
        AddGuide("Dock upper right", DockTarget.UpperRight);
        AddGuide("Dock lower right", DockTarget.LowerRight);
        AddGuide("Float window", DockTarget.Float);
        return dockGuides;
    }

    private void AddGuide(string caption, DockTarget destination)
    {
        var idle = Color.FromArgb(228, 237, 248);
        var active = Color.FromArgb(160, 200, 244);
        var guide = new Drawable { Height = 34, AllowDrop = true, BackgroundColor = idle };
        guide.Paint += (_, e) => e.Graphics.DrawText(SystemFonts.Bold(), Colors.Black, 10, 8, caption);
        void Hover(object? sender, DragEventArgs e)
        {
            e.Effects = draggedPane != null ? DragEffects.Move : DragEffects.None;
            guide.BackgroundColor = draggedPane != null ? active : idle;
        }
        guide.DragEnter += Hover;
        guide.DragOver += Hover;
        guide.DragLeave += (_, _) => guide.BackgroundColor = idle;
        guide.DragDrop += (_, e) =>
        {
            if (draggedPane == null) return;
            dropTarget = destination;
            floatingLocation = null;
            if (destination == DockTarget.Float && guide.ControlObject is Gtk.Widget widget &&
                widget.Display.Name.Contains(':'))
            {
                var pointer = guide.PointToScreen(e.Location);
                floatingLocation = new Point((int)(pointer.X - dragOffset.X), (int)(pointer.Y - dragOffset.Y));
            }
            e.Effects = DragEffects.Move;
            guide.BackgroundColor = idle;
        };
        dockGuides.Items.Add(new StackLayoutItem(guide, true));
    }

    private Drawable PaneGrip(DesignerPane pane, Func<string>? caption = null)
    {
        var grip = new Drawable
        {
            Height = 26, Cursor = new Cursor(CursorType.Move),
            ToolTip = $"Drag {pane.Title} to a docking guide"
        };
        grip.Paint += (_, e) => e.Graphics.DrawText(SystemFonts.Bold(13),
            SystemColors.ControlText, 5, 3, "⠿  " + (caption?.Invoke() ?? pane.Title));
        PointF? start = null;
        grip.MouseDown += (_, e) =>
        {
            if (e.Buttons.HasFlag(MouseButtons.Primary)) start = e.Location;
        };
        grip.MouseUp += (_, _) => start = null;
        grip.MouseMove += (_, e) =>
        {
            if (draggedPane != null || !e.Buttons.HasFlag(MouseButtons.Primary) || start is not { } origin ||
                (Math.Abs(e.Location.X - origin.X) < 8 && Math.Abs(e.Location.Y - origin.Y) < 8))
                return;
            start = null;
            Edit(() => BeginPaneDrag(pane, grip, origin));
        };
        grip.DragEnd += (_, _) => EndPaneDrag(pane);
        return grip;
    }

    private void BeginPaneDrag(DesignerPane pane, Drawable grip, PointF origin)
    {
        int width = Math.Clamp(grip.Width, 150, 360);
        string title = System.Security.SecurityElement.Escape(pane.Title)!;
        string svg = $"""
            <svg xmlns="http://www.w3.org/2000/svg" width="{width}" height="106">
              <rect x="1" y="1" width="{width - 2}" height="104" rx="6" fill="#eef5fc" fill-opacity="0.92" stroke="#3372a8"/>
              <path d="M2 31h{width - 4}" stroke="#8db2d8"/>
              <text x="12" y="21" font-family="sans-serif" font-size="14" fill="#162d43">{title}</text>
            </svg>
            """;
        using var pixels = new Gdk.Pixbuf(System.Text.Encoding.UTF8.GetBytes(svg));
        dragPreview = new Bitmap(pixels.SaveToBuffer("png"));
        dragOffset = new PointF(Math.Clamp(origin.X, 0, width - 1), Math.Clamp(origin.Y, 0, 25));
        draggedPane = pane;
        dropTarget = null;
        floatingLocation = null;
        dockGuides.Visible = true;
        // A floating source has focus, so allocate the guides in its owner explicitly.
        RefreshDockAllocation();
        var data = new DataObject();
        data.SetString(pane.Title, "application/x-gamma-designer-pane");
        try { grip.DoDragDrop(data, DragEffects.Move, dragPreview, dragOffset); }
        catch
        {
            dropTarget = null;
            EndPaneDrag(pane);
            throw;
        }
    }

    private void EndPaneDrag(DesignerPane pane)
    {
        if (draggedPane != pane) return;
        var destination = dropTarget;
        var location = floatingLocation;
        var preview = dragPreview;
        dragPreview = null;
        draggedPane = null;
        dropTarget = null;
        if (destination.HasValue) pane.TransferPending = true;
        Application.Instance.AsyncInvoke(() =>
        {
            preview?.Dispose();
            if (designerClosing || IsDisposed) return;
            if (draggedPane == null) dockGuides.Visible = false;
            if (!pane.TransferPending || destination is not { } target) return;
            pane.TransferPending = false;
            Edit(() => PlaceDesignerPane(pane, target, location));
        });
    }

    private void PlaceDesignerPane(DesignerPane pane, DockTarget target, Point? location)
    {
        if (target == DockTarget.Float)
        {
            if (pane.Floating == null) FloatDesignerPane(pane, location);
            return;
        }

        int source = Array.IndexOf(dockSlots, pane);
        int destination = (int)target;
        if (destination != source)
            (dockSlots[source], dockSlots[destination]) = (dockSlots[destination], dockSlots[source]);
        AttachDesignerPane(pane);
        UpdateDockVisibility();
        RefreshDockAllocation();
    }

    private void FloatDesignerPane(DesignerPane pane, Point? location)
    {
        var window = new Form { Title = pane.Title, ClientSize = pane.FloatingSize, Owner = this, Resizable = true };
        pane.Dock.Content = null;
        pane.Dock.Visible = false;
        window.Content = pane.Content;
        pane.Floating = window;
        UpdateDockVisibility();
        RefreshDockAllocation();
        window.Closing += (_, e) =>
        {
            if (designerClosing || !ReferenceEquals(pane.Floating, window)) return;
            e.Cancel = true;
            // Keep the pane detached and available for Reset to Default View.
            Application.Instance.AsyncInvoke(() =>
            {
                if (!window.IsDisposed && ReferenceEquals(pane.Floating, window))
                    window.Visible = false;
            });
        };
        DeferDeviceWindowClose(window);
        if (location is { } position) window.Location = position;
        window.Show();
    }

    private void UpdateDockVisibility()
    {
        var left = dockSlots[0].Dock.Visible ? dockSlots[0].Dock : null;
        var upper = dockSlots[1].Dock.Visible ? dockSlots[1].Dock : null;
        var lower = dockSlots[2].Dock.Visible ? dockSlots[2].Dock : null;
        var right = upper != null || lower != null ? summarySplit : null;
        // Detach changed slots first so a widget is never assigned to two GTK parents.
        if (componentsSplit.Panel1 != left) componentsSplit.Panel1 = null;
        if (summarySplit.Panel1 != upper) summarySplit.Panel1 = null;
        if (summarySplit.Panel2 != lower) summarySplit.Panel2 = null;
        if (componentsSplit.Panel1 != left) componentsSplit.Panel1 = left;
        if (summarySplit.Panel1 != upper) summarySplit.Panel1 = upper;
        if (summarySplit.Panel2 != lower) summarySplit.Panel2 = lower;
        if (inspectorSplit.Panel2 != right) inspectorSplit.Panel2 = right;
    }

    private static void AttachDesignerPane(DesignerPane pane)
    {
        if (pane.Floating is not { } window) return;
        pane.Floating = null;
        window.Content = null;
        window.Close();
        pane.Dock.Content = pane.Content;
        pane.Dock.Visible = true;
    }

    private void ResetDockLayout() => Edit(() =>
    {
        dropTarget = null;
        for (int i = 0; i < designerPanes.Count; i++)
        {
            var pane = designerPanes[i];
            pane.TransferPending = false;
            AttachDesignerPane(pane);
            dockSlots[i] = pane;
        }
        UpdateDockVisibility();
        ApplyDefaultDockSizes();
    });

    private void ApplyDefaultDockSizes()
    {
        if (designerClosing || IsDisposed) return;
        componentsSplit.Position = ComponentsWidth;
        inspectorSplit.RelativePosition = InspectorWidth;
        RefreshDockAllocation();
        summarySplit.Position = (int)Math.Round(summarySplit.Height * SummaryShare);
        RefreshDockAllocation();
    }

    private void RefreshDockAllocation()
    {
        // Wayland may defer the designer's frame while a floating pane has focus.
        if (!designerClosing && !IsDisposed && ControlObject is Gtk.Window native)
            native.CheckResize();
    }
}
#endif
