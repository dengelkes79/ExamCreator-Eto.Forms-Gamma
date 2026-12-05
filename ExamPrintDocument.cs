using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;

namespace ExamCreator_Eto.Forms;

internal sealed class ExamPrintOptions
{
    internal HashSet<string> Sets { get; } = new();
    internal HashSet<string> Cases { get; } = new();
    internal JsonObject? SelectedQuestion { get; init; }
    internal bool OtherQuestions { get; init; }
    internal bool Properties { get; init; }
    internal bool Description { get; init; }
    internal bool Sections { get; init; }
    internal bool CaseOverview { get; init; }
    internal bool CaseScenario { get; init; }
    internal bool Questions { get; init; }
    internal bool QuestionSections { get; init; }
    internal bool Exhibits { get; init; }
    internal bool Answers { get; init; }
    internal bool Explanation { get; init; }
    internal string Footer { get; init; } = "";
}

internal sealed class ExamPrintDocument(ExamDocument exam)
{
    internal static string Id(JsonObject item) => ExamDocument.Value(item, "Id");
    private static string Get(JsonObject item, string key, string fallback = "") => ExamDocument.Value(item, key, fallback);
    private readonly Dictionary<string, JsonObject> sets = exam.Entries("PracticeSets")
        .Where(set => Id(set).Length > 0).GroupBy(Id).ToDictionary(group => group.Key, group => group.First());
    private readonly Dictionary<string, JsonObject> cases = exam.Entries("CaseStudies")
        .Where(study => Id(study).Length > 0).GroupBy(Id).ToDictionary(group => group.Key, group => group.First());

    internal bool HasOtherQuestions => exam.Questions.Any(question =>
        !cases.ContainsKey(Get(question, "CaseStudyId")) && !sets.ContainsKey(Get(question, "PracticeSetId")));

    private static string Encode(string value) => WebUtility.HtmlEncode(value);
    private static string Rich(JsonObject item, string key) =>
        ExamRichReader.SafeFragment(Get(item, key + "Rich"), Get(item, key));

    internal string Build(ExamPrintOptions options)
    {
        var output = new StringBuilder("""
            <!doctype html><html lang="en"><head><meta charset="utf-8">
            <meta name="viewport" content="width=device-width,initial-scale=1">
            <meta http-equiv="Content-Security-Policy" content="default-src 'none'; img-src data:; style-src 'unsafe-inline'">
            <title>
            """).Append(Encode(exam.Title)).Append("""
            </title><style>
            html{font:16px 'Segoe UI',sans-serif;color:#242037}
            body{max-width:900px;margin:24px auto;padding:0 20px;overflow-wrap:anywhere}
            h1,h2,h3{color:#30206e;break-after:avoid}p{margin:0 0 .65em}
            img{max-width:100%;height:auto;max-height:220mm;object-fit:contain}
            table{border-collapse:collapse;max-width:100%}td,th{border:1px solid #aaa;padding:4px 6px}
            tr,figure{break-inside:avoid}figure{margin:8px 0}article{border-top:1px solid #ddd;margin:12px 0}
            @page{margin:16mm}@media print{body{max-width:none;margin:0;padding:0;font-size:11pt;print-color-adjust:exact;-webkit-print-color-adjust:exact}}
            </style></head><body>
            """);
        output.Append("<h1>").Append(Encode(exam.Title)).Append("</h1>");
        if (options.Properties)
            output.Append("<p>Exam number ").Append(Encode(exam.Property("Number")))
                .Append(" · Version ").Append(Encode(exam.Property("Version")))
                .Append(" · Passing score ").Append(Encode(exam.Property("PassingScore")))
                .Append(" · Time limit ").Append(Encode(exam.Property("TimeLimit"))).Append(" min</p>");
        if (options.Description && exam.Property("Description") is { Length: > 0 } description)
            output.Append(ExamRichReader.Fragment(null, description));
        if (options.Sections && exam.Sections.Length > 0)
        {
            output.Append("<h2>Exam Sections</h2><ul>");
            foreach (var section in exam.Sections)
                output.Append("<li>").Append(Encode(Get(section, "Title"))).Append("</li>");
            output.Append("</ul>");
        }

        var includedCases = options.SelectedQuestion is { } selected
            ? new[] { Get(selected, "CaseStudyId") }.Where(cases.ContainsKey).ToHashSet() : options.Cases;
        if (options.CaseOverview && includedCases.Count > 0)
        {
            output.Append("<h2>Case Study Overview</h2><ul>");
            foreach (var study in cases.Values.Where(study => includedCases.Contains(Id(study))))
                output.Append("<li>").Append(Encode(Get(study, "Title"))).Append("</li>");
            output.Append("</ul>");
        }

        bool matched = false;
        IEnumerable<JsonObject> standard = exam.Questions.Where(question => !cases.ContainsKey(Get(question, "CaseStudyId")));
        foreach (var set in sets.Values)
        {
            string id = Id(set);
            if (options.SelectedQuestion == null && !options.Sets.Contains(id)) continue;
            AddGroup(Get(set, "Title", "Practice Set"), standard.Where(question => Get(question, "PracticeSetId") == id));
        }
        foreach (var study in cases.Values.Where(study => includedCases.Contains(Id(study))))
            AddGroup(Get(study, "Title", "Case Study"),
                exam.Questions.Where(question => Get(question, "CaseStudyId") == Id(study)), study);
        if (options.OtherQuestions || options.SelectedQuestion != null)
            AddGroup("Other Questions", standard.Where(question => !sets.ContainsKey(Get(question, "PracticeSetId"))));

        if (!matched) throw new InvalidOperationException("Select a practice set or case study with questions, or print the current question.");
        if (!string.IsNullOrWhiteSpace(options.Footer))
            output.Append("<footer>").Append(ExamRichReader.Fragment(null, options.Footer)).Append("</footer>");
        return output.Append("</body></html>").ToString();

        void AddGroup(string title, IEnumerable<JsonObject> questions, JsonObject? study = null)
        {
            var rows = questions.Where(question => options.SelectedQuestion == null || question == options.SelectedQuestion).ToArray();
            if (rows.Length == 0 && (study == null || options.SelectedQuestion != null)) return;
            matched |= rows.Length > 0 || study != null;
            output.Append("<h2>").Append(Encode(title)).Append("</h2>");
            if (study != null)
            {
                if (options.CaseScenario) output.Append(Rich(study, "Scenario"));
                if (options.Exhibits) AppendExhibits(output, study);
            }
            foreach (var question in rows)
                AppendQuestion(output, question, options);
        }
    }

