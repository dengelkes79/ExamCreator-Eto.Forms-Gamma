#if !ETO_WPF
using System;
using System.Collections.Generic;
using Eto.Drawing;
using Eto.Forms;

namespace ExamCreator_Eto.Forms;

internal sealed partial class NetworkTopologyDesigner
{
    private const int DockEdgeDistance = 32;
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
    private Gtk.Window? dockLandingPreview;
    private DockTarget? landingTarget;
    private Gtk.Window? pointerPreview;
    private Gtk.Image? pointerPreviewImage;
    private bool pointerDragging;
    private Gtk.Window? pointerGuides;
    private Gtk.DrawingArea? pointerGuideSurface;
    private PointF guideOrigin;
    private static readonly (DockTarget Target, string Label, RectangleF Bounds)[] PointerGuideTargets =
    [
        (DockTarget.Left, "Left", new RectangleF(0, 34, 74, 30)),
        (DockTarget.UpperRight, "Upper right", new RectangleF(156, 0, 90, 30)),
        (DockTarget.LowerRight, "Lower right", new RectangleF(156, 68, 90, 30))
    ];
    private bool IsX11 => ControlObject is Gtk.Window native && native.Display.Name.Contains(':');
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
        KeyDown += HandlePaneDragKey;
        Closed += (_, _) =>
        {
            pointerPreview?.Destroy();
            pointerPreview = null;
            pointerPreviewImage = null;
            pointerGuides?.Destroy();
            pointerGuides = null;
            pointerGuideSurface = null;
            dockLandingPreview?.Destroy();
            dockLandingPreview = null;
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
            if (draggedPane != null) ShowDockLanding(destination);
        }
        guide.DragEnter += Hover;
        guide.DragOver += Hover;
        guide.DragLeave += (_, _) =>
        {
            guide.BackgroundColor = idle;
            if (landingTarget == destination) HideDockLanding();
        };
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

    private void ShowDockLanding(DockTarget target)
    {
        if (!IsX11 || target == DockTarget.Float || landingTarget == target) return;
        var workspace = componentsSplit.PointToScreen(PointF.Empty);
        int width = componentsSplit.Width;
        int height = componentsSplit.Height;
        int dockWidth = target == DockTarget.Left
            ? (componentsSplit.Panel1?.Width ?? ComponentsWidth)
            : (inspectorSplit.Panel2?.Width ?? InspectorWidth);
        dockWidth = Math.Clamp(dockWidth, 1, Math.Max(1, width / 2));
        int otherSlot = target == DockTarget.UpperRight ? 2 : 1;
        var neighbor = dockSlots[otherSlot] == draggedPane ? dockSlots[(int)target] : dockSlots[otherSlot];
        int summaryHeight = summarySplit.Panel1 != null && summarySplit.Panel2 != null
            ? summarySplit.Panel1.Height
            : (int)Math.Round(height * SummaryShare);
        bool splitRight = target != DockTarget.Left && neighbor.Dock.Visible;
        int x = target == DockTarget.Left ? 0 : width - dockWidth;
        int y = splitRight && target == DockTarget.LowerRight ? summaryHeight : 0;
        int previewHeight = (splitRight ? target : DockTarget.Left) switch
        {
            DockTarget.UpperRight => summaryHeight,
            DockTarget.LowerRight => height - summaryHeight,
            _ => height
        };

        dockLandingPreview ??= CreateDockLandingPreview();
        dockLandingPreview.Move((int)workspace.X + x, (int)workspace.Y + y);
        dockLandingPreview.Resize(dockWidth, Math.Max(1, previewHeight));
        dockLandingPreview.Show();
        if (dockLandingPreview.Window is { } surface) surface.PassThrough = true;
        landingTarget = target;
    }

    private static Gtk.Window CreateDockLandingPreview()
    {
        var preview = new Gtk.Window(Gtk.WindowType.Popup)
        {
            Decorated = false, AcceptFocus = false, Opacity = .36
        };
        var surface = new Gtk.DrawingArea();
        surface.Drawn += (_, e) =>
        {
            var bounds = surface.Allocation;
            e.Cr.SetSourceRGB(.19, .47, .79);
            e.Cr.Paint();
            e.Cr.SetSourceRGB(.07, .28, .56);
            e.Cr.LineWidth = 2;
            e.Cr.Rectangle(1, 1, Math.Max(0, bounds.Width - 2), Math.Max(0, bounds.Height - 2));
            e.Cr.Stroke();
        };
        preview.Add(surface);
        surface.Show();
        return preview;
    }

