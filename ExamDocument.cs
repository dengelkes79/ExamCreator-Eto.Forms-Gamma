using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;

namespace ExamCreator_Eto.Forms;

internal enum NewQuestionType { SingleChoice, MultipleChoice, SelectAndPlace, Hotspot, Dropdown, Sequencing, Matrix, FreeText, CommandLine, NetworkTopology, LogAnalysis, VulnerabilityReview, CommunicationReview }

internal sealed partial class ExamDocument
{
    private readonly JsonObject document;
    internal string? Path { get; private set; }
    internal string Name => Value(document, "Name", "Exam");
    internal string Title => Value(document, "Title", Name);
    internal JsonObject[] Questions => Entries("Questions");
    internal bool IsDirty { get; private set; }

    private ExamDocument(string? path, JsonObject document)
    {
        Path = path;
        this.document = document;
    }

    internal static ExamDocument CreateStandard(string name)
    {
        var setId = Guid.NewGuid().ToString("N");
        var set = new JsonObject { ["Id"] = setId, ["Title"] = "Exam A" };
        var question = CreateChoiceDraft("Question 1", setId, multiple: false);
        var data = new JsonObject
        {
            ["SchemaVersion"] = 5, ["Name"] = name, ["Title"] = "Untitled Exam", ["Number"] = "000-000",
            ["Version"] = "1.0", ["PassingScore"] = "800", ["TimeLimit"] = "120", ["Description"] = "",
            ["ShowDescription"] = false, ["ExamTemplate"] = "automatic", ["PracticeSets"] = new JsonArray(set),
            ["Questions"] = new JsonArray(question), ["CaseStudies"] = new JsonArray(),
            ["Sections"] = new JsonArray(), ["Objectives"] = new JsonArray()
        };
        return new ExamDocument(null, data) { IsDirty = true };
    }

    internal void SetProperty(string key, JsonValue value)
    {
        if (JsonNode.DeepEquals(document[key], value)) return;
        document[key] = value;
        IsDirty = true;
    }

    internal bool ShowsDescription => Flag(document, "ShowDescription");

