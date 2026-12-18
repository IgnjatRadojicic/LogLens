// Runs the accuracy test's logs (written by tools/SampleGen) through LogLens. Usage, from the repo root:
//   dotnet run --project tools/AccuracyRun -- model tests/accuracy           asks the local model, saves after every answer
//   dotnet run --project tools/AccuracyRun -- prompts tests/accuracy <file>  writes the same texts for another model

using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using LogLens.AI.Explaining;
using LogLens.AI.Foundry;
using LogLens.Core;
using LogLens.Core.Grouping;

if (args.Length < 2)
{
    Console.Error.WriteLine("Usage: model <folder> | prompts <folder> <file>");
    return 2;
}

var json = new JsonSerializerOptions(JsonSerializerDefaults.Web)
{
    WriteIndented = true,
    Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
};
var folder = args[1];
var problems = Directory.GetFiles(Path.Combine(folder, "logs"), "*.log").Order(StringComparer.Ordinal)
    .Select(path => (Id: Path.GetFileNameWithoutExtension(path), Group: OnlyGroup(path)))
    .ToList();

if (args[0] == "prompts")
{
    File.WriteAllText(args[2], JsonSerializer.Serialize(problems.Select(p => new { p.Id, Input = ProblemPrompt.For(p.Group)[^1].Text }), json));
    Console.WriteLine($"{problems.Count} prompts written");
    return 0;
}

var file = Path.Combine(folder, "phi-4-mini.json");
var answers = File.Exists(file) ? JsonSerializer.Deserialize<List<Answer>>(File.ReadAllText(file), json)! : [];
var left = problems.Where(p => answers.All(a => a.Id != p.Id)).ToList();
Console.WriteLine($"{left.Count} of {problems.Count} problems to explain");

await using var backend = await FoundryLocalBackend.StartAsync(FoundryLocalSettings.FromEnvironment());
var explainer = new ProblemExplainer(backend.ChatClient);
foreach (var (id, group) in left)
{
    var result = await explainer.ExplainAsync(group);
    var e = result.Explanation;
    answers.Add(new(id, e?.Title, e?.Kind, e?.WhatHappened, e?.LikelyCause, e?.SuggestedFix, e?.Evidence?.Level, e?.Evidence?.Reason,
        e?.EvidenceQuote, result.Attempts, Math.Round(result.Duration.TotalSeconds, 1), result.Error));
    File.WriteAllText(file, JsonSerializer.Serialize(answers.OrderBy(a => a.Id, StringComparer.Ordinal), json));
    Console.WriteLine($"{answers.Count,3} {id}: {e?.Evidence?.Level} {result.Duration.TotalSeconds:N0} s");
}

return 0;

static ErrorGroup OnlyGroup(string path)
{
    var groups = new LogAnalyzer().AnalyzeFile(path).Grouping.Groups;
    return groups.Count == 1 ? groups[0] : throw new InvalidOperationException($"{path}: {groups.Count} groups instead of 1.");
}

internal sealed record Answer(
    string Id, string? Title, ProblemKind? Kind, string? LogShows, string? Cause, string? Fix,
    EvidenceLevel? Evidence, string? EvidenceReason, string? EvidenceLine, int Attempts, double Seconds, string? Error);
