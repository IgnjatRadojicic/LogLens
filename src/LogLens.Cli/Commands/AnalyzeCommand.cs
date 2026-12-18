using System.ComponentModel;
using LogLens.AI.Foundry;
using LogLens.Cli.Analysis;
using LogLens.Cli.Output;
using Spectre.Console;
using Spectre.Console.Cli;

namespace LogLens.Cli.Commands;

internal sealed class AnalyzeSettings : ModelSettings
{
    [CommandArgument(0, "<logs>")]
    [Description("Log files to analyze. Several files are merged: one problem is one row. Use - to read standard input.")]
    public string[] Logs { get; set; } = [];

    [CommandOption("--no-ai")]
    [Description("Only read and group the logs; do not start the model.")]
    public bool NoAi { get; set; }

    [CommandOption("-t|--top <N>")]
    [Description("Explain the first N groups of the table; 0 explains all of them. About 20 s per group.")]
    [DefaultValue(5)]
    public int Top { get; set; } = 5;

    [CommandOption("-g|--group <GROUP>")]
    [Description("Explain only this group: its number in the table, or the start of its id.")]
    public string? Group { get; set; }

    [CommandOption("-f|--format <NAME>")]
    [Description("Read the logs as this format instead of detecting it. 'loglens formats' lists them.")]
    public string? Format { get; set; }

    [CommandOption("-c|--config <PATH>")]
    [Description("The loglens.json to use. By default the one next to the first log, then in the current folder.")]
    public string? Config { get; set; }

    [CommandOption("--json")]
    [Description("Write one JSON document to standard output instead of the report.")]
    public bool Json { get; set; }

    public override ValidationResult Validate()
    {
        if (Logs.Length == 0)
        {
            return ValidationResult.Error("Give at least one log file, or - for standard input.");
        }

        if (Logs.Count(l => l == LogSource.StdinArgument) > 1)
        {
            return ValidationResult.Error("Standard input (-) can be given only once.");
        }

        if (Logs.FirstOrDefault(l => l != LogSource.StdinArgument && !File.Exists(l)) is { } missing)
        {
            return ValidationResult.Error($"The log file '{missing}' does not exist.");
        }

        var twice = Logs.Where(l => l != LogSource.StdinArgument)
            .GroupBy(Path.GetFullPath, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault(g => g.Count() > 1);
        if (twice is not null)
        {
            return ValidationResult.Error($"The log file '{twice.First()}' is given twice; its problems would be counted twice.");
        }

        return Top < 0 ? ValidationResult.Error("--top must be 0 or more.") : ValidationResult.Success();
    }
}

/// <summary>The settings every command that starts the model shares.</summary>
internal class ModelSettings : CommandSettings
{
    [CommandOption("-m|--model <VARIANT>")]
    [Description($"Use this model variant, e.g. Phi-4-mini-instruct-generic-gpu:5, instead of choosing one. Same as {FoundryLocalSettings.ModelEnvironmentVariable}.")]
    public string? Model { get; set; }

    [CommandOption("--double-check")]
    [Description("After each explanation, ask the model 3 more times and lower the evidence level when its causes disagree. Slower.")]
    public bool DoubleCheck { get; set; }

    [CommandOption("--cpu")]
    [Description("Allow the CPU variant when no GPU or NPU variant loads. It takes minutes per group.")]
    public bool Cpu { get; set; }

    [CommandOption("--mock", IsHidden = true)]
    [Description("Use a pretend model with canned answers instead of Foundry Local, to try the CLI.")]
    public bool Mock { get; set; }

    public IModelHost CreateModelHost()
    {
        if (Mock)
        {
            return new MockModelHost();
        }

        var settings = FoundryLocalSettings.FromEnvironment() with { AllowCpu = Cpu };
        if (!string.IsNullOrWhiteSpace(Model))
        {
            settings = settings with { RequestedVariantId = Model.Trim() };
        }

        return new FoundryModelHost(settings);
    }
}

internal sealed class AnalyzeCommand : AsyncCommand<AnalyzeSettings>
{
    public override async Task<int> ExecuteAsync(CommandContext context, AnalyzeSettings settings, CancellationToken cancellationToken)
    {
        var stderr = Consoles.StandardError();
        IReportView view = settings.Json ? new JsonView(stderr, Console.Out) : new ConsoleView(AnsiConsole.Console);
        var request = new AnalyzeRequest(
            [.. settings.Logs.Select(LogSource.From)],
            settings.Format,
            settings.Config,
            UseModel: !settings.NoAi,
            settings.Top,
            settings.Group,
            settings.DoubleCheck);

        try
        {
            var report = await new AnalyzeRunner(settings.CreateModelHost(), view, Console.In).RunAsync(request, cancellationToken);
            return report.ExitCode;
        }
        catch (CliException e)
        {
            stderr.MarkupLineInterpolated($"[red]Error:[/] {e.Message}");
            return ExitCodes.Failure;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            stderr.MarkupLine("[yellow]Stopped by Ctrl+C.[/]"); // while reading, before there was anything to show
            return ExitCodes.Failure;
        }
    }
}
