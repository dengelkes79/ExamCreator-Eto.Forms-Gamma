using System;
using System.IO;
using System.Text.Json;
using Eto.Drawing;
using Eto.Forms;

namespace ExamCreator_Eto.Forms;

public sealed partial class MainForm
{
    private readonly Command saveExam = new() { MenuText = "Save", Enabled = false };
    private readonly Command saveAs = new() { MenuText = "Save As…", Enabled = false };
    private readonly CheckCommand autoSave = new() { MenuText = "Enabled" };
    private readonly Command autoSaveInterval = new() { MenuText = "Interval…" };
    private readonly UITimer autoSaveTimer = new();
    private int autoSaveMinutes = 5;
    private bool autoSaveEnabled;
    private bool writingExam;
    private bool choosingExamPath;

    private sealed record AutoSaveSettings(bool Enabled, int Minutes);

    private static string AutoSaveSettingsPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "CertExamStudio-Gamma", "autosave-settings.json");

    private void ConfigureFileCommands()
    {
        var modifier = Application.Instance.CommonModifier;
        saveExam.Shortcut = modifier | Keys.S;
        saveAs.Shortcut = modifier | Keys.Shift | Keys.S;
        printExam.Shortcut = modifier | Keys.P;
        saveExam.Executed += (_, _) => SaveActiveExam();
        saveAs.Executed += (_, _) => SaveExamAs();
        saveCopy.Executed += (_, _) => SaveExamCopy();
        printExam.Executed += (_, _) => PrintExam();
        autoSave.Executed += (_, _) => ToggleAutoSave();
        autoSaveInterval.Executed += (_, _) => ChooseAutoSaveInterval();
        autoSaveTimer.Elapsed += (_, _) => TryAutoSave();
        Closed += (_, _) =>
        {
            autoSaveTimer.Stop();
            autoSaveTimer.Dispose();
        };
        try
        {
            if (File.Exists(AutoSaveSettingsPath) &&
                JsonSerializer.Deserialize<AutoSaveSettings>(File.ReadAllText(AutoSaveSettingsPath)) is { } settings)
            {
                autoSaveEnabled = settings.Enabled;
                autoSaveMinutes = Math.Clamp(settings.Minutes, 1, 30);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            autoSaveEnabled = false;
        }
        ConfigureAutoSaveTimer();
    }

    private void SaveActiveExam()
    {
        if (exam is not { } current || writingExam) return;
        if (current.Path == null)
        {
            SaveExamAs();
            return;
        }
        SaveWithStatus(current, () => current.SaveActive(backup: false));
    }

    private void SaveExamAs()
    {
        if (exam is not { } current || writingExam || choosingExamPath) return;
        choosingExamPath = true;
        try
        {
            using var dialog = new SaveFileDialog
            {
                FileName = current.Path == null ? "New Exam.cesx" : Path.GetFileName(current.Path)
            };
            dialog.Filters.Add(new FileFilter("CertExam Studio exam", ".cesx"));
            if (dialog.ShowDialog(this) != DialogResult.Ok || exam != current) return;
            string path = dialog.FileName;
            if (!path.EndsWith(".cesx", StringComparison.OrdinalIgnoreCase)) path += ".cesx";
            bool replace = File.Exists(path);
            if (replace && MessageBox.Show(this, $"Replace {Path.GetFileName(path)}?", "Save Exam As",
                MessageBoxButtons.YesNo) != DialogResult.Yes) return;
            SaveWithStatus(current, () => current.SaveAs(path, overwrite: replace));
        }
        finally { choosingExamPath = false; }
    }

    private void SaveWithStatus(ExamDocument current, Action write)
    {
        writingExam = true;
        try
        {
            write();
            RefreshExamTitle();
            status.Text = "Saved: " + Path.GetFileName(current.Path);
            if (current.Path is { } path) RememberRecentExam(path);
        }
        catch (Exception error) { MessageBox.Show(this, error.Message, "Could Not Save Exam"); }
        finally { writingExam = false; }
    }

    private void ConfigureAutoSaveTimer()
    {
        autoSaveTimer.Stop();
        autoSave.Checked = autoSaveEnabled;
        if (!autoSaveEnabled) return;
        autoSaveTimer.Interval = TimeSpan.FromMinutes(autoSaveMinutes).TotalSeconds;
        autoSaveTimer.Start();
    }

    private void ToggleAutoSave()
    {
        if (autoSaveEnabled)
        {
            autoSaveEnabled = false;
            ConfigureAutoSaveTimer();
            RememberAutoSave();
            status.Text = "Auto Save disabled";
            return;
        }

        autoSave.Checked = false;
        ChooseAutoSaveInterval(enableOnConfirm: true);
    }

    private void ChooseAutoSaveInterval(bool enableOnConfirm = false)
    {
        using var dialog = new Dialog
        {
            Title = "Auto Save Interval", ClientSize = new Size(365, 140), Resizable = false
        };
        var interval = new Slider
        {
            MinValue = 1, MaxValue = 30, Value = autoSaveMinutes,
            TickFrequency = 1, SnapToTick = true
        };
        var minutes = Heading($"Minutes: {interval.Value}");
        interval.ValueChanged += (_, _) => minutes.Text = $"Minutes: {interval.Value}";
        var ok = ActionButton("OK", () =>
        {
            autoSaveMinutes = interval.Value;
            autoSaveEnabled |= enableOnConfirm;
            ConfigureAutoSaveTimer();
            RememberAutoSave();
            status.Text = !autoSaveEnabled ? $"Auto Save interval set to {autoSaveMinutes} minute(s)." :
                exam is { Path: null } ? $"Auto Save will ask for a filename in {autoSaveMinutes} minute(s)." :
                $"Auto Save enabled every {autoSaveMinutes} minute(s).";
            dialog.Close();
        });
        var cancel = ActionButton("Cancel", dialog.Close);
        dialog.DefaultButton = ok;
        dialog.AbortButton = cancel;
        dialog.Content = new TableLayout
        {
            Padding = 14, Spacing = new Size(0, 8),
            Rows =
            {
                new TableRow(minutes),
                new TableRow(new TableCell(interval, true)) { ScaleHeight = true },
                new TableRow(new TableCell(null, true), ok, cancel)
            }
        };
        dialog.ShowModal(this);
    }

    private void TryAutoSave()
    {
        if (!autoSaveEnabled || writingExam || choosingExamPath || closingWorkspace || exam is not { IsDirty: true } current) return;
        if (current.Path == null)
        {
            autoSaveTimer.Stop();
            try
            {
                SaveExamAs();
                if (exam == current)
                    status.Text = current.Path == null
                        ? "Auto Save will ask for a filename again at the next interval."
                        : $"Auto saved at {DateTime.Now:T}";
            }
            finally
            {
                if (!closingWorkspace) ConfigureAutoSaveTimer();
            }
            return;
        }

        writingExam = true;
        try
        {
            current.SaveActive(backup: true);
            RefreshExamTitle();
            status.Text = $"Auto saved at {DateTime.Now:T}";
        }
        catch (Exception error)
        {
            autoSaveEnabled = false;
            ConfigureAutoSaveTimer();
            RememberAutoSave();
            MessageBox.Show(this, "Auto Save stopped. Your edits are still open.\n\n" + error.Message, "Auto Save Failed");
        }
        finally { writingExam = false; }
    }

    private void RememberAutoSave()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(AutoSaveSettingsPath)!);
            File.WriteAllText(AutoSaveSettingsPath, JsonSerializer.Serialize(new AutoSaveSettings(autoSaveEnabled, autoSaveMinutes)));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, error.Message, "Could Not Remember Auto Save Settings");
        }
    }
}
