using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ExamCreator_Eto.Forms;

internal sealed record FreeTextData
{
    public string[] AcceptedAnswers { get; init; } = [];
    public bool CaseSensitive { get; init; }
    public bool TrimWhitespace { get; init; } = true;
    public string Placeholder { get; init; } = "Enter your answer";

    internal bool Matches(string? response)
    {
        if (string.IsNullOrWhiteSpace(response)) return false;
        string Normalize(string text) => TrimWhitespace ? text.Trim() : text;
        var comparison = CaseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        return AcceptedAnswers.Any(answer => !string.IsNullOrWhiteSpace(answer) &&
            string.Equals(Normalize(answer), Normalize(response), comparison));
    }
}

internal sealed partial class ExamDocument
{
    internal static FreeTextData ReadFreeText(JsonObject question)
    {
        var data = question["FreeText"]?.Deserialize<FreeTextData>() ?? new FreeTextData();
        return data with { AcceptedAnswers = data.AcceptedAnswers ?? [], Placeholder = data.Placeholder ?? "" };
    }

    internal void UpdateFreeText(JsonObject question, FreeTextData draft)
    {
        if (!Flag(question, "IsFreeText") || !Questions.Contains(question))
            throw new InvalidDataException("Select a Free Text question from this exam.");

        var comparer = draft.CaseSensitive ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;
        var answers = draft.AcceptedAnswers.Select(answer => answer.Trim())
            .Where(answer => answer.Length > 0).Distinct(comparer).ToArray();
        if (answers.Length is < 1 or > 30)
            throw new InvalidDataException("Enter between 1 and 30 distinct accepted answers.");
        if (answers.Any(answer => answer.Length > 500 || answer.Contains('\n') || answer.Contains('\r')))
            throw new InvalidDataException("Use one line per accepted answer, up to 500 characters each.");

        var value = question["FreeText"]?.DeepClone().AsObject() ?? new JsonObject();
        var normalized = draft with { AcceptedAnswers = answers, Placeholder = draft.Placeholder.Trim() };
        foreach (var property in JsonSerializer.SerializeToNode(normalized)!.AsObject())
            value[property.Key] = property.Value?.DeepClone();
        if (JsonNode.DeepEquals(question["FreeText"], value)) return;
        question["FreeText"] = value;
        IsDirty = true;
    }
}
