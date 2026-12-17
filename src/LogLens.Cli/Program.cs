using System.Text;
using LogLens.Cli.Analysis;
using LogLens.Cli.Commands;
using Spectre.Console;
using Spectre.Console.Cli;

Console.OutputEncoding = Encoding.UTF8;

// The first Ctrl+C stops the run cleanly: what is done is printed and the model is stopped, so its memory is freed.
// A second Ctrl+C ends the process at once.
using var stop = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    if (!stop.IsCancellationRequested)
    {
        e.Cancel = true;
        stop.Cancel();
    }
};

var app = new CommandApp<AnalyzeCommand>();
app.Configure(config =>
{
    config.SetApplicationName("loglens");
    config.AddCommand<AnalyzeCommand>("analyze")
        .WithDescription("Find the problems in .NET logs and explain them with a local model.")
        .WithExample("analyze", "app.log")
        .WithExample("analyze", "app.log", "app-1.log", "--top", "10")
        .WithExample("analyze", "app.log", "--no-ai")
        .WithExample("analyze", "app.log", "--group", "3", "--json");
    config.AddCommand<DoctorCommand>("doctor")
        .WithDescription("Check Foundry Local and the model; --start also loads it.");
    config.AddCommand<FormatsCommand>("formats")
        .WithDescription("List the log formats LogLens reads, or show which one a file is detected as.");

    // Bad arguments: one red line and exit code 2, like every other failure, instead of a stack trace.
    config.SetExceptionHandler((exception, _) =>
    {
        Consoles.StandardError().MarkupLineInterpolated($"[red]Error:[/] {exception.Message}");
        return ExitCodes.Failure;
    });
});

return await app.RunAsync(args, stop.Token);
