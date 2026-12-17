using System.ComponentModel;
using LogLens.AI.Foundry;
using LogLens.Cli.Analysis;
using LogLens.Cli.Output;
using Spectre.Console;
using Spectre.Console.Cli;

namespace LogLens.Cli.Commands;

internal sealed class DoctorSettings : ModelSettings
{
    [CommandOption("--start")]
    [Description("Also start Foundry Local and load the model, as analyze would: shows which variant loads, or why none does.")]
    public bool Start { get; set; }
}

/// <summary>What LogLens knows about the model before starting it, and with --start whether it starts.</summary>
internal sealed class DoctorCommand : AsyncCommand<DoctorSettings>
{
    public override async Task<int> ExecuteAsync(CommandContext context, DoctorSettings settings, CancellationToken cancellationToken)
    {
        var foundry = FoundryLocalSettings.FromEnvironment();
        var requested = string.IsNullOrWhiteSpace(settings.Model) ? foundry.RequestedVariantId : settings.Model.Trim();
        var memory = new VariantMemory(foundry.MemoryPath);
        var remembered = memory.Load();

        var table = new Table().Border(TableBorder.Rounded).BorderColor(Color.Grey).HideHeaders().AddColumn("").AddColumn("");
        Row(table, "Model", foundry.ModelAlias);
        Row(table, "Requested variant", requested ?? $"none (choose the best; set {FoundryLocalSettings.ModelEnvironmentVariable} or --model to pick one)");
        Row(table, "CPU variant", settings.Cpu ? "allowed (--cpu)" : "only with --cpu");
        Row(table, "NPU", NpuDetector.HasPresentDevice(NpuDetector.ComputeAcceleratorClass) switch
        {
            true => "present",
            false => "none found (NPU variants are skipped)",
            null => "could not tell (NPU variants are tried)",
        });
        Row(table, "Model cache", foundry.ModelCacheDir ?? "Foundry Local's default (no Foundry CLI cache found)");
        Row(table, "Foundry data", foundry.AppDataDir ?? "Foundry Local's default");
        Row(table, "Last working variant", remembered.LastWorkingId ?? "none yet");
        Row(table, "Crashed variants", remembered.CrashedIds.Count > 0 ? string.Join(", ", remembered.CrashedIds) : "none");
        Row(table, "Remembered in", memory.FilePath);
        AnsiConsole.Write(table);

        if (!settings.Start)
        {
            AnsiConsole.MarkupLine("[grey]Run[/] loglens doctor --start [grey]to load the model and ask it a test question.[/]");
            return ExitCodes.Clean;
        }

        try
        {
            var host = settings.CreateModelHost();
            await using var session = await ConsoleView.Status(AnsiConsole.Console, "Starting the model", async update =>
            {
                using var status = new StoppingStatus(update, cancellationToken);
                return await host.StartAsync(new AnalyzeRunner.StatusProgress(status.Update), cancellationToken);
            });
            AnsiConsole.MarkupLineInterpolated($"[green]Ready:[/] {session.Description} answered the test question.");
            return ExitCodes.Clean;
        }
        catch (ModelUnavailableException e)
        {
            AnsiConsole.Write(new Panel(new Text(e.Message)).Header(" Model unavailable ").BorderColor(Color.Red));
            return ExitCodes.Failure;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            AnsiConsole.MarkupLine("[yellow]Stopped by Ctrl+C.[/]");
            return ExitCodes.Failure;
        }
    }

    private static void Row(Table table, string label, string value) =>
        table.AddRow(new Text(label, new Style(Color.Grey)), new Text(value));
}
