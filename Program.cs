using System;
using Eto.Forms;

namespace ExamCreator_Eto.Forms;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args is ["--verify", var verifyPath])
        {
            var exam = ExamDocument.Open(verifyPath);
            var questions = exam.Questions;
            if (questions.Length == 0) return 1;
            Console.WriteLine($"{exam.Title}: {questions.Length} questions, {exam.Entries("PracticeSets").Length} practice sets.");
            return 0;
        }
#if ETO_WPF
        var app = new Application(Eto.Platforms.Wpf);
#else
        if (OperatingSystem.IsLinux() &&
            System.IO.Path.GetDirectoryName(Environment.GetEnvironmentVariable("DOTNET_DbgMiniDumpName")) is { Length: > 0 } dumpDirectory)
        {
            try
            {
                System.IO.Directory.CreateDirectory(dumpDirectory,
                    System.IO.UnixFileMode.UserRead | System.IO.UnixFileMode.UserWrite | System.IO.UnixFileMode.UserExecute);
            }
            catch (Exception error) when (error is System.IO.IOException or UnauthorizedAccessException)
            {
                Console.Error.WriteLine($"Could not prepare GTK crash diagnostics: {error}");
            }
        }
        var app = new Application(Eto.Platforms.Gtk);
#endif
        var form = new MainForm();
        if (args is [var path]) form.LoadExam(path);
        app.Run(form);
        return 0;
    }
}
