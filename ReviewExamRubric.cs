using System;
using System.Collections.Generic;
using System.Linq;
namespace ExamCreator_Eto.Forms;

public sealed class ReviewChoice
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Text { get; set; } = "";
    public string Concept { get; set; } = "";
}

public sealed class ReviewCriterion
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Prompt { get; set; } = "";
    public int Points { get; set; } = 1;
    public string AcceptedConcept { get; set; } = "";
    public List<ReviewChoice> Choices { get; set; } = new();
}

public sealed class ReviewExamResponse
{
    public Dictionary<string, string> Choices { get; set; } = new();
    public List<string> RankedFindings { get; set; } = new();
    public LogAnalysisAnswer? IncidentFindings { get; set; }
}

public sealed record ReviewExamScore(int EarnedPoints, int AvailablePoints);

public sealed record ReviewExamAttempt(ReviewExamResponse Response, ReviewExamScore Score);

public sealed class ReviewExamRubric
{
    public List<ReviewCriterion> Criteria { get; set; } = new();

    internal bool IsValid => Criteria.Count > 0 &&
        Criteria.Select(c => c.Id).Distinct().Count() == Criteria.Count &&
        Criteria.All(c => c.Points is >= 1 and <= 100 &&
            !string.IsNullOrWhiteSpace(c.Prompt) && !string.IsNullOrWhiteSpace(c.AcceptedConcept) &&
            c.Choices.Count >= 2 && c.Choices.Select(o => o.Id).Distinct().Count() == c.Choices.Count &&
            c.Choices.All(o => !string.IsNullOrWhiteSpace(o.Text) && !string.IsNullOrWhiteSpace(o.Concept)) &&
            c.Choices.Any(o => o.Concept.Equals(c.AcceptedConcept, StringComparison.OrdinalIgnoreCase)) &&
            c.Choices.Any(o => !o.Concept.Equals(c.AcceptedConcept, StringComparison.OrdinalIgnoreCase)));

    internal bool CanGrade(LogAnalysisData data)
    {
        if (!IsValid) return false;
        if (!data.UsesQuestionScenario)
        {
            var ids = data.Events.Select(row => row.Id).ToHashSet();
            return data.RcaRubric != null &&
                new[] { data.AccountPoints, data.TimelinePoints, data.EvidencePoints, data.ResponsePoints }
                    .All(points => points is >= 1 and <= 100) &&
                !string.IsNullOrWhiteSpace(data.Key.Account) &&
                data.Events.Any(row => row.Account.Trim().Equals(data.Key.Account, StringComparison.OrdinalIgnoreCase)) &&
                data.Key.Timeline.Count > 0 && data.Key.Timeline.All(ids.Contains) &&
                data.Key.Evidence.Count > 0 && data.Key.Evidence.All(ids.Contains) &&
                !string.IsNullOrWhiteSpace(data.Key.Response) && data.Responses.Contains(data.Key.Response);
        }
        if (!data.IsVulnerabilityReview) return true;
        var findings = data.Events.Where(LogAnalysisData.IsScanFinding).Select(row => row.Id).ToHashSet();
        return data.TimelinePoints is >= 1 and <= 100 && findings.Count >= 2 &&
            data.Key.Timeline.Count == findings.Count && findings.SetEquals(data.Key.Timeline);
    }

    public ReviewExamScore Grade(LogAnalysisData data, ReviewExamResponse response)
    {
        if (!CanGrade(data))
            throw new InvalidOperationException("Configure a valid auto-scoring rubric before grading.");
        int available = Criteria.Sum(criterion => criterion.Points);
        int earned = 0;
        foreach (var criterion in Criteria)
        {
            if (response.Choices.TryGetValue(criterion.Id, out var selected) &&
                criterion.Choices.FirstOrDefault(choice => choice.Id == selected) is { } option &&
                option.Concept.Equals(criterion.AcceptedConcept, StringComparison.OrdinalIgnoreCase))
                earned += criterion.Points;
        }
        if (data.IsVulnerabilityReview)
        {
            available += data.TimelinePoints;
            if (data.Key.Timeline.SequenceEqual(response.RankedFindings)) earned += data.TimelinePoints;
        }
        if (!data.UsesQuestionScenario)
        {
            available += data.TotalPoints;
            if (response.IncidentFindings is { } incident) earned += data.Grade(incident);
        }
        return new(earned, available);
    }

