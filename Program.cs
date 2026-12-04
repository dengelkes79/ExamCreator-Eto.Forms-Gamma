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
        var app = new Application(Eto.Platforms.Gtk);
#endif
        var form = new MainForm();
        if (args is [var path]) form.LoadExam(path);
        app.Run(form);
        return 0;
    }
}
