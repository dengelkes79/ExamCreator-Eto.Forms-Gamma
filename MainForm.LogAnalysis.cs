using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Eto.Drawing;
using Eto.Forms;

namespace ExamCreator_Eto.Forms;

public sealed partial class MainForm
{
    private static string[] ReviewLines(string text) =>
        text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static StackLayout ReviewBody() => new()
    {
        Padding = 12, Spacing = 8, HorizontalContentAlignment = HorizontalAlignment.Stretch
    };

    private static Label ReviewLabel(string text) => new() { Text = text, Wrap = WrapMode.Word };

    private void ShowReviewDialog(string title, StackLayout body, Func<bool> save)
    {
        using var dialog = new Dialog { Title = title, ClientSize = new Size(900, 700), MinimumSize = new Size(600, 420) };
        var accept = ActionButton("Save / Submit", () =>
        {
            try { if (save()) dialog.Close(); }
            catch (Exception error) when (error is InvalidDataException or JsonException or IOException or UnauthorizedAccessException)
            { MessageBox.Show(dialog, error.Message, title); }
        });
        var cancel = ActionButton("Cancel", dialog.Close);
        dialog.AbortButton = cancel;
        dialog.Content = new TableLayout
        {
            Padding = 10, Spacing = new Size(0, 8),
            Rows = { new TableRow(new TableCell(new Scrollable { Content = body }, true)) { ScaleHeight = true },
                new TableRow(ButtonRow(accept, cancel)) }
        };
        dialog.ShowModal(this);
    }

    private static string EventsText(IEnumerable<LogAnalysisEvent> events) =>
        string.Join(Environment.NewLine, events.Select(row => string.Join("\t", row.Time, row.Source, row.Account, row.Message, row.Raw)));

