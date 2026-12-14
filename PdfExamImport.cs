using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace ExamCreator_Eto.Forms;

internal sealed class PdfExamImport
{
    public List<Question> Questions { get; set; } = new();
    public List<string> Sections { get; set; } = new();
    public List<Objective> Objectives { get; set; } = new();

    internal sealed class Objective
    {
        public string Code { get; set; } = "";
        public string Title { get; set; } = "";
        public string Section { get; set; } = "";
    }

    internal sealed class Part
    {
        public string? Text { get; set; }
        public string? Image { get; set; }
    }

    internal sealed class Question
    {
        public int Number { get; set; }
        public int Page { get; set; }
        public int EndPage { get; set; }
        public List<Part> Stem { get; set; } = new();
        public Dictionary<string, List<Part>> Choices { get; set; } = new();
        public List<Part> Answer { get; set; } = new();
        public List<Part> Explanation { get; set; } = new();
        public List<string> Correct { get; set; } = new();
        public List<string> Warnings { get; set; } = new();
        public string? PracticeSet { get; set; }
        public string Section { get; set; } = "";
        public string ObjectiveCode => Regex.Match(Section, @"^\s*(\d+\.\d+)\b").Groups[1].Value;
        public bool HasType(string label) => Stem.Any(part => string.Equals(part.Text?.Trim().TrimEnd(':').TrimEnd(),
            label, StringComparison.OrdinalIgnoreCase));

        internal JsonObject ToDocumentQuestion(string file)
        {
            bool hotArea = HasType("Hot Area");
            bool selectAndPlace = HasType("Select and Place");
            var stem = Stem.Where(part => !string.Equals(part.Text?.Trim().TrimEnd(':').TrimEnd(), "Hot Area", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(part.Text?.Trim().TrimEnd(':').TrimEnd(), "Select and Place", StringComparison.OrdinalIgnoreCase)).ToList();
            JsonObject? pbq = null;
            if ((hotArea || selectAndPlace) && stem.Find(part => part.Image != null) is { Image: { } image } background)
            {
                byte[] png = Convert.FromBase64String(image);
                if (png.Length >= 24 && png.AsSpan(0, 8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }))
                {
                    pbq = new JsonObject
                    {
                        ["Background"] = image,
                        ["Width"] = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16)),
                        ["Height"] = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(20)),
                        [hotArea ? "Regions" : "Objects"] = new JsonArray()
                    };
                    stem.Remove(background);
                }
            }
            var question = new JsonObject
            {
                ["Name"] = $"Question {Number}",
                ["PdfOrigin"] = $"{Path.GetFileName(file)} · Question {Number} · PDF p. {Page}" +
                    (EndPage == Page ? "" : $"–{EndPage}"),
                ["MultipleSelect"] = Correct.Count > 1,
                ["Correct"] = new JsonArray(Choices.Keys.Select((letter, index) => (letter, index))
                    .Where(option => Correct.Contains(option.letter)).Select(option => (JsonNode?)JsonValue.Create(option.index)).ToArray()),
                ["ObjectiveIds"] = new JsonArray(),
                ["Exhibits"] = new JsonArray(),
                ["Shuffle"] = true,
                ["Complexity"] = 5
            };
            SetRichContent("Stem", stem);
            SetRichContent("Explanation", Answer.Concat(Explanation));
            var choices = Choices.Values.Select(ConvertParts).ToArray();
            question["Choices"] = new JsonArray(choices.Select(choice => (JsonNode?)JsonValue.Create(choice.Text)).ToArray());
            question["ChoiceRich"] = new JsonArray(choices.Select(choice => (JsonNode?)JsonValue.Create(Convert.ToBase64String(choice.Package))).ToArray());
            if (hotArea)
            {
                question["IsHotArea"] = true;
                question["HotArea"] = pbq;
            }
            else if (selectAndPlace)
            {
                question["IsSelectPlace"] = true;
                question["Pbq"] = pbq;
            }
            return question;

            void SetRichContent(string field, IEnumerable<Part> parts)
            {
                var rich = ConvertParts(parts);
                question[field] = rich.Text;
                question[field + "Rich"] = Convert.ToBase64String(rich.Package);
            }
        }

        private static (string Text, byte[] Package) ConvertParts(IEnumerable<Part> parts) =>
            ExamRichWriter.ConvertHtml(string.Concat(parts.Select(part => part.Image is { } png
                ? $"<p><img src=\"data:image/png;base64,{png}\"></p>"
                : $"<p>{WebUtility.HtmlEncode(part.Text)}</p>")));
    }

    internal static async Task<PdfExamImport> ReadAsync(string file, int first, int last)
    {
        var script = Path.Combine(AppContext.BaseDirectory, "Import", "pdf_questions.py");
        var configured = Environment.GetEnvironmentVariable("CERTEXAM_PDF_PYTHON");
        var start = new ProcessStartInfo(string.IsNullOrWhiteSpace(configured)
            ? (OperatingSystem.IsWindows() ? "python" : "python3") : configured)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        foreach (var argument in new[] { script, file, first.ToString(CultureInfo.InvariantCulture), last.ToString(CultureInfo.InvariantCulture) })
            start.ArgumentList.Add(argument);
        if (Directory.Exists(Path.Combine(AppContext.BaseDirectory, "PdfRuntime")))
            start.Environment["PYTHONPATH"] = Path.Combine(AppContext.BaseDirectory, "PdfRuntime") +
                Path.PathSeparator + Environment.GetEnvironmentVariable("PYTHONPATH");
        Process process;
        try { process = Process.Start(start) ?? throw new InvalidOperationException("Python could not be started."); }
        catch (System.ComponentModel.Win32Exception error)
        {
            throw new InvalidOperationException("PDF import requires Python 3 with PyMuPDF installed.", error);
        }
        using (process)
        {
            var error = process.StandardError.ReadToEndAsync();
            var output = process.StandardOutput.ReadToEndAsync();
            await process.WaitForExitAsync().ConfigureAwait(false);
            if (process.ExitCode != 0)
            {
                string detail = await error.ConfigureAwait(false);
                throw new InvalidDataException(detail.Contains("No module named 'pymupdf'", StringComparison.Ordinal)
                    ? "Install PyMuPDF in the Python environment used by Gamma to enable PDF import." : detail.Trim());
            }
            return JsonSerializer.Deserialize<PdfExamImport>(await output.ConfigureAwait(false),
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? new();
        }
    }
}

