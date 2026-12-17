using Spectre.Console;

namespace LogLens.Cli.Commands;

internal static class Consoles
{
    /// <summary>A Spectre console on standard error: errors, and the spinner when standard output carries JSON.</summary>
    public static IAnsiConsole StandardError() =>
        AnsiConsole.Create(new AnsiConsoleSettings { Out = new AnsiConsoleOutput(Console.Error) });
}
