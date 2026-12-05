using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ExamCreator_Eto.Forms;

internal sealed record SequenceStep(string Id, string Text);
internal sealed record SequencingData(SequenceStep[] Steps, string[] SolutionOrder)
{
    internal bool HasValidSteps => Steps is { Length: >= 2 } &&
        Steps.All(step => step is not null && !string.IsNullOrWhiteSpace(step.Id) && !string.IsNullOrWhiteSpace(step.Text)) &&
        Steps.Select(step => step.Id).Distinct(StringComparer.Ordinal).Count() == Steps.Length;

    internal bool HasValidSolution => HasValidSteps && SolutionOrder is not null &&
        SolutionOrder.Length == Steps.Length &&
        SolutionOrder.ToHashSet(StringComparer.Ordinal).SetEquals(Steps.Select(step => step.Id));
}

internal sealed partial class ExamDocument
{
    internal static SequencingData ReadSequence(JsonObject question) =>
        question["Sequence"]?.Deserialize<SequencingData>() ?? new SequencingData([], []);

    internal void UpdateSequence(JsonObject question, SequencingData draft)
    {
        if (!Flag(question, "IsSequencing") || !Questions.Contains(question))
            throw new InvalidDataException("Select an Ordering / Sequencing question from this exam.");
        if (!draft.HasValidSteps)
            throw new InvalidDataException("Add at least two nonempty steps with unique IDs.");
        if (!draft.HasValidSolution)
            throw new InvalidDataException("The solution must contain every step exactly once.");

        var value = question["Sequence"]?.DeepClone().AsObject() ?? new JsonObject();
        value["Steps"] = JsonSerializer.SerializeToNode(draft.Steps);
        value["SolutionOrder"] = JsonSerializer.SerializeToNode(draft.SolutionOrder);
        if (JsonNode.DeepEquals(question["Sequence"], value)) return;
        question["Sequence"] = value;
        IsDirty = true;
    }
}
