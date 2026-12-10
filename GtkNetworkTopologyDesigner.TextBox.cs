#if !ETO_WPF
using System;
using System.Text.Json.Nodes;
using Eto.Drawing;
using Eto.Forms;

namespace ExamCreator_Eto.Forms;

internal sealed partial class NetworkTopologyDesigner
{
    private Gtk.Window? textBoxWindow;
    private Gtk.Popover? textBoxPopover;
    private Gtk.ScrolledWindow? textBoxScroller;
    private Gtk.TextView? textBoxInput;
    private Action<bool>? finishBoxEdit;

    private void OpenTextBox(PointF point, SizeF bounds, JsonObject? existing)
    {
        Application.Instance.AsyncInvoke(() =>
        {
            if (designerClosing || IsDisposed || !CanEditEquipment() ||
                canvas.ControlObject is not Gtk.Widget anchor || ControlObject is not Gtk.Window owner)
                return;
            Edit(() => BeginTextBox(point, bounds, existing, anchor, owner));
        });
    }

    private void BeginTextBox(PointF point, SizeF bounds, JsonObject? existing, Gtk.Widget anchor, Gtk.Window owner)
    {
        if (textBoxInput == null)
        {
            var input = textBoxInput = new Gtk.TextView
            {
                WrapMode = Gtk.WrapMode.WordChar, LeftMargin = 4, RightMargin = 4
            };
            var scroller = textBoxScroller = new Gtk.ScrolledWindow();
            scroller.Add(input);
            input.Show();
            scroller.Show();
            [GLib.ConnectBefore]
            void HandleKey(object sender, Gtk.KeyPressEventArgs args)
            {
                if (args.Event.Key == Gdk.Key.Escape)
                {
                    args.RetVal = true;
                    finishBoxEdit?.Invoke(false);
                }
                else if (args.Event.Key is Gdk.Key.Return or Gdk.Key.KP_Enter &&
                         args.Event.State.HasFlag(Gdk.ModifierType.ControlMask))
                {
                    args.RetVal = true;
                    finishBoxEdit?.Invoke(true);
                }
            }
            input.KeyPressEvent += HandleKey;
            if (IsX11)
            {
                var window = textBoxWindow = new Gtk.Window(Gtk.WindowType.Toplevel)
                {
                    Decorated = false, TransientFor = owner, DestroyWithParent = true,
                    SkipTaskbarHint = true, Resizable = false, Title = "Canvas text box"
                };
                window.Add(scroller);
                window.FocusOutEvent += (_, _) => finishBoxEdit?.Invoke(true);
            }
            else
            {
                var popover = textBoxPopover = new Gtk.Popover(anchor) { Position = Gtk.PositionType.Bottom };
                popover.Add(scroller);
                popover.Closed += (_, _) => finishBoxEdit?.Invoke(true);
            }
        }

        var original = working;
        var start = canvas.ToScreen(point);
        var end = canvas.ToScreen(new PointF(point.X + bounds.Width, point.Y + bounds.Height));
        int width = Math.Clamp((int)(end.X - start.X), 80, 1000);
        int height = Math.Clamp((int)(end.Y - start.Y), 36, 700);
        if (existing == null)
        {
            float pixelsPerUnit = (end.X - start.X) / bounds.Width;
            bounds = new SizeF(width / pixelsPerUnit, height / pixelsPerUnit);
        }
        textBoxScroller!.SetSizeRequest(width, height);
        textBoxInput.Buffer.Text = (string?)existing?["Text"] ?? "";
        finishBoxEdit = save =>
        {
            finishBoxEdit = null;
            string text = textBoxInput.Buffer.Text.Trim();
            textBoxWindow?.Hide();
            textBoxPopover?.Popdown();
            if (!save || designerClosing || IsDisposed || !ReferenceEquals(working, original) ||
                text.Length == 0 || !CanEditEquipment()) return;
            Edit(() =>
            {
                working["CanvasLabels"] ??= new JsonArray();
                var labels = working["CanvasLabels"]!.AsArray();
                if (existing == null)
                    labels.Add(new JsonObject
                    {
                        ["Id"] = Guid.NewGuid().ToString("N"),
                        ["X"] = point.X, ["Y"] = point.Y, ["Text"] = text, ["FontSize"] = 16f,
                        ["BoxWidth"] = bounds.Width, ["BoxHeight"] = bounds.Height
                    });
                else
                {
                    if (!labels.Contains(existing) || (string?)existing["Text"] == text) return;
                    existing["Text"] = text;
                }
                RefreshTopology();
                RecordLayout();
            });
        };

        if (textBoxWindow is { } windowEditor)
        {
            var screen = canvas.PointToScreen(start);
            windowEditor.Move((int)screen.X, (int)screen.Y);
            windowEditor.Resize(width, height);
            windowEditor.Show();
            windowEditor.Move((int)screen.X, (int)screen.Y);
            windowEditor.Present();
        }
        else
        {
            textBoxPopover!.PointingTo = new Gdk.Rectangle((int)start.X, (int)start.Y, 1, 1);
            textBoxPopover.Popup();
        }
        textBoxInput.GrabFocus();
        toolStatus.Text = "Type in the text box. Ctrl+Enter saves, Escape cancels.";
    }
}
#endif
