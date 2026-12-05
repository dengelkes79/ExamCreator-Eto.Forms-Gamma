using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;

namespace ExamCreator_Eto.Forms;

internal sealed partial class ExamDocument
{
    internal void UpdateQuestionRichText(JsonObject question, string field, string html)
    {
        var (plain, package) = ExamRichWriter.ConvertHtml(html);
        question[field] = plain;
        question[field + "Rich"] = Convert.ToBase64String(package);
        IsDirty = true;
    }

    internal void UpdateRichChoice(JsonObject question, int index, string html)
    {
        if (question["Choices"] is not JsonArray choices || question["ChoiceRich"] is not JsonArray packages ||
            index < 0 || index >= choices.Count || index >= packages.Count || string.IsNullOrEmpty((string?)packages[index]))
            throw new InvalidDataException("This answer choice has no rich-text content.");

        var (plain, package) = ExamRichWriter.ConvertHtml(html);
        choices[index] = plain;
        packages[index] = Convert.ToBase64String(package);
        IsDirty = true;
    }

    internal void UpdateQuestionChoiceRows(JsonObject question, JsonArray rows, JsonArray correct, bool multiple)
    {
        int previousCount = (question["Choices"] as JsonArray)?.Count ?? 0;
        if (rows.Count < 2 || rows.Count > Math.Max(26, previousCount))
            throw new InvalidDataException("A question must have at least two answer choices.");
        var previousRich = question["ChoiceRich"] as JsonArray;
        var previousChoices = question["Choices"] as JsonArray;
        var answers = new JsonArray();
        var packages = new JsonArray();
        for (int index = 0; index < rows.Count; index++)
        {
            var package = index < previousRich?.Count ? (string?)previousRich[index] : null;
            string answer = !string.IsNullOrEmpty(package) && index < previousChoices?.Count
                ? (string?)previousChoices[index] ?? "" : rows[index]?.GetValue<string>() ?? "";
            answers.Add(answer);
            packages.Add(package);
        }
        if (correct.Any(index => index is not JsonValue value || !value.TryGetValue<int>(out int row) || row < 0 || row >= rows.Count) ||
            (!multiple && correct.Count > 1))
            throw new InvalidDataException("Invalid correct answer selection.");

        question["Choices"] = answers;
        question["ChoiceRich"] = packages;
        question["Correct"] = correct.DeepClone();
        question["MultipleSelect"] = multiple;
        IsDirty = true;
    }
}
