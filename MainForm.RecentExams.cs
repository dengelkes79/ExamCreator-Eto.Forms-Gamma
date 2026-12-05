using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Eto.Forms;

namespace ExamCreator_Eto.Forms;

public sealed partial class MainForm
{
    private const int RecentExamLimit = 10;
    private static readonly StringComparer ExamPathComparer =
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    private static string RecentExamsPath => Path.Combine(Path.GetDirectoryName(AutoSaveSettingsPath)!, "recent-exams.json");
    private readonly List<string> recentExamPaths = ReadRecentExamPaths();

    private static List<string> ReadRecentExamPaths()
    {
        try
        {
            if (!File.Exists(RecentExamsPath)) return [];
            return (JsonSerializer.Deserialize<string[]>(File.ReadAllText(RecentExamsPath)) ?? [])
                .Where(path => !string.IsNullOrWhiteSpace(path) && Path.IsPathFullyQualified(path))
                .Distinct(ExamPathComparer).Take(RecentExamLimit).ToList();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            return [];
        }
    }

    private void RememberRecentExam(string path)
    {
        string fullPath = Path.GetFullPath(path);
        if (recentExamPaths.Count > 0 && ExamPathComparer.Equals(recentExamPaths[0], fullPath)) return;

        recentExamPaths.RemoveAll(item => ExamPathComparer.Equals(item, fullPath));
        recentExamPaths.Insert(0, fullPath);
        if (recentExamPaths.Count > RecentExamLimit)
            recentExamPaths.RemoveAt(RecentExamLimit);

        string temporary = RecentExamsPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(RecentExamsPath)!);
            try
            {
                File.WriteAllText(temporary, JsonSerializer.Serialize(recentExamPaths));
                File.Move(temporary, RecentExamsPath, overwrite: true);
            }
            finally { File.Delete(temporary); }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            status.Text = "The recent exams list could not be saved.";
        }
    }

    private SubMenuItem CreateRecentExamsMenu()
    {
        var menu = new SubMenuItem { Text = "Open Recent Exam" };
        void Refresh()
        {
            menu.Items.Clear();
            if (recentExamPaths.Count == 0)
                menu.Items.Add(new ButtonMenuItem { Text = "No recent exams", Enabled = false });

            foreach (string path in recentExamPaths)
            {
                string name = Path.GetFileName(path);
                bool duplicateName = recentExamPaths.Count(item =>
                    ExamPathComparer.Equals(Path.GetFileName(item), name)) > 1;
                var entry = new ButtonMenuItem
                {
                    Text = (duplicateName ? $"{name} ({Path.GetDirectoryName(path)})" : name)
                        .Replace("&", "&&", StringComparison.Ordinal)
                };
                entry.Click += (_, _) =>
                {
                    if (exam?.Path is { } active && ExamPathComparer.Equals(active, path)) return;
                    if (!File.Exists(path))
                    {
                        MessageBox.Show(this, $"This exam is unavailable at its last known location.\n\n{path}", "Recent Exam Unavailable");
                        return;
                    }
                    if (!CanDiscardChanges()) return;
                    try { LoadExam(path); }
                    catch (Exception error) { MessageBox.Show(this, error.Message, "Could not open exam"); }
                };
                menu.Items.Add(entry);
            }
        }

        Refresh();
        menu.Opening += (_, _) => Refresh();
        return menu;
    }
}
