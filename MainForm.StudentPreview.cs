using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Eto.Forms;

namespace ExamCreator_Eto.Forms;

public sealed partial class MainForm
{
    private Action? disposeStudentPreview;

    private void ReleaseStudentPreview()
    {
        previewLoaded = false;
        candidateView.Content = null;
        disposeStudentPreview?.Invoke();
        disposeStudentPreview = null;
    }

    private Control CreateStudentQuestionPreview(JsonObject question)
    {
        using var stream = typeof(MainForm).Assembly.GetManifestResourceStream("StudentQuestionPreview.html")!;
        using var reader = new StreamReader(stream);
        var choices = question["Choices"] as JsonArray ?? new JsonArray();
        var packages = question["ChoiceRich"] as JsonArray;
        bool choiceQuestion = ExamDocument.HasChoiceAnswers(question);
        var order = choiceQuestion
            ? Enumerable.Range(0, choices.Count).Where(index =>
                !string.IsNullOrWhiteSpace((string?)choices[index]) ||
                (index < packages?.Count && !string.IsNullOrWhiteSpace((string?)packages[index]))).ToArray()
            : [];
        if (question["Shuffle"] == null || ExamDocument.Flag(question, "Shuffle")) Random.Shared.Shuffle(order);

        object? dropdown = null;
        if (ExamDocument.Flag(question, "IsDropdown"))
        {
            int[] markers = ExamDocument.DropdownMarkers(ExamDocument.Value(question, "Stem"));
            try
            {
                var data = ExamDocument.ReadDropdown(question);
                string[] errors = data.Blanks is null
                    ? ["Dropdown definitions are missing."]
                    : ExamDocument.DropdownErrors(data, markers);
                dropdown = new
                {
                    blanks = data.Blanks,
                    errors = markers.Length == 0 ? errors.Prepend("Add a numbered marker such as {{1}} to the question text.").ToArray() : errors
                };
            }
            catch (JsonException)
            {
                dropdown = new { errors = new[] { "The saved dropdown definitions could not be read." } };
            }
        }

        object? sequencing = null;
        if (ExamDocument.Flag(question, "IsSequencing"))
        {
            try
            {
                var sequence = ExamDocument.ReadSequence(question);
                sequencing = sequence.HasValidSolution
                    ? new { sequence.Steps, sequence.SolutionOrder }
                    : new { Error = "Add at least two steps and set the correct order in the Ordering PBQ Designer." };
            }
            catch (JsonException)
            {
                sequencing = new { Error = "The saved ordering steps could not be read." };
            }
        }

        object? matrix = null;
        if (ExamDocument.Flag(question, "IsMatrix"))
        {
            try
            {
                var table = ExamDocument.ReadMatrix(question);
                matrix = question["Matrix"] is JsonObject && table.HasValidDesign
                    ? new
                    {
                        table.Rows, table.Columns,
                        Pools = Enumerable.Range(0, table.Columns.Length).Select(table.Choices),
                        Answers = Enumerable.Range(0, table.Rows.Length).Select(row =>
                            Enumerable.Range(0, table.Columns.Length).Select(column => table.CorrectIndex(row, column)))
                    }
                    : new { Error = "Open the Matrix PBQ Designer to configure the table." };
            }
            catch (JsonException)
            {
                matrix = new { Error = "The saved matrix could not be read." };
            }
        }

        FreeTextData? freeText = null;
        object? freeTextPreview = null;
        if (ExamDocument.Flag(question, "IsFreeText"))
        {
            try
            {
                freeText = ExamDocument.ReadFreeText(question);
                freeTextPreview = freeText.AcceptedAnswers.Any(answer => !string.IsNullOrWhiteSpace(answer))
                    ? new { freeText.Placeholder, Answers = freeText.AcceptedAnswers.Where(answer => !string.IsNullOrWhiteSpace(answer)) }
                    : new { Error = "Configure accepted answers in the Free Text PBQ Designer." };
            }
            catch (JsonException)
            {
                freeTextPreview = new { Error = "The saved Free Text answers could not be read." };
            }
        }

        CommandLineSession? terminalSession = null;
        object? terminalPreview = null;
        if (ExamDocument.Flag(question, "IsCommandLine"))
        {
            try
            {
                var terminal = ExamDocument.ReadCommandLine(question);
                if (terminal.Valid)
                {
                    terminalSession = new CommandLineSession(terminal);
                    terminalPreview = new
                    {
                        terminal.Profile, terminal.Prompt, terminal.Welcome, terminal.CaseSensitive,
                        Commands = terminal.Rules.Where(rule => rule.Required).Select(rule => rule.Command),
                        Tokens = terminal.Rules.SelectMany(rule => rule.Tokens())
                    };
                }
                else terminalPreview = new { Error = "Configure the required rules in the Command-Line PBQ Designer." };
            }
            catch (JsonException)
            {
                terminalPreview = new { Error = "The saved Command-Line rules could not be read." };
            }
        }

        string? HandleTerminalRequest(string payload)
        {
            if (terminalSession is null || selected?.Data != question || tabs.SelectedIndex != 1 || payload.Length > 8192)
                return null;
            try
            {
                if (JsonNode.Parse(payload) is not JsonObject message ||
                    message["terminalAction"] is not JsonValue action || !action.TryGetValue<string>(out var kind) ||
                    message["requestId"] is not JsonValue request || !request.TryGetValue<int>(out int requestId))
                    return null;
                string output = "";
                switch (kind)
                {
                    case "run" when message["command"] is JsonValue input && input.TryGetValue<string>(out var command):
                        output = terminalSession.Run(command ?? "");
                        break;
                    case "reset":
                        terminalSession.Reset();
                        break;
                    case "check":
                        break;
                    default:
                        return null;
                }
                return JsonSerializer.Serialize(new { requestId, output, completed = terminalSession.Completed });
            }
            catch (JsonException) { return null; }
        }

        string? GradeFreeText(string payload)
        {
            if (freeText is null || selected?.Data != question || tabs.SelectedIndex != 1 || payload.Length > 32768)
                return null;
            try
            {
                if (JsonNode.Parse(payload) is not JsonObject message ||
                    message["gradeFreeText"] is not JsonValue input || !input.TryGetValue<string>(out var response) ||
                    message["requestId"] is not JsonValue request || !request.TryGetValue<int>(out int requestId))
                    return null;
                return JsonSerializer.Serialize(new
                {
                    requestId,
                    feedback = string.IsNullOrWhiteSpace(response) ? "Enter an answer before checking." :
                        freeText.Matches(response) ? "Correct answer." : "Incorrect answer. Try again."
                });
            }
            catch (JsonException) { return null; }
        }

        var initial = new
        {
            stem = ExamRichReader.SafeFragment(ExamDocument.Value(question, "StemRich"), ExamDocument.Value(question, "Stem")),
            explanation = ExamRichReader.SafeFragment(ExamDocument.Value(question, "ExplanationRich"),
                ExamDocument.Value(question, "Explanation", dropdown is null && sequencing is null && matrix is null && freeTextPreview is null && terminalPreview is null ? "No explanation was provided." : "")),
            multiple = ExamDocument.Flag(question, "MultipleSelect"),
            choices = order.Select(index => new
            {
                index,
                html = ExamRichReader.SafeFragment(index < packages?.Count ? (string?)packages[index] : null, (string?)choices[index] ?? "")
            }),
            correct = question["Correct"] as JsonArray ?? new JsonArray(),
            choiceQuestion,
            dropdown,
            sequencing,
            matrix,
            freeText = freeTextPreview,
            terminal = terminalPreview
        };
        string page = reader.ReadToEnd().Replace("/*PREVIEW_DATA*/ null", JsonSerializer.Serialize(initial), StringComparison.Ordinal);
        var browser = CreateHtmlView(page, payload =>
        {
            if (selected?.Data != question || tabs.SelectedIndex != 1) return;
            try
            {
                if (JsonNode.Parse(payload) is JsonObject message) TryOpenQuestionLink(message);
            }
            catch (JsonException) { }
        }, out var dispose, onPreviewRequest: terminalSession is not null ? HandleTerminalRequest : freeText is not null ? GradeFreeText : null);
        disposeStudentPreview = dispose;
        return browser;
    }

    private bool TryOpenQuestionLink(JsonObject message)
    {
        if (message["openLink"] is not JsonValue value || !value.TryGetValue<string>(out string? address)) return false;
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) ||
            uri.Scheme is not ("http" or "https" or "mailto")) return true;

        try { Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true })?.Dispose(); }
        catch (Exception error) when (error is InvalidOperationException or Win32Exception)
        {
            MessageBox.Show(this, error.Message, "Could Not Open Link");
        }
        return true;
    }
}
