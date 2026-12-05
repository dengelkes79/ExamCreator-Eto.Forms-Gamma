using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;

namespace ExamCreator_Eto.Forms;

internal sealed partial class ExamDocument
{
    internal JsonObject[] PracticeSetQuestions(JsonObject set)
    {
        string id = Value(set, "Id");
        var caseIds = Entries("CaseStudies").Select(study => Value(study, "Id")).ToHashSet(StringComparer.Ordinal);
        return Questions.Where(question => Value(question, "PracticeSetId") == id &&
            !caseIds.Contains(Value(question, "CaseStudyId"))).ToArray();
    }

    internal void RenamePracticeSet(JsonObject set, string title)
    {
        if (!Entries("PracticeSets").Contains(set)) return;
        title = title.Trim();
        if (title.Length == 0) throw new InvalidDataException("Enter a practice set name.");
        if (Entries("PracticeSets").Any(other => other != set &&
            Value(other, "Title").Equals(title, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("That practice set already exists.");
        if (Value(set, "Title") == title) return;
        set["Title"] = title;
        IsDirty = true;
    }

    internal void DeletePracticeSet(JsonObject set)
    {
        var sets = Entries("PracticeSets");
        if (!sets.Contains(set)) return;
        var remaining = sets.FirstOrDefault(other => other != set);
        if (remaining is null) throw new InvalidDataException("At least one practice set must remain.");

        foreach (var question in PracticeSetQuestions(set)) Catalog("Questions").Remove(question);
        foreach (var question in Questions.Where(item => Value(item, "PracticeSetId") == Value(set, "Id")))
            question["PracticeSetId"] = Value(remaining, "Id");
        Catalog("PracticeSets").Remove(set);
        IsDirty = true;
    }

    internal void DeleteQuestion(JsonObject question)
    {
        if (Catalog("Questions").Remove(question)) IsDirty = true;
    }

    internal void MoveQuestionTo(JsonObject question, JsonObject sibling)
    {
        var questions = Catalog("Questions");
        int from = questions.IndexOf(question);
        int to = questions.IndexOf(sibling);
        if (from < 0 || to < 0 || from == to) return;
        questions.RemoveAt(from);
        questions.Insert(to, question);
        IsDirty = true;
    }

    internal JsonObject PastePracticeSet(IEnumerable<JsonObject> copies)
    {
        var names = Entries("PracticeSets").Select(set => Value(set, "Title")).ToHashSet(StringComparer.OrdinalIgnoreCase);
        int index = 0;
        string name;
        do
        {
            index++;
            name = index <= 26 ? $"Exam {(char)('A' + index - 1)}" : $"Exam {index}";
        } while (names.Contains(name));

        var set = AddPracticeSet(name);
        foreach (var copy in copies) PasteQuestion(copy, set, null, null);
        return set;
    }

    internal JsonObject PasteQuestion(JsonObject snapshot, JsonObject? set, JsonObject? study, JsonObject? after)
    {
        var sets = Entries("PracticeSets");
        if (set is null && after != null)
            set = sets.FirstOrDefault(item => Value(item, "Id") == Value(after, "PracticeSetId"));
        set ??= sets.FirstOrDefault();
        var copy = snapshot.DeepClone().AsObject();
        if (copy.ContainsKey("Id")) copy["Id"] = Guid.NewGuid().ToString("N");
        copy["PracticeSetId"] = set is null ? null : Value(set, "Id");
        if (study is null) copy.Remove("CaseStudyId");
        else copy["CaseStudyId"] = Value(study, "Id");

        foreach (string key in copy.Select(entry => entry.Key).Where(key =>
            key.StartsWith("Preview", StringComparison.Ordinal) || key is "LogAnalysisRcaAttempt" or "AutoScoredReviewAttempt").ToArray())
            copy.Remove(key);

        var objectiveIds = Objectives.Select(objective => Value(objective, "Id")).ToHashSet(StringComparer.Ordinal);
        if (copy["ObjectiveIds"] is JsonArray assigned)
            for (int index = assigned.Count - 1; index >= 0; index--)
                if (assigned[index] is not JsonValue value || !value.TryGetValue<string>(out var id) || !objectiveIds.Contains(id))
                    assigned.RemoveAt(index);

        var questions = Catalog("Questions");
        int anchor = after is null ? -1 : questions.IndexOf(after);
        questions.Insert(anchor < 0 ? questions.Count : anchor + 1, copy);
        IsDirty = true;
        return copy;
    }
}
