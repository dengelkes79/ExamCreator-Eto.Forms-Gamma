#if !ETO_WPF
using Eto.Forms;

namespace ExamCreator_Eto.Forms;

internal static class GtkWindowControls
{
    internal static void UseIndependentTitleBar(Form window)
    {
        if (window.ControlObject is not Gtk.Window native) return;

        // GNOME omits the minimize control for transient windows. The designer
        // still tracks and closes its separate tool and device windows.
        if (window.Owner != null) window.Owner = null;
        window.Minimizable = true;
        window.Maximizable = true;
        native.Titlebar = new Gtk.HeaderBar
        {
            Title = window.Title,
            ShowCloseButton = true,
            DecorationLayout = ":minimize,maximize,close",
            Visible = true
        };
    }
}
#endif
