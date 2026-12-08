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

    private readonly List<DesignerPane> designerPanes = new();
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

    private Drawable PaneGrip(DesignerPane pane, Func<string>? caption = null)
    {
        var grip = new Drawable
        {
            Height = 26, Cursor = new Cursor(CursorType.Move),
            ToolTip = $"Drag to float {pane.Title}"
        };
        grip.Paint += (_, e) => e.Graphics.DrawText(SystemFonts.Bold(13),
            SystemColors.ControlText, 5, 3, "⠿  " + (caption?.Invoke() ?? pane.Title));
        PointF? start = null;
        grip.MouseDown += (_, e) =>
        {
            if (e.Buttons.HasFlag(MouseButtons.Primary) && pane.Floating == null)
                start = e.Location;
        };
        grip.MouseUp += (_, _) => start = null;
        grip.MouseMove += (_, e) =>
        {
            if (!e.Buttons.HasFlag(MouseButtons.Primary) || start is not { } origin ||
                (Math.Abs(e.Location.X - origin.X) < 8 && Math.Abs(e.Location.Y - origin.Y) < 8))
                return;
            start = null;
            if (pane.TransferPending) return;
            pane.TransferPending = true;
            // Leave the GTK mouse event before reparenting its widget.
            Application.Instance.AsyncInvoke(() =>
            {
                if (!pane.TransferPending) return;
                pane.TransferPending = false;
                if (!designerClosing && !IsDisposed && pane.Floating == null)
                    Edit(() => FloatDesignerPane(pane));
            });
        };
        return grip;
    }

    private void FloatDesignerPane(DesignerPane pane)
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
        window.Show();
    }

    private void UpdateDockVisibility()
    {
        var components = designerPanes[0].Dock;
        var summary = designerPanes[1].Dock;
        var ip = designerPanes[2].Dock;
        var left = components.Visible ? components : null;
        var upper = summary.Visible ? summary : null;
        var lower = ip.Visible ? ip : null;
        var right = upper != null || lower != null ? summarySplit : null;
        if (componentsSplit.Panel1 != left) componentsSplit.Panel1 = left;
        if (summarySplit.Panel1 != upper) summarySplit.Panel1 = upper;
        if (summarySplit.Panel2 != lower) summarySplit.Panel2 = lower;
        if (inspectorSplit.Panel2 != right) inspectorSplit.Panel2 = right;
    }

    private void ResetDockLayout() => Edit(() =>
    {
        foreach (var pane in designerPanes)
        {
            pane.TransferPending = false;
            if (pane.Floating is not { } window) continue;
            pane.Floating = null;
            window.Content = null;
            window.Close();
            pane.Dock.Content = pane.Content;
            pane.Dock.Visible = true;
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
