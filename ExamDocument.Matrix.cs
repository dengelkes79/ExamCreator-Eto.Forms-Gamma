using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ExamCreator_Eto.Forms;

internal sealed record MatrixData
{
    public string[] Rows { get; init; } = ["Item 1", "Item 2"];
    public string[] Columns { get; init; } = ["Assessment", "Response"];
    public string[] Options { get; init; } = ["Option A", "Option B"];
    public Dictionary<int, string[]> ColumnOptions { get; init; } = new();
    public Dictionary<string, int> Correct { get; init; } = new();

    internal static string CellKey(int row, int column) => FormattableString.Invariant($"{row}:{column}");

    internal string[] Choices(int column) =>
        ColumnOptions.TryGetValue(column, out var choices) && choices is { Length: >= 2 } ? choices : Options;

    internal static bool IsValidPool(string[]? choices) => choices is { Length: >= 2 } &&
        choices.All(choice => !string.IsNullOrWhiteSpace(choice)) &&
        choices.Distinct(StringComparer.OrdinalIgnoreCase).Count() == choices.Length;

    internal bool HasValidDesign => Rows is { Length: > 0 and <= 30 } && Columns is { Length: > 0 and <= 10 } &&
        Rows.All(label => !string.IsNullOrWhiteSpace(label)) && Columns.All(label => !string.IsNullOrWhiteSpace(label)) &&
        IsValidPool(Options) && Enumerable.Range(0, Columns.Length).All(column => IsValidPool(Choices(column)));

    internal int CorrectIndex(int row, int column) =>
        Correct.TryGetValue(CellKey(row, column), out int answer) && answer >= 0 && answer < Choices(column).Length
            ? answer : -1;

    internal MatrixData CarryAnswersTo(MatrixData next)
    {
        var answers = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int row = 0; row < next.Rows.Length; row++)
        {
            int priorRow = PriorIndex(Rows, next.Rows, row);
            if (priorRow < 0) continue;
            for (int column = 0; column < next.Columns.Length; column++)
            {
                int priorColumn = PriorIndex(Columns, next.Columns, column);
                if (priorColumn < 0) continue;
                int priorAnswer = CorrectIndex(priorRow, priorColumn);
                if (priorAnswer < 0) continue;
                int answer = Array.IndexOf(next.Choices(column), Choices(priorColumn)[priorAnswer]);
                if (answer >= 0) answers[CellKey(row, column)] = answer;
            }
        }
        return next with { Correct = answers };
    }

    internal static int PriorIndex(string[] prior, string[] next, int index)
    {
        if (prior.SequenceEqual(next, StringComparer.Ordinal)) return index;
        string label = next[index];
        if (next.Count(value => value == label) != 1) return -1;
        int match = Array.IndexOf(prior, label);
        return match >= 0 && Array.LastIndexOf(prior, label) == match ? match : -1;
    }
}

internal sealed partial class ExamDocument
{
    internal static MatrixData ReadMatrix(JsonObject question)
    {
        var data = question["Matrix"]?.Deserialize<MatrixData>() ?? new MatrixData();
        return data with
        {
            Rows = data.Rows ?? [], Columns = data.Columns ?? [], Options = data.Options ?? [],
            ColumnOptions = data.ColumnOptions ?? new(), Correct = data.Correct ?? new()
        };
    }

    internal void UpdateMatrix(JsonObject question, MatrixData draft)
    {
        if (!Flag(question, "IsMatrix") || !Questions.Contains(question))
            throw new InvalidDataException("Select a Table / Matrix question from this exam.");
        if (!draft.HasValidDesign)
            throw new InvalidDataException("Enter 1–30 rows, 1–10 columns, and at least two distinct choices in each answer pool.");
        for (int row = 0; row < draft.Rows.Length; row++)
            for (int column = 0; column < draft.Columns.Length; column++)
                if (draft.CorrectIndex(row, column) < 0)
                    throw new InvalidDataException($"Set the answer for row {row + 1}, column {column + 1} on the Solution tab.");

        var value = question["Matrix"]?.DeepClone().AsObject() ?? new JsonObject();
        foreach (var property in JsonSerializer.SerializeToNode(draft)!.AsObject())
            value[property.Key] = property.Value?.DeepClone();
        if (JsonNode.DeepEquals(question["Matrix"], value)) return;
        question["Matrix"] = value;
        IsDirty = true;
    }
}