    private void HideDockLanding()
    {
        landingTarget = null;
        dockLandingPreview?.Hide();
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
        grip.MouseUp += (_, e) =>
        {
            start = null;
            if (!pointerDragging || draggedPane != pane || !e.Buttons.HasFlag(MouseButtons.Primary)) return;
            var pointer = Mouse.Position;
            UpdatePointerPreview(pointer);
            if (dropTarget == null)
            {
                dropTarget = DockTarget.Float;
                SetFloatingLocation(pointer);
            }
            EndPaneDrag(pane);
            e.Handled = true;
        };
        grip.MouseMove += (_, e) =>
        {
            if (pointerDragging && draggedPane == pane)
            {
                if (e.Buttons.HasFlag(MouseButtons.Primary))
                    UpdatePointerPreview(Mouse.Position);
                else CancelPointerDrag();
                return;
            }
            if (draggedPane != null || !e.Buttons.HasFlag(MouseButtons.Primary) || start is not { } origin ||
                (Math.Abs(e.Location.X - origin.X) < 8 && Math.Abs(e.Location.Y - origin.Y) < 8))
                return;
            start = null;
            Edit(() => BeginPaneDrag(pane, grip, origin, grip.PointToScreen(e.Location)));
        };
        grip.DragEnd += (_, _) => EndPaneDrag(pane);
        return grip;
    }

    private void BeginPaneDrag(DesignerPane pane, Drawable grip, PointF origin, PointF pointer)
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

        dragOffset = new PointF(Math.Clamp(origin.X, 0, width - 1), Math.Clamp(origin.Y, 0, 25));
        draggedPane = pane;
        dropTarget = null;
        floatingLocation = null;

