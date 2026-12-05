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
    private readonly CheckCommand autoSave = new() { MenuText = "Auto Save" };
    private readonly UITimer autoSaveTimer = new();
    private int autoSaveMinutes = 5;
    private bool autoSaveEnabled;
    private bool writingExam;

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
        if (exam is not { } current || writingExam) return;
        using var dialog = new SaveFileDialog
        {
            FileName = current.Path == null ? "New Exam.cesx" : Path.GetFileName(current.Path)
        };
        dialog.Filters.Add(new FileFilter("CertExam Studio exam", ".cesx"));
        if (dialog.ShowDialog(this) != DialogResult.Ok) return;
        string path = dialog.FileName;
        if (!path.EndsWith(".cesx", StringComparison.OrdinalIgnoreCase)) path += ".cesx";
        bool replace = File.Exists(path);
        if (replace && MessageBox.Show(this, $"Replace {Path.GetFileName(path)}?", "Save Exam As",
            MessageBoxButtons.YesNo) != DialogResult.Yes) return;
        SaveWithStatus(current, () => current.SaveAs(path, overwrite: replace));
    }

    private void SaveWithStatus(ExamDocument current, Action write)
    {
        writingExam = true;
        try
        {
            write();
            RefreshExamTitle();
            status.Text = "Saved: " + Path.GetFileName(current.Path);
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
        using var dialog = new Dialog { Title = "Auto Save Interval", ClientSize = new Size(365, 130) };
        var interval = new NumericStepper { MinValue = 1, MaxValue = 30, DecimalPlaces = 0, Value = autoSaveMinutes };
        var enable = ActionButton("Enable Auto Save", () =>
        {
            autoSaveMinutes = (int)interval.Value;
            autoSaveEnabled = true;
            dialog.Close();
            ConfigureAutoSaveTimer();
            RememberAutoSave();
            status.Text = exam is { Path: null } ? "Auto Save is waiting for the first Save As."
                : $"Auto Save enabled every {autoSaveMinutes} minute(s).";
        });
        var cancel = ActionButton("Cancel", dialog.Close);
        dialog.DefaultButton = enable;
        dialog.AbortButton = cancel;
        dialog.Content = new StackLayout
        {
            Padding = 14, Spacing = 8, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Items = { Heading("Save interval in minutes"), interval, ButtonRow(enable, cancel) }
        };
        dialog.ShowModal(this);
    }

    private void TryAutoSave()
    {
        if (!autoSaveEnabled || writingExam || exam is not { IsDirty: true } current) return;
        if (current.Path == null)
        {
            status.Text = "Auto Save is waiting for the first Save As.";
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
