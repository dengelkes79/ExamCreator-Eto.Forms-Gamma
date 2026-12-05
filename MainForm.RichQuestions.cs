using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml;
using Eto.Forms;

namespace ExamCreator_Eto.Forms;

public sealed partial class MainForm
{
    private Action? disposeQuestionBrowser;

    private void ReleaseQuestionBrowser()
    {
        questionView.Content = null;
        disposeQuestionBrowser?.Invoke();
        disposeQuestionBrowser = null;
    }

    private static string RichFragment(string? encoded, string plain)
    {
        try
        {
            return ExamRichReader.Fragment(string.IsNullOrEmpty(encoded) ? null : Convert.FromBase64String(encoded), plain);
        }
        catch (Exception error) when (error is FormatException or InvalidDataException or IOException or XmlException)
        {
            return ExamRichReader.Fragment(null, plain);
        }
    }

    private Control CreateRichQuestionEditor(ExamDocument current, JsonObject question)
    {
        using var stream = typeof(MainForm).Assembly.GetManifestResourceStream("QuestionEditor.html")!;
        using var reader = new StreamReader(stream);
        string[] choices = (question["Choices"] as JsonArray)?.Select(node => (string?)node ?? "").ToArray() ?? [];
        var packages = question["ChoiceRich"] as JsonArray;
        bool showChoices = ExamDocument.AnswerType(question) is "Single select" or "Multiple select";
        int count = showChoices ? (choices.Length == 0 ? 4 : Math.Max(2, choices.Length)) : 0;
        var initial = new
        {
            stem = RichFragment(ExamDocument.Value(question, "StemRich"), ExamDocument.Value(question, "Stem")),
            explanation = RichFragment(ExamDocument.Value(question, "ExplanationRich"), ExamDocument.Value(question, "Explanation")),
            multiple = ExamDocument.Flag(question, "MultipleSelect"),
            showChoices,
            choices = Enumerable.Range(0, count).Select(index =>
            {
                string text = choices.ElementAtOrDefault(index) ?? "";
                string? package = index < packages?.Count ? (string?)packages[index] : null;
                return new { text, rich = !string.IsNullOrEmpty(package) ? RichFragment(package, text) : null };
            }),
            correct = question["Correct"] as JsonArray ?? new JsonArray()
        };
        string page = reader.ReadToEnd().Replace("/*EXAM_DATA*/ null", JsonSerializer.Serialize(initial), StringComparison.Ordinal);
        return CreateQuestionWebView(page, payload =>
        {
            if (exam != current || !current.Questions.Contains(question)) return;
            if (payload.Length > 8 * 1024 * 1024)
            {
                status.Text = "Question edit is too large to save.";
                return;
            }
            try
            {
                if (JsonNode.Parse(payload) is not JsonObject edit) return;
                if (edit["field"]?.GetValue<string>() is ("Stem" or "Explanation") && edit["html"] is JsonValue html)
                    current.UpdateQuestionRichText(question, edit["field"]!.GetValue<string>(), html.GetValue<string>());
                else if (showChoices && edit["choiceIndex"] is JsonValue index && edit["html"] is JsonValue choiceHtml)
                    current.UpdateRichChoice(question, index.GetValue<int>(), choiceHtml.GetValue<string>());
                else if (showChoices && edit["choices"] is JsonArray answers && edit["correct"] is JsonArray correct)
                {
                    bool multiple = ExamDocument.Flag(edit, "multiple");
                    bool typeChanged = multiple != ExamDocument.Flag(question, "MultipleSelect");
                    current.UpdateQuestionChoiceRows(question, answers, correct, multiple);
                    if (typeChanged && selected is { Data: { } data } node && data == question)
                        properties.Content = CreateQuestionProperties(current, node, question);
                }
                else return;
                previewLoaded = false;
                candidateView.Content = null;
                RefreshExamTitle();
                LoadPreview();
            }
            catch (Exception error) when (error is JsonException or InvalidDataException or InvalidOperationException or ArgumentException)
            {
                status.Text = "Question edit could not be applied: " + error.Message;
            }
        });
    }

    private Control CreateQuestionWebView(string page, Action<string> onEdit)
    {
#if ETO_WPF
        var webView = new Microsoft.Web.WebView2.Wpf.WebView2();
        var host = new NativeControlHost(webView);
        bool started = false;
        bool disposed = false;
        disposeQuestionBrowser = () =>
        {
            disposed = true;
            webView.Dispose();
            host.Dispose();
        };
        webView.Loaded += async (_, _) =>
        {
            if (started) return;
            started = true;
            try
            {
                await webView.EnsureCoreWebView2Async();
                if (disposed) return;
                var core = webView.CoreWebView2;
                const string address = "https://question-editor.invalid/editor";
                core.AddWebResourceRequestedFilter(address, Microsoft.Web.WebView2.Core.CoreWebView2WebResourceContext.Document);
                core.WebResourceRequested += (_, args) =>
                {
                    args.Response = core.Environment.CreateWebResourceResponse(
                        new MemoryStream(Encoding.UTF8.GetBytes(page), writable: false), 200, "OK",
                        "Content-Type: text/html; charset=utf-8");
                };
                core.Settings.AreDevToolsEnabled = false;
                core.NewWindowRequested += (_, args) => args.Handled = true;
                core.NavigationStarting += (_, args) =>
                    args.Cancel = args.Uri != address;
                core.WebMessageReceived += (_, args) =>
                {
                    if (args.Source == address) onEdit(args.TryGetWebMessageAsString());
                };
                core.Navigate(address);
            }
            catch (Exception error)
            {
                if (!disposed) MessageBox.Show(host.ParentWindow, error.Message, "Could not open the question editor");
            }
        };
        return host;
#else
        var view = new WebView();
        disposeQuestionBrowser = view.Dispose;
        view.OpenNewWindow += (_, args) => args.Cancel = true;
        view.DocumentLoading += (_, args) =>
        {
            if (args.Uri != null && args.Uri.Scheme is "http" or "https")
                args.Cancel = true;
        };
        view.MessageReceived += (_, args) => onEdit(args.Message);
        view.LoadHtml(page);
        return view;
#endif
    }
}