        try
        {
            if (IsX11)
            {
                if (pointerPreview == null)
                {
                    pointerPreview = new Gtk.Window(Gtk.WindowType.Popup)
                    {
                        Decorated = false, AcceptFocus = false
                    };
                    pointerPreviewImage = new Gtk.Image();
                    pointerPreview.Add(pointerPreviewImage);
                    pointerPreviewImage.Show();
                }
                pointerPreviewImage!.Pixbuf = pixels;
                pointerDragging = true;
                UpdatePointerPreview(pointer);
                pointerPreview.Show();
                if (pointerPreview.Window is { } surface) surface.PassThrough = true;
            }
            else
            {
                dockGuides.Visible = true;
                RefreshDockAllocation();
                dragPreview = new Bitmap(pixels.SaveToBuffer("png"));
                var data = new DataObject();
                data.SetString(pane.Title, "application/x-gamma-designer-pane");
                grip.DoDragDrop(data, DragEffects.Move, dragPreview, dragOffset);
            }
        }
        catch
        {
            dropTarget = null;
            EndPaneDrag(pane);
            throw;
        }
    }

    private void ShowPointerGuides()
    {
        if (pointerGuides == null)
        {
            pointerGuides = new Gtk.Window(Gtk.WindowType.Popup)
            {
                Decorated = false, AcceptFocus = false, AppPaintable = true
            };
            if (pointerGuides.Screen.RgbaVisual is { } visual) pointerGuides.Visual = visual;
            pointerGuideSurface = new Gtk.DrawingArea();
            pointerGuideSurface.SetSizeRequest(246, 98);
            pointerGuideSurface.Drawn += (_, e) =>
            {
                var cr = e.Cr;
                cr.Operator = Cairo.Operator.Source;
                cr.SetSourceRGBA(0, 0, 0, 0);
                cr.Paint();
                cr.Operator = Cairo.Operator.Over;
                cr.SetFontSize(12);
                foreach (var (target, label, bounds) in PointerGuideTargets)
                {
                    cr.Rectangle(bounds.X, bounds.Y, bounds.Width, bounds.Height);
                    if (dropTarget == target) cr.SetSourceRGB(.25, .55, .85);
                    else cr.SetSourceRGBA(.12, .23, .36, .78);
                    cr.Fill();
                    cr.SetSourceRGB(1, 1, 1);
                    cr.MoveTo(bounds.X + 8, bounds.Y + 19);
                    cr.ShowText(label);
                }
            };
            pointerGuides.Add(pointerGuideSurface);
            pointerGuideSurface.Show();
        }
        var center = canvasViewport.PointToScreen(new PointF(canvasViewport.Width / 2f, canvasViewport.Height / 2f));
        guideOrigin = new PointF((int)center.X - 123, (int)center.Y - 49);
        pointerGuides.Move((int)guideOrigin.X, (int)guideOrigin.Y);
        pointerGuides.Show();
        if (pointerGuides.Window is { } surface) surface.PassThrough = true;
    }

    private void UpdatePointerPreview(PointF pointer)
    {
        pointerPreview?.Move((int)(pointer.X - dragOffset.X), (int)(pointer.Y - dragOffset.Y));
        UpdateDockFeedback(pointer);
    }

    private void UpdateDockFeedback(PointF pointer)
    {
        var designerPoint = PointFromScreen(pointer);
        bool overDesigner = new RectangleF(0, 0, ClientSize.Width, ClientSize.Height).Contains(designerPoint);
        DockTarget? target = null;
        if (overDesigner)
        {
            if (pointerGuides?.Visible != true) ShowPointerGuides();
            var local = new PointF(pointer.X - guideOrigin.X, pointer.Y - guideOrigin.Y);
            foreach (var (destination, _, bounds) in PointerGuideTargets)
                if (bounds.Contains(local)) target = destination;
            target ??= HitDockEdge(designerPoint, pointer);
        }
        else
        {
            pointerGuides?.Hide();
        }
        if (dropTarget != target)
        {
            dropTarget = target;
            pointerGuideSurface?.QueueDraw();
        }
        if (target is { } dock) ShowDockLanding(dock);
        else HideDockLanding();
    }

    private DockTarget? HitDockEdge(PointF designerPoint, PointF pointer)
    {
        var workspacePoint = componentsSplit.PointFromScreen(pointer);
        if (workspacePoint.Y < 0 || workspacePoint.Y >= componentsSplit.Height) return null;
        if (designerPoint.X < DockEdgeDistance) return DockTarget.Left;
        if (designerPoint.X < ClientSize.Width - DockEdgeDistance) return null;
        int divider = summarySplit.Panel1 != null && summarySplit.Panel2 != null
            ? summarySplit.Panel1.Height
            : (int)Math.Round(componentsSplit.Height * SummaryShare);
        return workspacePoint.Y < divider ? DockTarget.UpperRight : DockTarget.LowerRight;
    }

    private void SetFloatingLocation(PointF pointer) =>
        floatingLocation = new Point((int)(pointer.X - dragOffset.X), (int)(pointer.Y - dragOffset.Y));

    private void CancelPointerDrag()
    {
        if (!pointerDragging || draggedPane is not { } pane) return;
        dropTarget = null;
        EndPaneDrag(pane);
    }

    private void HandlePaneDragKey(object? sender, KeyEventArgs e)
    {
        if (e.Key != Keys.Escape || !pointerDragging) return;
        CancelPointerDrag();
        e.Handled = true;
    }

    private void EndPaneDrag(DesignerPane pane)
    {
        if (draggedPane != pane) return;
        HideDockLanding();
        pointerDragging = false;
        pointerPreview?.Hide();
        pointerGuides?.Hide();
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
            else if (location is { } position) MoveFloatingPane(pane.Floating, position);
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
        window.KeyDown += HandlePaneDragKey;
        DeferDeviceWindowClose(window);
        if (IsX11) TrackFloatingPaneMove(pane, window);
        if (location is { } position) window.Location = position;
        window.Show();
        if (location is { } dropPosition) MoveFloatingPane(window, dropPosition);
    }

    private void TrackFloatingPaneMove(DesignerPane pane, Form window)
    {
        var timer = new UITimer { Interval = .025 };
        bool moving = false;
        window.LocationChanged += (_, _) =>
        {
            if (designerClosing || moving || draggedPane != null ||
                !window.Visible || !Mouse.Buttons.HasFlag(MouseButtons.Primary)) return;
            moving = true;
            draggedPane = pane;
            dropTarget = null;
            floatingLocation = null;
            UpdateDockFeedback(Mouse.Position);
            timer.Start();
        };
        void Finish(bool accept)
        {
            if (!moving) return;
            timer.Stop();
            moving = false;
            if (accept) UpdateDockFeedback(Mouse.Position);
            else dropTarget = null;
            EndPaneDrag(pane);
        }
        timer.Elapsed += (_, _) =>
        {
            if (designerClosing || !window.Visible) Finish(false);
            else if (!Mouse.Buttons.HasFlag(MouseButtons.Primary)) Finish(true);
            else UpdateDockFeedback(Mouse.Position);
        };
        window.Closing += (_, _) => Finish(false);
        window.Closed += (_, _) => timer.Dispose();
    }

    private static void MoveFloatingPane(Form window, Point position)
    {
        // Reapply after GTK realizes the transient window so owner centering cannot win.
        if (window.ControlObject is Gtk.Window native) native.Move(position.X, position.Y);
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