    private static List<LogAnalysisEvent> ParseReviewEvents(string input, List<LogAnalysisEvent> existing)
    {
        var events = new List<LogAnalysisEvent>();
        foreach (string line in input.Split('\n'))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            var cells = line.TrimEnd('\r').TrimStart('\uFEFF').Split('\t', 5);
            if (events.Count == 0 && cells.Length >= 2 && cells[1].Trim().Equals("Source", StringComparison.OrdinalIgnoreCase)
                && (cells[0].Trim().Equals("Time", StringComparison.OrdinalIgnoreCase) || cells[0].Trim().Equals("Reference", StringComparison.OrdinalIgnoreCase))) continue;
            if (cells.Length < 4 || string.IsNullOrWhiteSpace(cells[0]) || string.IsNullOrWhiteSpace(cells[1]) || string.IsNullOrWhiteSpace(cells[3]))
                throw new InvalidDataException("Every event needs time/reference, source, account (may be blank), and message, separated by tabs.");
            var row = new LogAnalysisEvent { Time = cells[0].Trim(), Source = cells[1].Trim(), Account = cells[2].Trim(),
                Message = cells[3].Trim(), Raw = cells.Length == 5 ? cells[4] : line.TrimEnd('\r') };
            var match = existing.FirstOrDefault(old => old.Time == row.Time && old.Source == row.Source &&
                old.Account == row.Account && old.Message == row.Message && !events.Any(item => item.Id == old.Id));
            if (match != null) row.Id = match.Id;
            events.Add(row);
        }
        return events;
    }

    private static string RubricText(ReviewExamRubric rubric) =>
        string.Join(Environment.NewLine, rubric.Criteria.SelectMany(c => c.Choices.Select(o =>
            string.Join("\t", c.Prompt, c.Points, c.AcceptedConcept, o.Concept, o.Text))));

    private static ReviewExamRubric ParseReviewRubric(string input, ReviewExamRubric? previous)
    {
        var rubric = new ReviewExamRubric();
        foreach (string line in ReviewLines(input))
        {
            var cells = line.Split('\t', StringSplitOptions.TrimEntries);
            if (cells.Length != 5 || cells.Any(string.IsNullOrWhiteSpace) || !int.TryParse(cells[1], out int points) || points is < 1 or > 100)
                throw new InvalidDataException("Every rubric row needs prompt, points (1–100), accepted concept, option concept, and statement.");
            var criterion = rubric.Criteria.FirstOrDefault(c => c.Prompt.Equals(cells[0], StringComparison.OrdinalIgnoreCase));
            if (criterion == null)
            {
                criterion = new ReviewCriterion { Prompt = cells[0], Points = points, AcceptedConcept = cells[2] };
                var old = previous?.Criteria.FirstOrDefault(c => c.Prompt == criterion.Prompt);
                if (old != null) criterion.Id = old.Id;
                rubric.Criteria.Add(criterion);
            }
            if (criterion.Points != points || !criterion.AcceptedConcept.Equals(cells[2], StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Repeat the same points and accepted concept for all options of a prompt.");
            var option = new ReviewChoice { Concept = cells[3], Text = cells[4] };
            var oldChoice = previous?.Criteria.FirstOrDefault(c => c.Id == criterion.Id)?.Choices.FirstOrDefault(o => o.Text == option.Text && o.Concept == option.Concept);
            if (oldChoice != null) option.Id = oldChoice.Id;
            criterion.Choices.Add(option);
        }
        if (!rubric.IsValid) throw new InvalidDataException("Each criterion needs at least one accepted option and one distractor.");
        return rubric;
    }

    private LogAnalysisData ReadReview(JsonObject question) =>
        question["LogAnalysis"]!.Deserialize<LogAnalysisData>() ?? throw new InvalidDataException("Missing review data.");

    private void SaveReviewValue(JsonObject question, string key, object value)
    {
        if (exam is not { } current) return;
        current.SetQuestionProperty(question, key, JsonSerializer.SerializeToNode(value));
        RefreshExamTitle();
        status.Text = "Review PBQ changes applied. Save the exam to keep them.";
    }

    private void OpenReviewDesigner(JsonObject question)
    {
        var data = ReadReview(question);
        var body = ReviewBody();
        var ticket = new TextArea { Text = (data.UsesQuestionScenario ? data.ScenarioFor(ExamDocument.Value(question, "Stem")) : data.Ticket), Height = 110 };
        var logs = new TextArea { Text = EventsText(data.Events), Height = 220 };
        var responses = new TextArea { Text = string.Join(Environment.NewLine, data.Responses), Height = 80 };
        var enableRca = new CheckBox { Text = "Include instructor-scored written response", Checked = data.RcaRubric != null || data.UsesQuestionScenario, Enabled = !data.UsesQuestionScenario };
        var fields = AddReviewWrittenFields(body: null, data, data.RcaRubric, "Instructor guidance");
        var rubric = new TextArea { Text = data.ExamRubric == null ? "" : RubricText(data.ExamRubric), Height = 180 };
        body.Items.Add(Heading("Scenario")); body.Items.Add(ticket);
        body.Items.Add(Heading("Evidence and logs")); body.Items.Add(ReviewLabel("One tab-separated line per event: time/reference, source, account, message, optional raw data."));
        body.Items.Add(logs);
        body.Items.Add(ActionButton("Import TSV", () =>
        {
            using var picker = new OpenFileDialog { Title = "Import tab-separated logs" };
            picker.Filters.Add(new FileFilter("Tab-separated logs", ".tsv", ".txt"));
            if (picker.ShowDialog(this) != DialogResult.Ok) return;
            try
            {
                logs.Text += Environment.NewLine + EventsText(ParseReviewEvents(File.ReadAllText(picker.FileName), []));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                MessageBox.Show(this, error.Message, "Could not import evidence");
            }
        }));
        if (!data.UsesQuestionScenario)
        {
            body.Items.Add(Heading("First response choices (one per line)")); body.Items.Add(responses);
        }
        body.Items.Add(enableRca);
        body.Items.Add(fields.Panel);
        body.Items.Add(Heading("Auto-score rubric (optional)"));
        body.Items.Add(ReviewLabel("Tab-separated: prompt, points, accepted concept, option concept, statement. Repeat the scoring columns for each option."));
        body.Items.Add(ActionButton("Load sample rubric", () => rubric.Text = RubricText(ReviewExamRubric.Sample(data.IsVulnerabilityReview, !data.UsesQuestionScenario))));
        body.Items.Add(rubric);
        bool accepted = false;
        ShowReviewDialog(data.Title + " Designer", body, () =>
        {
            data.Ticket = ticket.Text.Trim();
            data.Events = ParseReviewEvents(logs.Text, data.Events);
            data.Responses = ReviewLines(responses.Text).Distinct().ToList();
            data.RcaRubric = enableRca.Checked == true ? fields.Read() : null;
            data.ExamRubric = string.IsNullOrWhiteSpace(rubric.Text) ? null : ParseReviewRubric(rubric.Text, data.ExamRubric);
            if (data.Ticket.Length == 0 || data.Events.Count == 0) throw new InvalidDataException("Enter a scenario and at least one evidence row.");
            if (!data.UsesQuestionScenario && data.Responses.Count < 2) throw new InvalidDataException("Enter at least two response options.");
            if (data.IsVulnerabilityReview && (data.Events.Count(LogAnalysisData.IsScanFinding) < 2 ||
                !data.Events.Any(row => row.Source.Equals(LogAnalysisData.AssetInventory, StringComparison.OrdinalIgnoreCase))))
                throw new InvalidDataException("Include at least two Scan report findings and one Asset inventory row.");
            accepted = true; return true;
        });
        if (!accepted) return;

        var answerBody = ReviewBody();
        AddReviewEvidence(answerBody, data);
        var answer = AddReviewFindings(answerBody, data, data.Key);
        var weights = new[] { data.AccountPoints, data.TimelinePoints, data.EvidencePoints, data.ResponsePoints }
            .Select(value => new TextBox { Text = value.ToString(), Width = 85 }).ToArray();
        if (!data.IsCommunicationReview)
        {
            string[] labels = ["Account points", "Timeline / priority points", "Evidence points", "Response points"];
            foreach (int i in data.IsVulnerabilityReview ? new[] { 1 } : new[] { 0, 1, 2, 3 })
            { answerBody.Items.Add(ReviewLabel(labels[i])); answerBody.Items.Add(weights[i]); }
        }
        ShowReviewDialog(data.Title + " — Answer key", answerBody, () =>
        {
            data.Key = answer();
            var points = weights.Select(box => int.TryParse(box.Text, out int n) && n is >= 1 and <= 100 ? n : 0).ToArray();
            if (!data.IsCommunicationReview && (data.IsVulnerabilityReview ? points[1] == 0 : points.Contains(0)))
                throw new InvalidDataException("Point values must be between 1 and 100.");
            (data.AccountPoints, data.TimelinePoints, data.EvidencePoints, data.ResponsePoints) = (points[0], points[1], points[2], points[3]);
            if (data.IsVulnerabilityReview && !data.Events.Where(LogAnalysisData.IsScanFinding).Select(row => row.Id).ToHashSet().SetEquals(data.Key.Timeline))
                throw new InvalidDataException("Rank all scan findings.");
            if (!data.UsesQuestionScenario && (data.Key.Account.Length == 0 || data.Key.Timeline.Count == 0 || data.Key.Evidence.Count == 0 || data.Key.Response.Length == 0))
                throw new InvalidDataException("Complete all four grading criteria.");
            if (data.ExamRubric != null && !data.ExamRubric.CanGrade(data))
                throw new InvalidDataException("The auto-score rubric or answer key is incomplete. Configure RCA guidance for incident auto-scoring.");
            bool changed = !JsonNode.DeepEquals(question["LogAnalysis"], JsonSerializer.SerializeToNode(data));
            SaveReviewValue(question, "LogAnalysis", data);
            if (exam is { } current)
            {
                if (changed)
                {
                    current.SetQuestionProperty(question, "LogAnalysisRcaAttempt", null);
                    current.SetQuestionProperty(question, "AutoScoredReviewAttempt", null);
                }
                if (data.UsesQuestionScenario) current.SetQuestionProperty(question, "Stem", JsonValue.Create(data.Ticket));
            }
            InvalidateQuestionPreview(); return true;
        });
    }

    private static void AddReviewEvidence(StackLayout body, LogAnalysisData data)
    {
        body.Items.Add(Heading("Evidence"));
        var sources = new[] { "All sources" }.Concat(data.Events.Select(row => row.Source).Distinct()).ToArray();
        var source = new DropDown { DataStore = sources, SelectedIndex = 0 };
        var search = new TextBox { PlaceholderText = "Filter events by time, account, message, or raw data" };
        var list = new StackLayout { Spacing = 6, HorizontalContentAlignment = HorizontalAlignment.Stretch };
        body.Items.Add(source); body.Items.Add(search);
        body.Items.Add(new Scrollable { Content = list, Height = 225 });
        void Refresh()
        {
            list.Items.Clear();
            foreach (var row in data.Events.Where(row =>
                (source.SelectedIndex <= 0 || row.Source == sources[source.SelectedIndex]) &&
                (row.Caption + " " + row.Account + " " + row.Raw).Contains(search.Text ?? "", StringComparison.OrdinalIgnoreCase)))
                list.Items.Add(ReviewLabel(row.Caption + (row.Account.Length > 0 ? " | " + row.Account : "") +
                    (row.Raw.Length > 0 ? Environment.NewLine + row.Raw : "")));
        }
        source.SelectedIndexChanged += (_, _) => Refresh();
        search.TextChanged += (_, _) => Refresh();
        Refresh();
    }

    private static Func<LogAnalysisAnswer> AddReviewFindings(StackLayout body, LogAnalysisData data, LogAnalysisAnswer? prior)
    {
        prior ??= new LogAnalysisAnswer();
        if (data.IsCommunicationReview) return () => new LogAnalysisAnswer();
        var accounts = new[] { "" }.Concat(data.Events.Select(row => row.Account.Trim()).Where(s => s.Length > 0).Distinct()).ToArray();
        var account = new DropDown { DataStore = accounts.Select(s => s.Length == 0 ? "Choose account" : s).ToArray(), SelectedIndex = Math.Max(0, Array.IndexOf(accounts, prior.Account)) };
        if (!data.IsVulnerabilityReview) { body.Items.Add(Heading("Affected account")); body.Items.Add(account); }
        var rows = data.IsVulnerabilityReview ? data.Events.Where(LogAnalysisData.IsScanFinding).ToArray() : data.Events.ToArray();
        var names = new[] { "Choose event" }.Concat(rows.Select(row => row.Caption)).ToArray();
        var order = new List<DropDown>();
        body.Items.Add(Heading(data.IsVulnerabilityReview ? "Prioritize scan findings" : "Reconstruct the timeline (leave unused positions blank)"));
        for (int i = 0; i < rows.Length; i++)
        {
            var selector = new DropDown { DataStore = names, SelectedIndex = i < prior.Timeline.Count ? Array.FindIndex(rows, row => row.Id == prior.Timeline[i]) + 1 : 0 };
            body.Items.Add(ReviewLabel($"Position {i + 1}")); body.Items.Add(selector); order.Add(selector);
        }
        var evidence = rows.Select(row => new CheckBox { Text = row.Caption, Checked = prior.Evidence.Contains(row.Id) }).ToArray();
        var responses = new[] { "" }.Concat(data.Responses).ToArray();
        var response = new DropDown { DataStore = responses.Select(s => s.Length == 0 ? "Choose response" : s).ToArray(), SelectedIndex = Math.Max(0, Array.IndexOf(responses, prior.Response)) };
        if (!data.IsVulnerabilityReview)
        {
            body.Items.Add(Heading("Supporting evidence"));
            foreach (var check in evidence) body.Items.Add(check);
            body.Items.Add(Heading("First response")); body.Items.Add(response);
        }
        return () =>
        {
            var timeline = order.Where(box => box.SelectedIndex > 0).Select(box => rows[box.SelectedIndex - 1].Id).ToList();
            if (timeline.Distinct().Count() != timeline.Count) throw new InvalidDataException("Use each timeline event only once.");
            return new LogAnalysisAnswer { Account = accounts[Math.Max(0, account.SelectedIndex)], Timeline = timeline,
                Evidence = rows.Where((row, i) => evidence[i].Checked == true).Select(row => row.Id).ToList(),
                Response = responses[Math.Max(0, response.SelectedIndex)] };
        };
    }

    private static (StackLayout Panel, Func<LogAnalysisRca> Read) AddReviewWrittenFields(StackLayout? body, LogAnalysisData data, LogAnalysisRca? prior, string heading)
    {
        var panel = ReviewBody(); prior ??= new LogAnalysisRca();
        panel.Items.Add(Heading(heading));
        var boxes = new List<TextArea>();
        for (int i = 0; i < LogAnalysisRca.FieldCount(data.IsCommunicationReview); i++)
        {
            panel.Items.Add(ReviewLabel(LogAnalysisRca.Label(i, data.IsVulnerabilityReview, data.IsCommunicationReview)));
            var box = new TextArea { Text = LogAnalysisRca.Fields[i].Read(prior), Height = 75 };
            boxes.Add(box); panel.Items.Add(box);
        }
        body?.Items.Add(panel);
        return (panel, () =>
        {
            var result = new LogAnalysisRca();
            for (int i = 0; i < boxes.Count; i++) LogAnalysisRca.Fields[i].Write(result, boxes[i].Text.Trim());
            return result;
        });
    }

    private Control CreateReviewCandidate(JsonObject question)
    {
        var data = ReadReview(question);
        var panel = ReviewBody();
        panel.Items.Add(Heading(data.Title));
        panel.Items.Add(ReviewLabel((data.UsesQuestionScenario ? data.ScenarioFor(ExamDocument.Value(question, "Stem")) : data.Ticket)));
        panel.Items.Add(ActionButton("Launch coached practice", () => RunReview(question, data, false)));
        if (data.ExamRubric?.CanGrade(data) == true)
            panel.Items.Add(ActionButton("Preview auto-scored review", () => RunReview(question, data, true)));
        var attempt = question["LogAnalysisRcaAttempt"]?.Deserialize<LogAnalysisRcaAttempt>();
        if (attempt != null)
        {
            panel.Items.Add(ReviewLabel($"Automatic score: {attempt.LogScore}/{attempt.LogMaximum}; written grade: {(attempt.RcaScores == null ? "pending" : attempt.RcaScores.Sum().ToString())}"));
            if (data.RcaRubric != null) panel.Items.Add(ActionButton("Grade written submission", () => GradeReview(question, data, attempt)));
        }
        var auto = question["AutoScoredReviewAttempt"]?.Deserialize<ReviewExamAttempt>();
        if (auto != null) panel.Items.Add(ReviewLabel($"Auto-score: {auto.Score.EarnedPoints}/{auto.Score.AvailablePoints}"));
        return new Scrollable { Content = panel };
    }

    private void RunReview(JsonObject question, LogAnalysisData data, bool autoScore)
    {
        var panel = ReviewBody();
        panel.Items.Add(ReviewLabel((data.UsesQuestionScenario ? data.ScenarioFor(ExamDocument.Value(question, "Stem")) : data.Ticket)));
        AddReviewEvidence(panel, data);
        var previous = question["LogAnalysisRcaAttempt"]?.Deserialize<LogAnalysisRcaAttempt>();
        var automatic = question["AutoScoredReviewAttempt"]?.Deserialize<ReviewExamAttempt>();
        var prior = autoScore ? automatic?.Response.IncidentFindings : previous?.Findings;
        if (autoScore && data.IsVulnerabilityReview)
            prior = new LogAnalysisAnswer { Timeline = automatic?.Response.RankedFindings ?? [] };
        var findings = AddReviewFindings(panel, data, prior);
        var choices = new Dictionary<string, (DropDown Selector, ReviewChoice[] Options)>();
        if (autoScore)
        {
            foreach (var criterion in data.ExamRubric!.Criteria)
            {
                var options = criterion.Choices.ToArray(); Random.Shared.Shuffle(options);
                panel.Items.Add(Heading(criterion.Prompt));
                var selector = new DropDown { DataStore = new[] { "Choose answer" }.Concat(options.Select(o => o.Text)).ToArray(),
                    SelectedIndex = Array.FindIndex(options, o => o.Id == automatic?.Response.Choices.GetValueOrDefault(criterion.Id)) + 1 };
                panel.Items.Add(selector); choices.Add(criterion.Id, (selector, options));
            }
        }
        Func<LogAnalysisRca>? written = !autoScore && data.RcaRubric != null ? AddReviewWrittenFields(panel, data, previous?.Response, "Written response").Read : null;
        ShowReviewDialog(data.Title, panel, () =>
        {
            var answer = findings();
            if (autoScore)
            {
                var response = new ReviewExamResponse { IncidentFindings = data.UsesQuestionScenario ? null : answer, RankedFindings = data.IsVulnerabilityReview ? answer.Timeline : [] };
                foreach (var pair in choices)
                    if (pair.Value.Selector.SelectedIndex > 0) response.Choices[pair.Key] = pair.Value.Options[pair.Value.Selector.SelectedIndex - 1].Id;
                var score = data.ExamRubric!.Grade(data, response);
                SaveReviewValue(question, "AutoScoredReviewAttempt", new ReviewExamAttempt(response, score));
                status.Text = $"Auto-scored review: {score.EarnedPoints}/{score.AvailablePoints}";
            }
            else
            {
                var attempt = new LogAnalysisRcaAttempt { Response = written?.Invoke() ?? new(), Findings = answer,
                    LogScore = data.Grade(answer), LogMaximum = data.TotalPoints,
                    RankedFindings = data.IsVulnerabilityReview ? answer.Timeline.Select(id => data.Events.First(row => row.Id == id).Caption).ToList() : [] };
                SaveReviewValue(question, "LogAnalysisRcaAttempt", attempt);
                status.Text = $"Automatic score: {attempt.LogScore}/{attempt.LogMaximum}" +
                    (written != null ? " — Written response awaiting instructor grade." : "");
            }
            InvalidateQuestionPreview(); return true;
        });
    }

    private void GradeReview(JsonObject question, LogAnalysisData data, LogAnalysisRcaAttempt attempt)
    {
        var body = ReviewBody();
        body.Items.Add(ReviewLabel($"Automatic score: {attempt.LogScore}/{attempt.LogMaximum}"));
        if (attempt.RankedFindings.Count > 0) body.Items.Add(ReviewLabel(string.Join(Environment.NewLine, attempt.RankedFindings)));
        var grades = new List<DropDown>();
        for (int i = 0; i < LogAnalysisRca.FieldCount(data.IsCommunicationReview); i++)
        {
            body.Items.Add(Heading(LogAnalysisRca.Label(i, data.IsVulnerabilityReview, data.IsCommunicationReview)));
            body.Items.Add(ReviewLabel(LogAnalysisRca.Fields[i].Read(attempt.Response)));
            body.Items.Add(ReviewLabel("Instructor guidance: " + LogAnalysisRca.Fields[i].Read(data.RcaRubric!)));
            var grade = new DropDown { DataStore = new[] { "Choose score", "0 — unsupported", "1 — partially supported", "2 — clear and supported" },
                SelectedIndex = attempt.RcaScores != null && i < attempt.RcaScores.Length ? attempt.RcaScores[i] + 1 : 0 };
            grades.Add(grade); body.Items.Add(grade);
        }
        var feedback = new TextArea { Text = attempt.Feedback, Height = 90 };
        body.Items.Add(Heading("Feedback")); body.Items.Add(feedback);
        ShowReviewDialog("Instructor grading", body, () =>
        {
            if (grades.Any(box => box.SelectedIndex <= 0)) throw new InvalidDataException("Grade every written response.");
            attempt.RcaScores = grades.Select(box => box.SelectedIndex - 1).ToArray(); attempt.Feedback = feedback.Text.Trim();
            SaveReviewValue(question, "LogAnalysisRcaAttempt", attempt); InvalidateQuestionPreview(); return true;
        });
    }
}
