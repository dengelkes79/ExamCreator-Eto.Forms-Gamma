using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using Eto.Drawing;
using Eto.Forms;
#if ETO_WPF
using System.Windows.Interop;
using CertExamStudio_V2._0;
#else
using System.Threading.Tasks;
#endif

namespace ExamCreator_Eto.Forms;

public sealed partial class MainForm
{
    private static bool CanPreviewPlacement(JsonObject question) =>
        ExamDocument.Flag(question, "IsSelectPlace") && question["Pbq"] is JsonObject data &&
        !string.IsNullOrEmpty(ExamDocument.Value(data, "Background"));

    private Control? CreateCandidate(JsonObject question)
    {
        if (!CanPreviewPlacement(question)) return null;
#if ETO_WPF
        var data = question["Pbq"]!.Deserialize<SelectPlaceData>()!;
        var preview = new NativeControlHost(new SelectPlacePlacementView(data, authoring: false));
        disposeStudentPreview = preview.Dispose;
        return preview;
#else
        var preview = new WebView();
        disposeStudentPreview = preview.Dispose;
        LoadPlacementPage(preview, question, authoring: false);
        return preview;
#endif
    }

    private Button? CreateDesignerButton(JsonObject question)
    {
#if ETO_WPF
        if (!ExamDocument.Flag(question, "IsSelectPlace")) return null;
#else
        if (!CanPreviewPlacement(question)) return null;
#endif
        var edit = new Button { Text = "Open Select and Place Designer..." };
        edit.Click += (_, _) => OpenPlacementDesigner(question);
        return edit;
    }

    private void ApplyPlacement(JsonObject question, JsonObject placement)
    {
        if (exam?.UpdatePlacement(question, placement) != true) return;
        InvalidateQuestionPreview();
        RefreshExamTitle();
        status.Text = "PBQ changes applied. Use File > Save Exam Copy to keep them.";
    }

    private void OpenPlacementDesigner(JsonObject question)
    {
#if ETO_WPF
        var editor = new SelectPlaceEditor(question["Pbq"]?.Deserialize<SelectPlaceData>());
        new WindowInteropHelper(editor).Owner = NativeHandle;
        if (editor.ShowDialog() != true) return;
        try { ApplyPlacement(question, JsonSerializer.SerializeToNode(editor.Result)!.AsObject()); }
        catch (Exception error) { MessageBox.Show(this, error.Message, "Could not apply PBQ changes"); }
#else
        using var editor = new Dialog
        {
            Title = "Select and Place | PBQ Designer",
            ClientSize = new Size(1140, 740),
            MinimumSize = new Size(660, 450)
        };
        var view = new WebView();
        var apply = new Button { Text = "Apply", Enabled = false };
        var cancel = new Button { Text = "Cancel" };
        var buttons = new StackLayout
        {
            Orientation = Orientation.Horizontal, Spacing = 8, Items = { apply, cancel }
        };
        editor.Content = new TableLayout
        {
            Padding = 10, Spacing = new Size(0, 8),
            Rows =
            {
                new TableRow(new TableCell(view, true)) { ScaleHeight = true },
                new TableRow(new TableCell(new Panel { Content = buttons }, true))
            }
        };
        editor.AbortButton = cancel;
        string? prefix = null;
        TaskCompletionSource<string>? pending = null;
        view.MessageReceived += (_, message) =>
        {
            if (prefix is { } key && message.Message.StartsWith(key, StringComparison.Ordinal))
                pending?.TrySetResult(message.Message[key.Length..]);
        };
        view.DocumentLoaded += (_, _) => apply.Enabled = true;
        cancel.Click += (_, _) => editor.Close();
        editor.Closing += (_, eventArgs) => { if (pending != null) eventArgs.Cancel = true; };
        apply.Click += async (_, _) =>
        {
            apply.Enabled = cancel.Enabled = false;
            var completion = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            pending = completion;
            prefix = "certexam-placement:" + Guid.NewGuid().ToString("N") + ":";
            bool applied = false;
            try
            {
                await view.ExecuteScriptAsync($"window.sendPlacementRegions({JsonSerializer.Serialize(prefix)});");
                string payload = await completion.Task.WaitAsync(TimeSpan.FromSeconds(5));
                if (JsonNode.Parse(payload) is not JsonArray regions)
                    throw new InvalidDataException("The PBQ editor returned an invalid region list.");
                var data = question["Pbq"]!.DeepClone().AsObject();
                data["Objects"] = regions;
                ApplyPlacement(question, data);
                applied = true;
            }
            catch (TimeoutException) { MessageBox.Show(editor, "Wait for the designer to finish loading and try again.", "Could not apply PBQ changes"); }
            catch (Exception error) { MessageBox.Show(editor, error.Message, "Could not apply PBQ changes"); }
            finally
            {
                pending = null;
                prefix = null;
                if (applied) editor.Close();
                else apply.Enabled = cancel.Enabled = true;
            }
        };
        editor.Shown += (_, _) => LoadPlacementPage(view, question, authoring: true);
        editor.ShowModal(this);
#endif
    }

#if !ETO_WPF
    private static void LoadPlacementPage(WebView view, JsonObject question, bool authoring)
    {
        using var stream = typeof(MainForm).Assembly.GetManifestResourceStream("SelectPlacePreview.html")!;
        using var reader = new StreamReader(stream);
        const string designerTabs = """
            <nav id="tabs" role="tablist" aria-label="Select and Place Designer">
              <button id="design" type="button" role="tab" aria-selected="false">Question Design</button>
              <button id="solution" type="button" role="tab" aria-selected="false">Solution</button>
              <button id="preview" type="button" role="tab" aria-selected="true">Student Preview</button>
            </nav>
            """;
        string html = reader.ReadToEnd()
            .Replace("__DESIGNER_TABS__", authoring ? designerTabs : "")
            .Replace("__AUTHORING__", authoring ? "true" : "false")
            .Replace("__QUESTION_JSON__", JsonSerializer.Serialize(question));
        view.LoadHtml(html, new Uri("about:blank"));
    }
#endif
}
