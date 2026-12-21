using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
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

    private Control CreateRichQuestionEditor(ExamDocument current, JsonObject question)
    {
        using var stream = typeof(MainForm).Assembly.GetManifestResourceStream("QuestionEditor.html")!;
        using var reader = new StreamReader(stream);
        string[] choices = (question["Choices"] as JsonArray)?.Select(node => (string?)node ?? "").ToArray() ?? [];
        var packages = question["ChoiceRich"] as JsonArray;
        bool showChoices = ExamDocument.HasChoiceAnswers(question);
        int count = showChoices ? ExamDocument.ChoiceCount(question) : 0;
        bool active = true;
        var initial = new
        {
            stem = ExamRichReader.SafeFragment(ExamDocument.Value(question, "StemRich"), ExamDocument.Value(question, "Stem")),
            explanation = ExamRichReader.SafeFragment(ExamDocument.Value(question, "ExplanationRich"), ExamDocument.Value(question, "Explanation")),
            multiple = ExamDocument.Flag(question, "MultipleSelect"),
            showChoices,
            choices = Enumerable.Range(0, count).Select(index =>
            {
                string text = choices.ElementAtOrDefault(index) ?? "";
                string? package = index < packages?.Count ? (string?)packages[index] : null;
                return new { text, rich = !string.IsNullOrEmpty(package) ? ExamRichReader.SafeFragment(package, text) : null };
            }),
            correct = question["Correct"] as JsonArray ?? new JsonArray()
        };
        string page = reader.ReadToEnd().Replace("/*EXAM_DATA*/ null", JsonSerializer.Serialize(initial), StringComparison.Ordinal);
        var browser = CreateHtmlView(page, payload =>
        {
            if (!active || exam != current || !current.Questions.Contains(question)) return;
            if (payload.Length > 8 * 1024 * 1024)
            {
                status.Text = "Question edit is too large to save.";
                return;
            }
            try
            {
                if (JsonNode.Parse(payload) is not JsonObject edit || TryOpenQuestionLink(edit)) return;
                if (edit["field"]?.GetValue<string>() is ("Stem" or "Explanation") && edit["html"] is JsonValue html)
                    current.UpdateQuestionRichText(question, edit["field"]!.GetValue<string>(), html.GetValue<string>());
                else if (showChoices && edit["choiceIndex"] is JsonValue index && edit["html"] is JsonValue choiceHtml)
                    current.UpdateRichChoice(question, index.GetValue<int>(), choiceHtml.GetValue<string>());
                else if (showChoices && edit["choices"] is JsonArray answers && edit["correct"] is JsonArray correct)
                    current.UpdateQuestionChoiceRows(question, answers, correct, ExamDocument.Flag(question, "MultipleSelect"));
                else return;
                RefreshExamTitle();
                InvalidateQuestionPreview();
            }
            catch (Exception error) when (error is JsonException or InvalidDataException or InvalidOperationException or ArgumentException)
            {
                status.Text = "Question edit could not be applied: " + error.Message;
            }
        }, out var dispose);
        disposeQuestionBrowser = () =>
        {
            active = false;
            dispose?.Invoke();
        };
        return browser;
    }

    private static Control CreateHtmlView(string page, Action<string>? onEdit, out Action dispose,
        Action<Action>? onPrintReady = null, Func<string, string?>? onPreviewRequest = null)
    {
#if ETO_WPF
        var webView = new Microsoft.Web.WebView2.Wpf.WebView2();
        var host = new NativeControlHost(webView);
        bool started = false;
        bool disposed = false;
        dispose = () =>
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
                // WebView2's default profile is beside the executable (or dotnet host),
                // which can be read-only. Store browser data in the current user's profile.
                string userData = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "CertExamStudio", "Gamma", "WebView2");
                Directory.CreateDirectory(userData);
                var environment = await Microsoft.Web.WebView2.Core.CoreWebView2Environment.CreateAsync(userDataFolder: userData);
                if (disposed) return;
                await webView.EnsureCoreWebView2Async(environment);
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
                    if (args.Source != address) return;
                    string payload = args.TryGetWebMessageAsString();
                    onEdit?.Invoke(payload);
                    if (!disposed && onPreviewRequest?.Invoke(payload) is { } reply)
                        core.PostWebMessageAsJson(reply);
                };
                if (onPrintReady != null)
                    core.NavigationCompleted += (_, args) =>
                    {
                        if (args.IsSuccess && !disposed)
                            onPrintReady(() => core.ShowPrintUI(Microsoft.Web.WebView2.Core.CoreWebView2PrintDialogKind.System));
                    };
                core.Navigate(address);
            }
            catch (Exception error)
            {
                if (!disposed) MessageBox.Show(host.ParentWindow, error.Message, "Could not open the document view");
            }
        };
        return host;
#else
        var view = new WebView();
        dispose = view.Dispose;
        view.OpenNewWindow += (_, args) => args.Cancel = true;
        view.DocumentLoading += (_, args) =>
        {
            if (args.Uri != null && args.Uri.Scheme is "http" or "https")
                args.Cancel = true;
        };
        view.MessageReceived += (_, args) =>
        {
            onEdit?.Invoke(args.Message);
            if (onPreviewRequest?.Invoke(args.Message) is { } reply)
                _ = view.ExecuteScriptAsync($"window.receivePreviewReply?.({reply});");
        };
        if (onPrintReady != null)
            view.DocumentLoaded += (_, _) => onPrintReady(() => view.ExecuteScript("window.print();"));
        view.LoadHtml(page);
        return view;
#endif
    }
}
