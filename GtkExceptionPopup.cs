#if !ETO_WPF
using System;
using Eto.Forms;

namespace ExamCreator_Eto.Forms;

internal static class GtkExceptionPopup
{
    internal static void Report(Window? owner, string title, Exception error)
    {
        Console.Error.WriteLine($"[{DateTimeOffset.Now:O}] {title}: {error}");
        if (owner == null) return;
        string reason = error.GetBaseException().Message;
        Application.Instance.AsyncInvoke(() =>
        {
            if (!owner.IsDisposed && owner.Visible)
                MessageBox.Show(owner, reason, title, MessageBoxButtons.OK, MessageBoxType.Error);
        });
    }
}
#endif
