# LogLens

A local log and stack-trace explainer for .NET developers. Point it at a log file: LogLens groups the errors and
warnings into problems, explains each one in plain words and suggests a fix. The model runs on your own PC
(Phi-4-mini through Foundry Local, or Phi Silica on Copilot+ PCs), so no log line leaves the machine.

LogLens comes as a desktop app for Windows and as a command-line tool (`loglens`).

Status: **0.1.0, first preview.** Grouping is solid and tested; the model's explanations are useful for clear
failures and still unreliable for subtle bugs (see [Limits](#limits)).

## What it does

1. **Reads the log.** ILogger (simple, JSON, systemd), Serilog (text, console, compact JSON) and NLog, detected on
   their own; anything else goes through a fallback reader. Exception text is parsed into types, messages, inner
   exceptions and frames, and your app's frames are told apart from library frames.
2. **Groups it into problems.** One failure is one row, however many times and by however many loggers it was logged:
   - the same exception logged by ASP.NET Core and by your handler, or by EF Core before your code rethrows it, counts
     once, and the copy with your app's frames is kept;
   - a server that cannot be reached (Redis, a socket refused) is one problem, whichever method called it;
   - messages that differ only in values (ids, paths, IP addresses) are one problem.
3. **Adds facts.** PostgreSQL error codes and constraint names, HTTP status codes from other services, Hangfire job
   names, plus your own hints from `loglens.json`.
4. **Explains each group** with a local model: a title, what happened, the likely cause, a suggested fix, a category
   and a severity. The app caches explanations, so a group is explained once.

## Download

From the [Releases](https://github.com/IgnjatRadojicic/LogLens/releases) page:

| File | What |
|---|---|
| `LogLens-0.1.0-cli-win-x64.zip` | The `loglens` command-line tool. Self-contained: no .NET install needed. Unzip and run `loglens.exe`. |
| `LogLens-0.1.0-app-win-x64.zip` | The desktop app: an unsigned MSIX package, the Windows App Runtime it needs, and `Install.ps1`. |

Both need Windows x64. A GPU is strongly recommended (any DirectX 12 GPU through WebGPU; NPUs are used when present).
The first explanation downloads Phi-4-mini, a few GB, into `%USERPROFILE%\.foundry\cache\models`.

### Installing the app

The package is **not signed** (no certificate), so Windows will not install it by double-click. On Windows 11, open
PowerShell **as administrator** in the unzipped folder and run:

```powershell
powershell -ExecutionPolicy Bypass -File .\Install.ps1
```

The script is not signed either, so the default execution policy refuses a plain `.\Install.ps1`; `-ExecutionPolicy
Bypass` applies to this one call only and leaves your machine's policy unchanged.

It installs the Windows App Runtime and then LogLens with `Add-AppxPackage -AllowUnsigned`. LogLens then appears in
the Start menu. To remove it, uninstall it from Settings > Apps like any other app.

## Using the app

Open a log (File > Open, drag and drop, or paste its text). The **Error Groups** tree on the right lists the problems
by category; select one to see its explanation, the call stack, the exception chain, the lines logged just before it
and the facts LogLens found. **Explain All** explains every group in turn; the selected group always goes first.
**Show in Log** jumps to the group's first line in the raw log.

## Using the CLI

```powershell
loglens analyze app.log                      # group, then explain the first 5 groups
loglens analyze app.log --no-ai              # only group, no model
loglens analyze app.log app-1.log --top 0    # several logs merged, explain every group
loglens analyze app.log --group 3 --json     # one group, as JSON
loglens doctor --start                       # check the model and load it once
loglens formats app.log                      # which format a file is read as
```

Useful options: `--format <name>` to skip detection, `--config <path>` for a `loglens.json`, `--model <variant>` to
pin a model variant, `--cpu` to allow the (much slower) CPU variant. `loglens analyze --help` lists them all.

### loglens.json

Optional; put it next to the log or in the current folder.

```jsonc
{
  "appPrefixes": ["MyShop."],                       // your namespaces (otherwise guessed from the log)
  "libraryPrefixes": ["PayPalCheckoutSdk."],        // more library namespaces
  "sqlStates": { "P0001": "raise_exception: a database function raised an error" },
  "hints": { "MyShop.QuotaExceededException": "Expected when a free user hits the plan limit." },
  "connectionFailures": ["RabbitMQ.Client.Exceptions.ConnectFailureException"]
}
```

## Limits

- **Speed:** on a laptop GPU with 4 GB, about 10 seconds per group, sometimes a minute or more when memory is tight.
- **Explanations:** right and useful when the log names the cause (a server that is down, a constraint violation, a
  status code). For subtle bugs the model can invent a cause, and its `confidence` field is not reliable yet: it says
  "high" on wrong answers too. A rule-based evidence level is the next piece of work.
- **Phi Silica** runs only in the installed app on a Copilot+ PC; it is untested on real hardware so far. Elsewhere the
  app and the CLI use Foundry Local.
- Windows x64 only.

## Building from source

- .NET 10 SDK for the libraries, the CLI and the tests: `dotnet test tests/LogLens.Tests`.
- The app needs Visual Studio 2026 with the WinUI application development workload.

| Path | What |
|---|---|
| `src/LogLens.Core` | Log formats, exception parser, grouping (no AI) |
| `src/LogLens.AI` | Foundry Local backend, prompts, explanations, cache |
| `src/LogLens.AI.Windows` | Phi Silica backend (Windows App SDK) |
| `src/LogLens.Cli` | The `loglens` command-line tool |
| `src/LogLens.App` | The WinUI 3 desktop app (packaged, unsigned MSIX) |
| `tools/SampleGen` | Writes real sample logs through ILogger, Serilog and NLog |
| `tools/release/Install.ps1` | Installer script shipped with the app package |
| `tests/LogLens.Tests` | xUnit tests; sample logs in `tests/samples` |

Plans and design notes: [docs/PLAN.md](docs/PLAN.md), [docs/DAY1.md](docs/DAY1.md).

## License

MIT, see [LICENSE](LICENSE). Third-party material: [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
