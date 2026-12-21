using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using Eto.Drawing;
using Eto.Forms;
using System.Threading.Tasks;
#if ETO_WPF
using System.Windows.Interop;
using CertExamStudio_V2._0;
#endif

namespace ExamCreator_Eto.Forms;

public sealed partial class MainForm
{
    private Control? CreateCandidate(JsonObject question)
    {
        if (question["LogAnalysis"] is JsonObject) return CreateReviewCandidate(question);
        if (ExamDocument.Flag(question, "IsNetworkTopology"))
        {
            return CreateNetworkCandidate(question);
        }
        JsonObject? placement = null;
        if (ExamDocument.Flag(question, "IsHotArea"))
            placement = question["HotArea"] as JsonObject;
        else if (ExamDocument.Flag(question, "IsSelectPlace"))
            placement = question["Pbq"] as JsonObject;
        if (placement is null || string.IsNullOrEmpty(ExamDocument.Value(placement, "Background")))
            return null;

        var browser = CreateHtmlView(BuildPlacementPage(question, placement, authoring: false), null, out var dispose);
        disposeStudentPreview = dispose;
        return browser;
    }

    private Button? CreateDesignerButton(JsonObject question)
    {
        if (question["LogAnalysis"] is JsonObject) return ActionButton("Open Review PBQ Designer...", () => OpenReviewDesigner(question));
        if (ExamDocument.Flag(question, "IsNetworkTopology"))
            return ActionButton("Open Network Topology Designer...", () => OpenNetworkTopologyDesigner(question));
        if (ExamDocument.Flag(question, "IsCommandLine"))
            return ActionButton("Open Command-Line PBQ Designer...", () => OpenCommandLineDesigner(question));
        if (ExamDocument.Flag(question, "IsFreeText"))
            return ActionButton("Open Free Text PBQ Designer...", () => OpenFreeTextDesigner(question));
        if (ExamDocument.Flag(question, "IsMatrix"))
            return ActionButton("Open Matrix PBQ Designer...", () => OpenMatrixDesigner(question));
        if (ExamDocument.Flag(question, "IsSequencing"))
            return ActionButton("Open Ordering PBQ Designer...", () => OpenSequencingDesigner(question));
        if (ExamDocument.Flag(question, "IsDropdown"))
            return ActionButton("Open Dropdown PBQ Designer...", () => OpenDropdownDesigner(question));

        bool hotspot = ExamDocument.Flag(question, "IsHotArea");
        if (!hotspot && !ExamDocument.Flag(question, "IsSelectPlace")) return null;
        var edit = new Button { Text = hotspot ? "Open Hot Area PBQ Designer..." : "Open Select and Place Designer..." };
        edit.Click += (_, _) => OpenPlacementDesigner(question);
        return edit;
    }

    private void ApplyPlacement(JsonObject question, JsonObject placement)
    {
        if (exam is not { } current) return;
        bool updated = ExamDocument.Flag(question, "IsHotArea")
            ? current.UpdateHotArea(question, placement)
            : current.UpdatePlacement(question, placement);
        if (!updated) return;
        InvalidateQuestionPreview();
        RefreshExamTitle();
        status.Text = "PBQ changes applied. Save the exam to keep them.";
    }

