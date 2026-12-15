# LogLens

A local log and stack-trace explainer for .NET developers. Point it at a log file: it groups the errors, explains
each group and suggests a fix. Everything runs on your machine, on Phi Silica (Copilot+ PCs) or Phi-4-mini through
Foundry Local. No log line leaves the PC.

Status: in development. See [docs/PLAN.md](docs/PLAN.md) and [docs/DAY1.md](docs/DAY1.md).

## Layout

| Path | What |
|---|---|
| `src/LogLens.Core` | Log formats, exception parser, grouping (no AI) |
| `src/LogLens.AI` | Model backends (Foundry Local), prompts, explanations |
| `src/LogLens.AI.Windows` | Phi Silica backend (Windows App SDK) |
| `src/LogLens.Cli` | `loglens` command-line tool |
| `tools/SampleGen` | Writes real sample logs through ILogger, Serilog and NLog |
| `tests/LogLens.Tests` | xUnit tests; sample logs in `tests/samples` |

## Requirements

- .NET 10 SDK
- Foundry Local: `winget install Microsoft.FoundryLocal`, then `foundry model download Phi-4-mini-instruct-generic-gpu:5`
