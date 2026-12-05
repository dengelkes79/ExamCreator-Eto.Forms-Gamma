using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;

namespace ExamCreator_Eto.Forms;

internal sealed partial class ExamDocument
{
    internal JsonObject[] Sections => Entries("Sections");
    internal JsonObject[] Objectives => Entries("Objectives");

    private static bool SameSection(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    internal static string ObjectiveDomain(JsonObject objective) => Value(objective, "Section", "Uncategorized");
    internal static string ObjectiveLabel(JsonObject objective)
    {
        string code = Value(objective, "Code");
        string title = Value(objective, "Title");
        return code.Length == 0 ? title : $"{code} — {title}";
    }

    private JsonArray Catalog(string key) => document[key] as JsonArray ?? (JsonArray)(document[key] = new JsonArray());

    internal void RestoreLegacySections()
    {
        var titles = Sections.Select(section => Value(section, "Title")).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (string domain in Objectives.Select(ObjectiveDomain))
            if (titles.Add(domain))
                Catalog("Sections").Add(new JsonObject { ["Id"] = Guid.NewGuid().ToString("N"), ["Title"] = domain });
    }

    internal JsonObject SaveSection(JsonObject? section, string title)
    {
        title = title.Trim();
        if (title.Length == 0) throw new InvalidDataException("Enter a section name.");
        if (Sections.Any(other => other != section && SameSection(Value(other, "Title"), title)))
            throw new InvalidDataException("That section already exists.");
        if (section == null)
        {
            section = new JsonObject { ["Id"] = Guid.NewGuid().ToString("N"), ["Title"] = title };
            Catalog("Sections").Add(section);
        }
        else
        {
            string oldTitle = Value(section, "Title");
            if (oldTitle == title) return section;
            foreach (var objective in ObjectivesIn(section)) objective["Section"] = title;
            section["Title"] = title;
        }
        IsDirty = true;
        return section;
    }

    internal IEnumerable<JsonObject> ObjectivesIn(JsonObject section) =>
        Objectives.Where(objective => SameSection(ObjectiveDomain(objective), Value(section, "Title")));

    internal static HashSet<string> AssignedObjectives(JsonObject question) =>
        (question["ObjectiveIds"] as JsonArray)?.OfType<JsonValue>()
            .Select(id => id.TryGetValue<string>(out var value) ? value : null)
            .OfType<string>().ToHashSet(StringComparer.Ordinal) ?? [];

    internal int SectionQuestionCount(JsonObject section)
    {
        var ids = ObjectivesIn(section).Select(objective => Value(objective, "Id")).ToHashSet();
        return Questions.Count(question => AssignedObjectives(question).Overlaps(ids));
    }

    internal void DeleteSection(JsonObject section)
    {
        var removed = ObjectivesIn(section).ToHashSet();
        ReplaceObjectives(Objectives.Where(objective => !removed.Contains(objective)));
        Catalog("Sections").Remove(section);
        IsDirty = true;
    }

    internal void MoveSection(JsonObject section, int offset)
    {
        var list = Catalog("Sections");
        int index = list.IndexOf(section);
        int destination = index + offset;
        if (index < 0 || destination < 0 || destination >= list.Count) return;
        list.RemoveAt(index);
        list.Insert(destination, section);
        IsDirty = true;
    }

    internal void ReplaceObjectives(IEnumerable<JsonObject> objectives)
    {
        var replacement = new JsonArray(objectives.Select(objective => objective.DeepClone()).ToArray());
        if (JsonNode.DeepEquals(document["Objectives"], replacement)) return;
        document["Objectives"] = replacement;
        var validIds = Objectives.Select(objective => Value(objective, "Id")).ToHashSet();
        foreach (var question in Questions)
        {
            var assigned = AssignedObjectives(question);
            if (!assigned.IsSubsetOf(validIds)) SetObjectiveAssignments(question, assigned.Where(validIds.Contains));
        }
        IsDirty = true;
    }

    internal void SetObjectiveAssignments(JsonObject question, IEnumerable<string> ids)
    {
        var selectedIds = ids.ToHashSet();
        if (AssignedObjectives(question).SetEquals(selectedIds)) return;
        question["ObjectiveIds"] = new JsonArray(selectedIds.Select(id => (JsonNode?)JsonValue.Create(id)).ToArray());
        IsDirty = true;
    }
}
