using System.ComponentModel;
using LogLens.Cli.Analysis;
using LogLens.Core.Logs;
using Spectre.Console;
using Spectre.Console.Cli;

namespace LogLens.Cli.Commands;

internal sealed class FormatsSettings : CommandSettings
{
    [CommandArgument(0, "[log]")]
    [Description("A log file: shows how many of its first lines each format recognises, and which one is chosen.")]
    public string? Log { get; set; }

    public override ValidationResult Validate() =>
        Log is not null && !File.Exists(Log) ? ValidationResult.Error($"The log file '{Log}' does not exist.") : ValidationResult.Success();
}

internal sealed class FormatsCommand : Command<FormatsSettings>
{
    public override int Execute(CommandContext context, FormatsSettings settings, CancellationToken cancellationToken)
    {
        var reader = new LogReader();
        var table = new Table().Border(TableBorder.Rounded).BorderColor(Color.Grey).AddColumn("Format");

        if (settings.Log is null)
        {
            foreach (var format in reader.Formats)
            {
                table.AddRow(Markup.Escape(format.Name));
            }

            table.AddRow($"{Markup.Escape(reader.Fallback.Name)} [grey](when no other format matches)[/]");
            AnsiConsole.Write(table);
            return ExitCodes.Clean;
        }

        var sample = ReadShared(settings.Log)
            .Where(line => !string.IsNullOrWhiteSpace(line))
            .Take(LogReader.DetectionSampleSize)
            .ToList();
        var detected = reader.Detect(sample);

        table.AddColumn(new TableColumn($"Event lines in the first {sample.Count}").RightAligned());
        foreach (var format in reader.Formats)
        {
            var chosen = format == detected ? " [green]← detected[/]" : "";
            table.AddRow($"{Markup.Escape(format.Name)}{chosen}", sample.Count(format.IsEventStart).ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        if (detected == reader.Fallback)
        {
            table.AddRow($"{Markup.Escape(reader.Fallback.Name)} [green]← detected[/]", "-");
        }

        AnsiConsole.Write(table);
        return ExitCodes.Clean;
    }

    /// <summary>Reads a log that another process may still be writing.</summary>
    private static IEnumerable<string> ReadShared(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);
        while (reader.ReadLine() is { } line)
        {
            yield return line;
        }
    }
}