    private void OpenPlacementDesigner(JsonObject question)
    {
        bool hotspot = ExamDocument.Flag(question, "IsHotArea");
#if ETO_WPF
        try
        {
            var editor = hotspot
                ? (System.Windows.Window)new HotAreaEditor(question["HotArea"]?.Deserialize<HotAreaData>())
                : new SelectPlaceEditor(question["Pbq"]?.Deserialize<SelectPlaceData>());
            new WindowInteropHelper(editor).Owner = NativeHandle;
            if (editor.ShowDialog() != true) return;
            var result = editor is HotAreaEditor hotArea
                ? JsonSerializer.SerializeToNode(hotArea.Result)
                : JsonSerializer.SerializeToNode(((SelectPlaceEditor)editor).Result);
            ApplyPlacement(question, result!.AsObject());
        }
        catch (Exception error) { MessageBox.Show(this, error.Message, "Could not apply PBQ changes"); }
#else
        OpenWebPlacementDesigner(question, hotspot);
#endif
    }

#if !ETO_WPF
    private void OpenWebPlacementDesigner(JsonObject question, bool hotspot)
    {
        var placement = question[hotspot ? "HotArea" : "Pbq"] as JsonObject ?? new JsonObject();

        using var editor = new Dialog
        {
            Title = hotspot ? "Hotspot / Hot Area — PBQ Designer" : "Select and Place — PBQ Designer",
            ClientSize = new Size(1240, 790),
            MinimumSize = new Size(660, 450)
        };
        var view = new WebView();
        var apply = new Button { Text = "Save PBQ", Enabled = false };
        var cancel = new Button { Text = "Cancel" };
        var buttons = new TableLayout
        {
            Spacing = new Size(8, 0),
            Rows = { new TableRow(new TableCell(null, true), apply, cancel) }
        };
        editor.Content = new TableLayout
        {
            Padding = 10, Spacing = new Size(0, 8),
            Rows =
            {
                new TableRow(new TableCell(view, true)) { ScaleHeight = true },
                new TableRow(new TableCell(buttons, true))
            }
        };
        editor.AbortButton = cancel;
        string? prefix = null;
        TaskCompletionSource<string>? pending = null;
        view.MessageReceived += async (_, message) =>
        {
            if (prefix is { } key && message.Message.StartsWith(key, StringComparison.Ordinal))
                pending?.TrySetResult(message.Message[key.Length..]);
            else if (pending is null && message.Message is "placement:import" or "placement:replace")
            {
                if (message.Message == "placement:replace" &&
                    MessageBox.Show(editor, "Clear existing regions for the new background?",
                        "Replace background", MessageBoxButtons.YesNo) != DialogResult.Yes) return;
                if (ChoosePlacementBackground(editor) is { } background)
                {
                    try { await view.ExecuteScriptAsync($"window.importPlacementBackground({background.ToJsonString()});"); }
                    catch (Exception error) { MessageBox.Show(editor, error.Message, "Could Not Import Background"); }
                }
            }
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
                await view.ExecuteScriptAsync($"window.sendPlacement({JsonSerializer.Serialize(prefix)});");
                string payload = await completion.Task.WaitAsync(TimeSpan.FromSeconds(5));
                if (JsonNode.Parse(payload) is not JsonObject data)
                    throw new InvalidDataException("The PBQ editor returned invalid placement data.");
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
        editor.Shown += (_, _) => LoadPlacementPage(view, question, placement, authoring: true);
        editor.ShowModal(this);
    }

    private JsonObject? ChoosePlacementBackground(Window owner)
    {
        using var picker = new OpenFileDialog { Title = "Choose Background Image" };
        picker.Filters.Add(new FileFilter("Images", ".png", ".jpg", ".jpeg", ".gif", ".bmp"));
        if (picker.ShowDialog(owner) != DialogResult.Ok) return null;

        try
        {
            using var file = File.OpenRead(picker.FileName);
            if (file.Length is <= 0 or > 10 * 1024 * 1024)
                throw new InvalidDataException("Choose an image up to 10 MB.");
            var bytes = new byte[(int)file.Length];
            file.ReadExactly(bytes);
            using var stream = new MemoryStream(bytes);
            using var image = new Bitmap(stream);
            using var png = new MemoryStream();
            image.Save(png, ImageFormat.Png);
            return new JsonObject
            {
                ["Background"] = Convert.ToBase64String(png.ToArray()),
                ["Width"] = (double)image.Width,
                ["Height"] = (double)image.Height,
                ["Objects"] = new JsonArray()
            };
        }
        catch (Exception error)
        {
            MessageBox.Show(owner, error.Message, "Could Not Open Background Image");
            return null;
        }
    }

    private static void LoadPlacementPage(WebView view, JsonObject question, JsonObject placement, bool authoring)
        => view.LoadHtml(BuildPlacementPage(question, placement, authoring), new Uri("about:blank"));
#endif

    private static string BuildPlacementPage(JsonObject question, JsonObject placement, bool authoring)
    {
        using var stream = typeof(MainForm).Assembly.GetManifestResourceStream("SelectPlacePreview.html")!;
        using var reader = new StreamReader(stream);
        const string designerTabs = """
            <nav id="tabs" role="tablist" aria-label="PBQ Designer">
              <button id="design" type="button" role="tab" aria-selected="false">1. Question Design</button>
              <button id="solution" type="button" role="tab" aria-selected="false">2. Solution</button>
            </nav>
            """;
        return reader.ReadToEnd()
            .Replace("__DESIGNER_TABS__", authoring ? designerTabs : "")
            .Replace("__AUTHORING__", authoring ? "true" : "false")
            .Replace("__QUESTION_JSON__", JsonSerializer.Serialize(new
            {
                Name = ExamDocument.Value(question, "Name"),
                Stem = ExamDocument.Value(question, "Stem"),
                Hotspot = ExamDocument.Flag(question, "IsHotArea"),
                Pbq = placement
            }));
    }
}
