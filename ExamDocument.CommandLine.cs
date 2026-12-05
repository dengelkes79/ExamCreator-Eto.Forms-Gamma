using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ExamCreator_Eto.Forms;

internal sealed record CommandRule(string Command, string Aliases, string Output, bool Required)
{
    internal IEnumerable<string> Tokens() => new[] { Command }.Concat((Aliases ?? "").Split('|'))
        .Select(token => token?.Trim() ?? "").Where(token => token.Length != 0);
}

internal sealed record CommandLineData
{
    internal static readonly string[] Profiles = ["PowerShell", "Windows CMD", "Bash", "Cisco IOS"];
    public string Profile { get; init; } = "PowerShell";
    public string Welcome { get; init; } = "Simulated terminal. Enter a command to begin.";
    public string UnknownResponse { get; init; } = "Command not recognized in this simulation.";
    public bool CaseSensitive { get; init; }
    public bool EnforceOrder { get; init; } = true;
    public VirtualNetworkProfile Network { get; init; } = new();
    public CommandRule[] Rules { get; init; } = [];
    internal string Prompt => Profile switch
    {
        "Windows CMD" => @"C:\>",
        "Bash" => "student@lab:~$",
        "Cisco IOS" => "Router#",
        _ => @"PS C:\>"
    };

    internal StringComparer Comparer => CaseSensitive ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;
    internal bool Valid => Rules.Any(rule => rule.Required) &&
        Rules.All(rule => !string.IsNullOrWhiteSpace(rule.Command)) &&
        Rules.SelectMany(rule => rule.Tokens()).GroupBy(token => token, Comparer).All(group => group.Count() == 1);
}

internal sealed class CommandLineSession(CommandLineData data)
{
    private readonly HashSet<int> completed = new();
    internal bool Completed => data.Rules.Select((rule, index) => (rule, index))
        .All(entry => !entry.rule.Required || completed.Contains(entry.index));

    internal string Run(string command)
    {
        command = command.Trim();
        if (command.Length == 0) return "";
        if (command.Length > 1000) return "Command exceeds the 1,000-character limit.";
        int index = Array.FindIndex(data.Rules, rule => rule.Tokens().Contains(command, data.Comparer));
        if (index < 0) return data.Network.SimulatePing(command, data.Profile) ?? data.UnknownResponse;
        if (data.EnforceOrder && data.Rules[index].Required)
            for (int earlier = 0; earlier < index; earlier++)
                if (data.Rules[earlier].Required && !completed.Contains(earlier))
                    return "Complete the earlier required step before running this command.";
        completed.Add(index);
        return data.Rules[index].Output ?? "";
    }

    internal void Reset() => completed.Clear();
}

internal sealed partial class ExamDocument
{
    internal static CommandLineData ReadCommandLine(JsonObject question)
    {
        var data = question["CommandLine"]?.Deserialize<CommandLineData>() ?? new CommandLineData();
        var network = data.Network ?? new VirtualNetworkProfile();
        return data with
        {
            Profile = string.IsNullOrWhiteSpace(data.Profile) ? "PowerShell" : data.Profile,
            Welcome = data.Welcome ?? "",
            UnknownResponse = data.UnknownResponse ?? "",
            Rules = (data.Rules ?? []).OfType<CommandRule>().ToArray(),
            Network = new VirtualNetworkProfile { Hosts = (network.Hosts ?? []).OfType<VirtualNetworkHost>().ToList() }
        };
    }

    internal void UpdateCommandLine(JsonObject question, CommandLineData draft)
    {
        if (!Flag(question, "IsCommandLine") || !Questions.Contains(question))
            throw new InvalidDataException("Select a Command-Line Simulation question from this exam.");
        if (!draft.Valid)
            throw new InvalidDataException("Enter a command for every rule, mark at least one rule required, and give each command and alias a unique spelling.");

        var value = question["CommandLine"]?.DeepClone().AsObject() ?? new JsonObject();
        foreach (var property in JsonSerializer.SerializeToNode(draft)!.AsObject())
            value[property.Key] = property.Value?.DeepClone();
        if (JsonNode.DeepEquals(question["CommandLine"], value)) return;
        question["CommandLine"] = value;
        IsDirty = true;
    }
}
