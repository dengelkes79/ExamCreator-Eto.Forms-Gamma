using System;
using System.Linq;
using System.Text.Json.Nodes;

namespace ExamCreator_Eto.Forms;

internal sealed partial class ExamDocument
{
    internal static bool HasChoiceAnswers(JsonObject question) =>
        AnswerType(question) is "Single select" or "Multiple select";

    internal static int ChoiceCount(JsonObject question) =>
        (question["Choices"] as JsonArray)?.Count is int count and > 0 ? Math.Max(2, count) : 4;

    internal void SetQuestionProperty(JsonObject question, string key, JsonNode? value)
    {
        if (JsonNode.DeepEquals(question[key], value)) return;
        question[key] = value;
        IsDirty = true;
    }

    internal void ConfigureChoiceAnswers(JsonObject question, int count, bool multiple)
    {
        var choices = question["Choices"] as JsonArray;
        var rows = new JsonArray();
        for (int i = 0; i < count; i++)
            rows.Add(i < choices?.Count ? (string?)choices[i] ?? "" : "");

        var correct = (question["Correct"] as JsonArray)?.OfType<JsonValue>()
            .Select(value => value.TryGetValue<int>(out int index) ? index : -1)
            .Where(index => index >= 0 && index < count).Distinct().Order()
            ?? Enumerable.Empty<int>();
        var retained = multiple ? correct : correct.Take(1);
        UpdateQuestionChoiceRows(question, rows,
            new JsonArray(retained.Select(index => (JsonNode?)JsonValue.Create(index)).ToArray()), multiple);
    }

    internal static JsonObject[] QuestionExhibits(JsonObject question) =>
        (question["Exhibits"] as JsonArray)?.OfType<JsonObject>().ToArray() ?? [];

    internal void AddQuestionExhibit(JsonObject question, string name, string mediaType, byte[] content)
    {
        if (question["Exhibits"] is not JsonArray exhibits)
        {
            exhibits = new JsonArray();
            question["Exhibits"] = exhibits;
        }
        exhibits.Add(new JsonObject
        {
            ["Name"] = name, ["MediaType"] = mediaType, ["Content"] = Convert.ToBase64String(content)
        });
        IsDirty = true;
    }

    internal void RemoveQuestionExhibit(JsonObject question, JsonObject exhibit)
    {
        if (question["Exhibits"] is JsonArray exhibits && exhibits.Remove(exhibit)) IsDirty = true;
    }
}
