# Installing and using LogLens

This page has the practical details: what to download, how to install it, and the commands and settings you will
use day to day. If you want to know how LogLens works inside, start with
[How LogLens works](how-it-works/01-reading-logs.md) instead.

## Download

From the [Releases](https://github.com/IgnjatRadojicic/LogLens/releases) page:

| File | What |
|---|---|
| `LogLens-0.1.0-cli-win-x64.zip` | The `loglens` command-line tool. Self-contained: no .NET install needed. Unzip and run `loglens.exe`. |
| `LogLens-0.1.0-app-win-x64.zip` | The desktop app: an unsigned MSIX package, the Windows App Runtime it needs, and `Install.ps1`. |

Both need Windows x64. A GPU is strongly recommended (any DirectX 12 GPU, through WebGPU); an NPU is used when
present. The first explanation downloads Phi-4-mini, a few GB, into `%USERPROFILE%\.foundry\cache\models`.

## Installing the app

The package is **not signed** (there is no certificate behind it), so Windows will not install it by double-click.
On Windows 11, open PowerShell **as administrator** in the unzipped folder and run:

```powershell
powershell -ExecutionPolicy Bypass -File .\Install.ps1
```

The script is not signed either, so the default execution policy refuses a plain `.\Install.ps1`.
`-ExecutionPolicy Bypass` applies to this one call only and leaves your machine's policy as it was.

The script installs the Windows App Runtime and then LogLens with `Add-AppxPackage -AllowUnsigned`. LogLens then
appears in the Start menu. To remove it, uninstall it from Settings > Apps like any other app.

## Using the app

Open a log (File > Open, drag and drop, or paste its text). The **Error Groups** tree on the right lists the
problems by category. Select one to see its explanation, the evidence behind it, the call stack, the exception chain,
the lines logged just before it and the facts LogLens found.

- **Explain All** explains every group in turn; the group you select always goes first.
- **Show in Log** jumps to the group's first line in the raw log.
- **Evidence** under the cause says whether the log itself states that cause. When it does not, the cause is shown as
  a *possible* cause.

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

## loglens.json

Optional. Put it next to the log or in the current folder.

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

- **Speed.** On a laptop GPU with 4 GB, a group takes about 10 to 60 seconds; longer when memory is tight.
- **Explanations.** Right and useful when the log names the cause (a server that is down, a constraint violation, a
  status code). For subtle bugs the model can still guess. LogLens marks those answers: the cause is shown as a
  possible cause, and its evidence level says the log does not state it.
- **Double-check** (`--double-check`, and the button in the app) is experimental. It needs the model to vary its
  answers, and Foundry Local currently answers the same way every time, so it is not reliable yet. See
  [Checking the answer](how-it-works/06-checking-the-answer.md).
- **Phi Silica** runs only in the installed app on a Copilot+ PC, and is untested on real hardware so far. Elsewhere
  the app and the CLI use Foundry Local.
- Windows x64 only.

## Building from source

- .NET 10 SDK for the libraries, the CLI and the tests: `dotnet test tests/LogLens.Tests`.
- The app needs Visual Studio 2026 with the WinUI application development workload.

| Path | What |
|---|---|
| `src/LogLens.Core` | Log formats, exception parser, grouping (no AI) |
| `src/LogLens.AI` | Foundry Local backend, prompts, explanations, evidence check, cache |
| `src/LogLens.AI.Windows` | Phi Silica backend (Windows App SDK) |
| `src/LogLens.Cli` | The `loglens` command-line tool |
| `src/LogLens.App` | The WinUI 3 desktop app (packaged, unsigned MSIX) |
| `tools/SampleGen` | Writes real sample logs through ILogger, Serilog and NLog |
| `tools/release/Install.ps1` | Installer script shipped with the app package |
| `tests/LogLens.Tests` | xUnit tests; sample logs in `tests/samples` |