internal sealed partial class ExamDocument
{
    internal (JsonObject? First, int Linked) ImportPdf(PdfExamImport source, IEnumerable<PdfExamImport.Question> selected,
        string file, string? setId, bool group)
    {
        var pending = selected.Select(item => (Item: item, Question: item.ToDocumentQuestion(file))).ToArray();
        if (pending.Length == 0) return (null, 0);
        var sets = Entries("PracticeSets").GroupBy(set => Value(set, "Title"), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(items => items.Key, items => items.First(), StringComparer.OrdinalIgnoreCase);
        var ids = Entries("PracticeSets").Select(set => Value(set, "Id")).ToArray();
        if (!ids.Contains(setId)) setId = ids.FirstOrDefault();
        var objectives = Objectives.Where(objective => Value(objective, "Code").Length > 0)
            .GroupBy(objective => Value(objective, "Code"), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(items => items.Key, items => items.First(), StringComparer.OrdinalIgnoreCase);
        var sections = Sections.Select(section => Value(section, "Title")).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (string title in source.Sections.Where(title => !string.IsNullOrWhiteSpace(title) && sections.Add(title)))
            SaveSection(null, title);
        foreach (var entry in source.Objectives)
        {
            if (string.IsNullOrWhiteSpace(entry.Code) || objectives.ContainsKey(entry.Code)) continue;
            if (!string.IsNullOrWhiteSpace(entry.Section) && sections.Add(entry.Section))
                SaveSection(null, entry.Section);
            var objective = new JsonObject
            {
                ["Id"] = Guid.NewGuid().ToString("N"), ["Code"] = entry.Code,
                ["Title"] = entry.Title, ["Section"] = entry.Section
            };
            Catalog("Objectives").Add(objective);
            objectives.Add(entry.Code, objective);
        }
        int linked = 0;
        foreach (var (item, question) in pending)
        {
            string? destination = setId;
            if (group && !string.IsNullOrWhiteSpace(item.PracticeSet))
            {
                if (!sets.TryGetValue(item.PracticeSet, out var set))
                {
                    set = AddPracticeSet(item.PracticeSet);
                    sets.Add(item.PracticeSet, set);
                }
                destination = Value(set, "Id");
            }
            question["PracticeSetId"] = destination;
            if (objectives.TryGetValue(item.ObjectiveCode, out var objective))
            {
                question["ObjectiveIds"] = new JsonArray(JsonValue.Create(Value(objective, "Id")));
                linked++;
            }
            Catalog("Questions").Add(question);
        }
        IsDirty = true;
        return (pending[0].Question, linked);
    }
}