    internal (string Exam, string PracticeSet, string Question) NetworkAnalyzerExportId(JsonObject question)
    {
        string examName = Name.Trim();
        var numberedExam = System.Text.RegularExpressions.Regex.Match(examName, @"^Exam\s*([0-9]+)$",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        if (numberedExam.Success) examName = "Exam " + numberedExam.Groups[1].Value;
        string practiceSetId = Value(question, "PracticeSetId");
        var practiceSet = Entries("PracticeSets").FirstOrDefault(set => Value(set, "Id") == practiceSetId);
        string practiceSetName = practiceSet == null ? "" : Value(practiceSet, "Title");
        var match = System.Text.RegularExpressions.Regex.Match(Value(question, "Name").Trim(),
            @"^(?:Question\s+|Q)?([0-9]+)$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        if (match.Success) return (examName, practiceSetName, match.Groups[1].Value);

        var questionsInSet = Questions.Where(item => Value(item, "PracticeSetId") == practiceSetId).ToArray();
        int index = Array.IndexOf(questionsInSet, question);
        return (examName, practiceSetName, index >= 0 ? (index + 1).ToString(System.Globalization.CultureInfo.InvariantCulture) : "");
    }

    internal JsonObject AddPracticeSet(string title)
    {
        title = title.Trim();
        if (title.Length == 0) throw new InvalidDataException("Enter a practice set name.");
        if (Entries("PracticeSets").Any(set => Value(set, "Title").Equals(title, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("That practice set already exists.");

        var added = new JsonObject { ["Id"] = Guid.NewGuid().ToString("N"), ["Title"] = title };
        Catalog("PracticeSets").Add(added);
        IsDirty = true;
        return added;
    }

    internal void SwapExplorerEntries(string collection, JsonObject first, JsonObject second)
    {
        var entries = Catalog(collection);
        int from = entries.IndexOf(first);
        int to = entries.IndexOf(second);
        if (from < 0 || to < 0 || from == to) return;

        entries[from] = null;
        entries[to] = first;
        entries[from] = second;
        IsDirty = true;
    }

    internal JsonObject AddCaseStudy(string title, string scenario)
    {
        if (string.IsNullOrWhiteSpace(title)) throw new InvalidDataException("Enter a case study title.");
        var study = new JsonObject
        {
            ["Id"] = Guid.NewGuid().ToString("N"), ["Title"] = title.Trim(),
            ["Scenario"] = scenario, ["Exhibits"] = new JsonArray()
        };
        if (document["CaseStudies"] is null) document["CaseStudies"] = new JsonArray();
        document["CaseStudies"]!.AsArray().Add(study);
        IsDirty = true;
        return study;
    }

    internal void DeleteCaseStudy(JsonObject study)
    {
        if (!Entries("CaseStudies").Contains(study)) return;
        string id = Value(study, "Id");
        foreach (var question in Questions.Where(question => id.Length > 0 && Value(question, "CaseStudyId") == id))
            question.Remove("CaseStudyId");
        document["CaseStudies"]!.AsArray().Remove(study);
        IsDirty = true;
    }

    internal JsonObject AddQuestionDraft(string? setId, string? caseId, NewQuestionType type)
    {
        var names = Questions.Select(question => Value(question, "Name")).ToHashSet(StringComparer.OrdinalIgnoreCase);
        int index = 1;
        while (names.Contains($"Question {index}")) index++;
        var sets = Entries("PracticeSets");
        string? target = sets.Any(set => Value(set, "Id") == setId) ? setId : sets.FirstOrDefault()?["Id"]?.GetValue<string>();
        var question = CreateChoiceDraft($"Question {index}", target, type == NewQuestionType.MultipleChoice);
        if (type == NewQuestionType.SelectAndPlace) question["IsSelectPlace"] = true;
        if (type == NewQuestionType.Hotspot) question["IsHotArea"] = true;
        if (type == NewQuestionType.Dropdown) question["IsDropdown"] = true;
        if (type == NewQuestionType.Sequencing) question["IsSequencing"] = true;
        if (type == NewQuestionType.Matrix) question["IsMatrix"] = true;
        if (type == NewQuestionType.FreeText) question["IsFreeText"] = true;
        if (type == NewQuestionType.CommandLine) question["IsCommandLine"] = true;
        if (type == NewQuestionType.NetworkTopology) question["IsNetworkTopology"] = true;
        if (type is NewQuestionType.LogAnalysis or NewQuestionType.VulnerabilityReview or NewQuestionType.CommunicationReview)
            question["LogAnalysis"] = System.Text.Json.JsonSerializer.SerializeToNode(new LogAnalysisData
            {
                IsVulnerabilityReview = type == NewQuestionType.VulnerabilityReview,
                IsCommunicationReview = type == NewQuestionType.CommunicationReview,
                RcaRubric = type == NewQuestionType.LogAnalysis ? null : new LogAnalysisRca()
            });
        if (!string.IsNullOrEmpty(caseId) && Entries("CaseStudies").Any(study => Value(study, "Id") == caseId))
            question["CaseStudyId"] = caseId;
        document["Questions"]!.AsArray().Add(question);
        IsDirty = true;
        return question;
    }

    private static JsonObject CreateChoiceDraft(string name, string? setId, bool multiple) => new()
    {
        ["Name"] = name, ["PracticeSetId"] = setId, ["Stem"] = "", ["Explanation"] = "",
        ["MultipleSelect"] = multiple, ["Choices"] = BlankChoices(), ["Correct"] = new JsonArray(),
        ["ObjectiveIds"] = new JsonArray(), ["Exhibits"] = new JsonArray(), ["Shuffle"] = true, ["Complexity"] = 5
    };

    private static JsonArray BlankChoices() => new("", "", "", "");

    private string SerializeForExamFile()
    {
        // Alpha requires at least one choice slot on every non-PDF question, including PBQs.
        static bool NeedsChoiceSlots(JsonObject question) =>
            question["Choices"] is JsonArray { Count: 0 } && string.IsNullOrWhiteSpace(Value(question, "PdfOrigin"));

        if (!Questions.Any(NeedsChoiceSlots)) return document.ToJsonString();

        var copy = document.DeepClone().AsObject();
        foreach (var question in copy["Questions"]!.AsArray().OfType<JsonObject>().Where(NeedsChoiceSlots))
            question["Choices"] = BlankChoices();
        return copy.ToJsonString();
    }

    internal static ExamDocument Open(string path)
    {
        using var database = Connect(path, SqliteOpenMode.ReadOnly);
        database.Open();
        using var command = database.CreateCommand();
        command.CommandText = "SELECT schema_version, payload FROM exam_document WHERE id = 1";
        using var reader = command.ExecuteReader();
        if (!reader.Read() || reader.GetInt32(0) is < 1 or > 5 ||
            JsonNode.Parse(reader.GetString(1)) is not JsonObject source || source["Questions"] is not JsonArray)
            throw new InvalidDataException("This file does not contain a supported CertExam Studio exam.");
        var opened = new ExamDocument(path, source);
        opened.RestoreLegacySections();
        return opened;
    }

    internal bool UpdatePlacement(JsonObject question, JsonObject placement)
    {
        if (!Flag(question, "IsSelectPlace") || !Questions.Contains(question))
            throw new InvalidDataException("Select a Select and Place question from this exam.");

        if (placement["Objects"] is not JsonArray regions)
            throw new InvalidDataException("The designer returned no region list.");
        double width = Number(placement, "Width");
        double height = Number(placement, "Height");
        if (string.IsNullOrEmpty(Value(placement, "Background")) || width <= 0 || height <= 0 ||
            !double.IsFinite(width) || !double.IsFinite(height))
            throw new InvalidDataException("A background image and valid canvas dimensions are required.");
        var identifiers = new HashSet<string>(StringComparer.Ordinal);
        var sources = new HashSet<string>(StringComparer.Ordinal);
        var targets = new List<JsonObject>();
        foreach (var entry in regions)
        {
            if (entry is not JsonObject region || Value(region, "Id") is not { Length: > 0 } id || !identifiers.Add(id))
                throw new InvalidDataException("Each region must have a unique ID.");
            double x = Number(region, "X"), y = Number(region, "Y");
            double w = Number(region, "Width"), h = Number(region, "Height");
            if (!double.IsFinite(x) || !double.IsFinite(y) || !double.IsFinite(w) || !double.IsFinite(h) ||
                x < 0 || y < 0 || w <= 0 || h <= 0 || x + w > width + .001 || y + h > height + .001)
                throw new InvalidDataException("Every region must fit inside the answer-area image.");
            if (Flag(region, "IsTarget")) targets.Add(region);
            else sources.Add(id);
        }
        if (targets.Count == 0 || targets.Any(target => !sources.Contains(Value(target, "CorrectSourceId"))))
            throw new InvalidDataException("Assign a correct source to every target on the Solution tab.");

        var updated = question["Pbq"]?.DeepClone().AsObject() ?? new JsonObject();
        foreach (string key in new[] { "Background", "Width", "Height", "Objects" })
            updated[key] = placement[key]?.DeepClone();
        if (JsonNode.DeepEquals(question["Pbq"], updated)) return false;
        question["Pbq"] = updated;
        IsDirty = true;
        return true;
    }

    internal bool UpdateHotArea(JsonObject question, JsonObject data)
    {
        if (!Flag(question, "IsHotArea") || !Questions.Contains(question))
            throw new InvalidDataException("Select a Hotspot question from this exam.");

        double width = Number(data, "Width"), height = Number(data, "Height");
        if (string.IsNullOrEmpty(Value(data, "Background")) || !double.IsFinite(width) ||
            !double.IsFinite(height) || width <= 0 || height <= 0 || data["Regions"] is not JsonArray regions)
            throw new InvalidDataException("A background image and valid canvas dimensions are required.");

        var ids = new HashSet<string>(StringComparer.Ordinal);
        int correct = 0;
        foreach (var entry in regions)
        {
            if (entry is not JsonObject region || Value(region, "Id") is not { Length: > 0 } id || !ids.Add(id))
                throw new InvalidDataException("Each hot area must have a unique ID.");
            double x = Number(region, "X"), y = Number(region, "Y");
            double w = Number(region, "Width"), h = Number(region, "Height");
            if (!double.IsFinite(x) || !double.IsFinite(y) || !double.IsFinite(w) || !double.IsFinite(h) ||
                x < 0 || y < 0 || w <= 0 || h <= 0 || x + w > width + .001 || y + h > height + .001)
                throw new InvalidDataException("Every hot area must fit inside the image.");
            if (Flag(region, "IsCorrect")) correct++;
        }
        if (!Flag(data, "MultipleTargets") && correct > 1)
            throw new InvalidDataException("Allow multiple correct areas or select one correct area.");

        var updated = question["HotArea"]?.DeepClone().AsObject() ?? new JsonObject();
        foreach (string key in new[] { "Background", "Width", "Height", "Regions", "MultipleTargets" })
            updated[key] = data[key]?.DeepClone();
        if (JsonNode.DeepEquals(question["HotArea"], updated)) return false;
        question["HotArea"] = updated;
        IsDirty = true;
        return true;
    }

    private static double Number(JsonObject item, string key) =>
        item[key] is JsonValue value && value.TryGetValue<double>(out double number) ? number : double.NaN;

    internal void SaveCopy(string destination) => WriteDocument(destination, overwrite: false);

    internal void SaveAs(string destination, bool overwrite = false)
    {
        string target = System.IO.Path.GetFullPath(destination);
        WriteDocument(target, overwrite);
        Path = target;
        IsDirty = false;
    }

    internal void SaveActive(bool backup)
    {
        string target = Path ?? throw new InvalidOperationException("Save the exam to a file first.");
        WriteDocument(target, overwrite: true, backup ? target + ".autosave.bak" : null);
        IsDirty = false;
    }

    private void WriteDocument(string destination, bool overwrite, string? backup = null)
    {
        string target = System.IO.Path.GetFullPath(destination);
        if (!overwrite && File.Exists(target)) throw new IOException("Choose a new filename for the exam copy.");
        string temporary = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(target)!, $".certexam-{Guid.NewGuid():N}.cesx");
        try
        {
            using (var output = Connect(temporary, SqliteOpenMode.ReadWriteCreate))
            {
                output.Open();
                if (Path is { } path)
                {
                    using var source = Connect(path, SqliteOpenMode.ReadOnly);
                    source.Open();
                    source.BackupDatabase(output);
                }

                using var command = output.CreateCommand();
                if (Path == null)
                {
                    command.CommandText = "CREATE TABLE exam_document (id INTEGER PRIMARY KEY CHECK (id = 1), schema_version INTEGER NOT NULL, payload TEXT NOT NULL)";
                    command.ExecuteNonQuery();
                }
                command.CommandText = Path == null
                    ? "INSERT INTO exam_document (id, schema_version, payload) VALUES (1, 5, $payload)"
                    : "UPDATE exam_document SET payload = $payload WHERE id = 1";
                command.Parameters.AddWithValue("$payload", SerializeForExamFile());
                if (command.ExecuteNonQuery() != 1) throw new IOException("Could not save the exam copy.");
            }

            if (backup != null && File.Exists(target))
                File.Replace(temporary, target, backup);
            else
                File.Move(temporary, target, overwrite);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    private static SqliteConnection Connect(string path, SqliteOpenMode mode) =>
        new(new SqliteConnectionStringBuilder { DataSource = path, Mode = mode, Pooling = false }.ToString());

    internal JsonObject[] Entries(string key) =>
        (document[key] as JsonArray)?.OfType<JsonObject>().ToArray() ?? [];

    internal string Property(string key, string fallback = "") => Value(document, key, fallback);

    internal static string Value(JsonObject item, string key, string fallback = "") =>
        item[key] is JsonValue value && value.TryGetValue<string>(out var text) && !string.IsNullOrWhiteSpace(text)
            ? text : fallback;

    internal static bool Flag(JsonObject item, string key) =>
        item[key] is JsonValue value && value.TryGetValue<bool>(out var flag) && flag;

    internal static string AnswerType(JsonObject item)
    {
        if (item["LogAnalysis"] is JsonObject analysis)
            return Flag(analysis, "IsCommunicationReview") ? "Reporting and Communication Review PBQ" :
                Flag(analysis, "IsVulnerabilityReview") ? "Vulnerability Management Review PBQ" : "Log Analysis PBQ";
        foreach (var (flag, label) in new (string, string)[]
        {
            ("IsHotArea", "Hotspot"), ("IsSelectPlace", "Select and Place"), ("IsDropdown", "Dropdown"),
            ("IsMatrix", "Matrix"), ("IsSequencing", "Sequencing"), ("IsFreeText", "Free text"),
            ("IsNetworkTopology", "Network topology"), ("IsCommandLine", "Command-line simulation")
        })
            if (Flag(item, flag)) return label;
        return Flag(item, "MultipleSelect") ? "Multiple select" : "Single select";
    }
}