    internal static ReviewExamRubric Sample(bool vulnerability, bool incidentResponse = false) => new()
    {
        Criteria = incidentResponse
            ? [
                Item("What happened?", "An MFA approval for m.chen was followed by VPN session V104 and a sign-in on unmanaged-07.", "The logs link m.chen’s MFA approval to suspicious remote access and a new-device sign-in associated with V104.", "The only successful sign-in was the scheduled service-account event."),
                Item("Likely root cause", "Unexpected prompts followed by an approval support suspected MFA prompt abuse. The approval source still needs confirmation.", "MFA fatigue is a plausible explanation, and the logs leave open who approved the request.", "The logs prove that a stolen session token was replayed."),
                Item("Confirmed impact", "A VPN session and a new-device sign-in were recorded under m.chen. Data access remains unverified.", "The confirmed scope is remote access and the device sign-in tied to V104. The investigation has yet to establish resource access or data loss.", "The endpoint sign-in confirms that internal data was exfiltrated."),
                Item("What still needs verification?", "Confirm whether the employee approved the prompt and recognizes the device. Check session, endpoint, and resource-access logs.", "Validate the MFA approval and device ownership with the employee, then investigate related sessions and possible data access or transfer.", "Close the incident once the suspicious session is revoked.")
              ]
            : vulnerability
            ? [
                Item("Why should the top finding go first?", "Public exposure, observed exploitation, and critical remote access.", "The gateway is business critical, reachable from the internet, and affected by an actively exploited issue.", "The highest scanner severity always determines priority."),
                Item("Remediation plan", "Coordinate a rolling update with Network Operations and test each gateway.", "Apply the supported fix one gateway at a time and validate service availability.", "Take both gateways offline without coordinating a maintenance window."),
                Item("Remediation verification", "Keep the finding open. Confirm the fixed version, rerun the external scan, and test login.", "Treat the timeout as inconclusive and verify both installed version and successful external retest.", "Close the finding because the timed-out scan reports no issue."),
                Item("Exception follow-up", "Track EX-17, verify isolation, and address the finding before the exception expires.", "Confirm the exception owner, controls, and expiry, then schedule remediation or reapproval.", "Permanently ignore the isolated training system.")
              ]
            : [
                Item("Shift handoff · Confirmed activity", "An MFA approval was recorded for m.chen, followed by VPN session V104 and an unmanaged-device sign-in.", "The logs link m.chen’s MFA approval and the new device sign-in to the suspicious VPN activity, session V104.", "All user accounts were affected."),
                Item("Shift handoff · Containment", "VPN session V104 was revoked at 09:22:10 UTC.", "At 09:22:10 UTC, the suspicious remote-access session was terminated.", "The source logs confirm that the entire VPN gateway was reset."),
                Item("Shift handoff · Next action and owner", "Incoming SOC analyst: verify the user's activity and review sessions, resource access, and transfers.", "The next analyst should confirm the device with the user and check related access and transfer logs.", "Escalate with no remaining investigative actions."),
                Item("Management update · Scope and containment", "Suspicious access was recorded for one account, and the affected session has been revoked.", "The team terminated a suspicious remote-access session involving one employee account.", "All production systems were compromised."),
                Item("Management update · Impact and uncertainty", "Data access and loss are still being assessed.", "The investigation has yet to establish whether any data was accessed or transferred.", "The sign-in logs prove that data was stolen."),
                Item("Management update · Follow-up", "The SOC will verify the scope and update the incident lead after reviewing access evidence.", "The incident lead will receive an update from the SOC once the access review is complete.", "Close the incident and send no further updates.")
              ]
    };

    private static ReviewCriterion Item(string prompt, string first, string alternate, string incorrect) => new()
    {
        Prompt = prompt, Points = 2, AcceptedConcept = "supported",
        Choices =
        [
            new() { Text = first, Concept = "supported" },
            new() { Text = alternate, Concept = "supported" },
            new() { Text = incorrect, Concept = "unsupported" }
        ]
    };
}