    private void AppendQuestion(StringBuilder output, JsonObject question, ExamPrintOptions options)
    {
        if (!options.Questions && !options.Explanation && !options.Answers && !options.Exhibits && !options.QuestionSections) return;
        output.Append("<article><h3>").Append(Encode(Get(question, "Name", "Question"))).Append("</h3>");
        if (options.QuestionSections)
        {
            var ids = ExamDocument.AssignedObjectives(question);
            var domains = exam.Objectives.Where(item => ids.Contains(Id(item)))
                .Select(ExamDocument.ObjectiveDomain).Distinct(StringComparer.OrdinalIgnoreCase);
            string text = string.Join(", ", domains);
            if (text.Length > 0) output.Append("<p>Sections: ").Append(Encode(text)).Append("</p>");
        }
        if (options.Questions) output.Append(Rich(question, "Stem"));
        if (options.Exhibits) AppendExhibits(output, question);
        if (ExamDocument.HasChoiceAnswers(question) && question["Choices"] is JsonArray choices)
        {
            if (options.Questions && choices.Count > 0)
            {
                var richChoices = question["ChoiceRich"] as JsonArray;
                output.Append("<ol type=\"A\">");
                for (int index = 0; index < choices.Count; index++)
                {
                    string plain = (string?)choices[index] ?? "";
                    string? package = index < richChoices?.Count ? (string?)richChoices[index] : null;
                    output.Append("<li>").Append(ExamRichReader.SafeFragment(package, plain)).Append("</li>");
                }
                output.Append("</ol>");
            }
            if (options.Answers && question["Correct"] is JsonArray correct)
                output.Append("<p><strong>Answer:</strong> ").Append(string.Join(", ", correct.OfType<JsonValue>()
                    .Select(value => value.TryGetValue<int>(out int index) ? index : -1)
                    .Where(index => index >= 0 && index < choices.Count && index < 26)
                    .Select(index => (char)('A' + index)))).Append("</p>");
        }
        if (options.Explanation)
            output.Append("<h4>Explanation / Reference</h4>").Append(Rich(question, "Explanation"));
        output.Append("</article>");
    }

    private static void AppendExhibits(StringBuilder output, JsonObject item)
    {
        foreach (var exhibit in ExamDocument.QuestionExhibits(item))
        {
            string name = Encode(Get(exhibit, "Name", "Exhibit"));
            string mime = Get(exhibit, "MediaType");
            string data = Get(exhibit, "Content");
            if (mime is "image/png" or "image/jpeg" or "image/gif" or "image/bmp" && data.Length > 0 &&
                data.All(c => char.IsAsciiLetterOrDigit(c) || c is '+' or '/' or '='))
                output.Append("<figure><img alt=\"").Append(name).Append("\" src=\"data:").Append(mime)
                    .Append(";base64,").Append(data).Append("\"><figcaption>").Append(name).Append("</figcaption></figure>");
            else output.Append("<p>Exhibit: ").Append(name).Append("</p>");
        }
    }
}
