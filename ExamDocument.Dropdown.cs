using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace ExamCreator_Eto.Forms;

internal sealed record DropdownBlank(int Number, string[] Options, int CorrectIndex);
internal sealed record DropdownData(DropdownBlank[] Blanks);

internal sealed partial class ExamDocument
{
    internal static int[] DropdownMarkers(string stem) =>
        Regex.Matches(stem, @"\{\{([0-9]+)\}\}")
            .Select(match => int.TryParse(match.Groups[1].Value, out int number) ? number : 0)
            .Distinct().ToArray();

    internal static DropdownData ReadDropdown(JsonObject question) =>
        question["Dropdown"]?.Deserialize<DropdownData>() ?? new DropdownData([]);

    internal static string[] DropdownErrors(DropdownData data, IEnumerable<int> markers)
    {
        var errors = new List<string>();
        var defined = new HashSet<int>();
        if (data.Blanks.Length == 0) errors.Add("Add at least one dropdown blank.");
        foreach (var blank in data.Blanks)
        {
            if (blank.Number <= 0 || !defined.Add(blank.Number))
                errors.Add($"Blank {blank.Number}: use a unique positive number.");
            if (blank.Options is null || blank.Options.Length < 2 ||
                blank.Options.Any(string.IsNullOrWhiteSpace) ||
                blank.Options.Distinct(StringComparer.Ordinal).Count() != blank.Options.Length)
                errors.Add($"Blank {blank.Number}: enter at least two distinct, non-empty choices.");
            else if (blank.CorrectIndex < 0 || blank.CorrectIndex >= blank.Options.Length)
                errors.Add($"Blank {blank.Number}: choose a correct answer on the Solution tab.");
        }
        foreach (int number in markers)
        {
            if (number <= 0) errors.Add("Dropdown markers must contain a positive blank number.");
            else if (!defined.Contains(number)) errors.Add($"Blank {number}: add a definition for its question marker.");
        }
        return errors.ToArray();
    }

    internal void UpdateDropdown(JsonObject question, DropdownData draft)
    {
        if (!Flag(question, "IsDropdown") || !Questions.Contains(question))
            throw new InvalidDataException("Select a Dropdown question from this exam.");

        var errors = DropdownErrors(draft, DropdownMarkers(Value(question, "Stem")));
        if (errors.Length != 0) throw new InvalidDataException(string.Join(Environment.NewLine, errors));

        var value = question["Dropdown"]?.DeepClone().AsObject() ?? new JsonObject();
        value["Blanks"] = JsonSerializer.SerializeToNode(draft.Blanks);
        if (JsonNode.DeepEquals(question["Dropdown"], value)) return;
        question["Dropdown"] = value;
        IsDirty = true;
    }
}
