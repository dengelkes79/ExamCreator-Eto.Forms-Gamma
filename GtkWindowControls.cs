#if !ETO_WPF
using System;
using System.IO;
using System.Text.Json;
using Eto.Forms;

namespace ExamCreator_Eto.Forms;

internal static class GtkWindowControls
{
    internal static void UseIndependentTitleBar(Form window, string placementKey)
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
        RememberPlacement(window, native, placementKey);
    }
    private sealed record Placement(int Width, int Height, int? X, int? Y, bool Maximized);

    private static void RememberPlacement(Form window, Gtk.Window native, string key)
    {
        // Wayland leaves absolute toplevel placement to the compositor.
        bool canPosition = native.Display.Name.Contains(':');
        string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "CertExamStudio-Gamma", "window-placement", key + ".json");
        Placement? saved = null;
        try
        {
            if (File.Exists(path)) saved = JsonSerializer.Deserialize<Placement>(File.ReadAllText(path));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            Console.Error.WriteLine($"Could not read window placement: {error.Message}");
        }

        if (saved is { Width: > 0, Height: > 0 })
        {
            native.SetDefaultSize(saved.Width, saved.Height);
            native.Resize(saved.Width, saved.Height);
            if (canPosition && saved.X is int x && saved.Y is int y)
                native.Move(x, y);
        }

        native.GetSize(out int normalWidth, out int normalHeight);
        int normalX = saved?.X ?? 0, normalY = saved?.Y ?? 0;
        bool maximized = saved?.Maximized == true;
        bool restoringMaximized = maximized;
        bool waitingForMaximize = maximized;
        bool closing = false;
        if (maximized) native.Maximize();
        native.Shown += (_, _) =>
        {
            closing = false;
            if (waitingForMaximize)
                Application.Instance.AsyncInvoke(() =>
                {
                    if (!closing && !window.IsDisposed) native.Maximize();
                });
        };

        void CaptureNormalBounds()
        {
            if (closing || restoringMaximized || maximized || native.IsMaximized ||
                native.Window?.State.HasFlag(Gdk.WindowState.Iconified) == true) return;
            native.GetSize(out int width, out int height);
            if (width > 0 && height > 0) (normalWidth, normalHeight) = (width, height);
            if (canPosition) native.GetPosition(out normalX, out normalY);
        }

        native.SizeAllocated += (_, _) => CaptureNormalBounds();
        native.ConfigureEvent += (_, _) => CaptureNormalBounds();
        native.WindowStateEvent += (_, e) =>
        {
            if (e.Event.NewWindowState.HasFlag(Gdk.WindowState.Iconified)) return;
            bool isMaximized = e.Event.NewWindowState.HasFlag(Gdk.WindowState.Maximized);
            if (waitingForMaximize)
            {
                if (isMaximized) waitingForMaximize = false;
                return;
            }
            bool wasMaximized = maximized;
            maximized = isMaximized;
            if (wasMaximized && !maximized && restoringMaximized)
            {
                Application.Instance.AsyncInvoke(() =>
                {
                    if (closing || window.IsDisposed || native.IsMaximized) return;
                    native.Resize(normalWidth, normalHeight);
                    if (canPosition) native.Move(normalX, normalY);
                    restoringMaximized = false;
                });
            }
        };
        window.Closing += (_, _) =>
        {
            closing = true;
            string temporary = path + ".tmp";
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(temporary, JsonSerializer.Serialize(new Placement(normalWidth, normalHeight,
                    canPosition ? normalX : saved?.X, canPosition ? normalY : saved?.Y, maximized)));
                File.Move(temporary, path, overwrite: true);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                Console.Error.WriteLine($"Could not save window placement: {error.Message}");
            }
        };
    }

}
#endif
