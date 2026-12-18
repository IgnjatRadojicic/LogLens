<h1 align="center">LogLens</h1>

<p align="center">
<strong>A Windows app that points .NET developers to the right problem in their logs, and explains it with an AI model
that runs on their own PC.</strong>
</p>

<p align="center">
<img width="256" height="256" alt="LogLens icon" src="assets/AppIcon.appiconset/mac_256.png" />
</p>

<p align="center">
  <img src="https://img.shields.io/badge/.NET-10.0-512BD4?logo=dotnet" alt=".NET 10" />
  <img src="https://img.shields.io/badge/WinUI-3-0078D4" alt="WinUI 3" />
  <img src="https://img.shields.io/badge/Windows%20App%20SDK-2.7-0078D4" alt="Windows App SDK" />
  <img src="https://img.shields.io/badge/Foundry%20Local-Phi--4--mini-0078D4" alt="Foundry Local, Phi-4-mini" />
  <img src="https://img.shields.io/badge/Phi%20Silica-Copilot%2B%20PC-0078D4" alt="Phi Silica" />
  <a href="https://github.com/IgnjatRadojicic/LogLens/releases"><img src="https://img.shields.io/github/v/release/IgnjatRadojicic/LogLens?include_prereleases" alt="Release" /></a>
  <img src="https://img.shields.io/badge/license-MIT-green" alt="MIT license" />
</p>

A log file from a busy day can hold thousands of lines: the same exception written by three loggers, warnings that
repeat every few seconds, and somewhere in between the one failure that actually matters. LogLens reads the log,
sorts all of it into a short list of problems, tells you which method of *your* code each one comes from, and
explains each problem in plain words with a suggested fix.

## Why use it

- **From thousands of lines to a handful of problems.** Repeats, copies and look-alike messages collapse into one
  entry each, ranked so the serious ones come first.
- **Straight to your code.** Every problem names the method, file and line in your app where it happened, not the
  framework code around it.
- **Explained in plain words.** A local model writes what happened, the likely cause and a concrete fix.
- **Honest about what it knows.** LogLens checks every explanation against the log. When the log itself states the
  cause, you see that; when the model is only guessing, the cause is shown as a possible cause.
- **Private by design.** The model runs on your machine. No log line, connection string or customer id leaves it.
- **Saves tokens and money.** Pasting whole logs into a cloud AI chat burns through tokens and context. LogLens does
  the sorting without any AI at all, and the explaining with a free local model. When you still want a bigger model's
  opinion, you bring it one focused problem instead of the whole log.
- **Works with the logs you already have.** Microsoft.Extensions.Logging (ILogger), Serilog and NLog are recognized
  on their own; there is nothing to configure first.
- **Two ways to use it.** A desktop app in the style of Visual Studio, and a `loglens` command for the terminal.

## Built with

| Part | Technology |
|---|---|
| Desktop app | WinUI 3 on the Windows App SDK, CommunityToolkit.Mvvm, packaged as MSIX |
| Command line | .NET 10, Spectre.Console |
| Local AI | Foundry Local running Phi-4-mini on the GPU (WebGPU) or NPU; Phi Silica on Copilot+ PCs |
| AI plumbing | Microsoft.Extensions.AI, one interface for every model backend |
| Log reading and grouping | Plain C#, no AI: deterministic, the same log always gives the same groups |
| Tests | xUnit, with sample logs written by real ILogger, Serilog and NLog setups |

## Get it

Download the app or the command-line tool from the
[Releases](https://github.com/IgnjatRadojicic/LogLens/releases) page. Installation, commands and settings are on
[Installing and using LogLens](docs/install-and-use.md).

Status: **0.2.0, preview.** Grouping is solid and tested. The explanations are a starting point: about
half name the right cause, see below.

## How accurate is it?

Tested on 200 synthetic .NET problems with a known cause, using Phi-4-mini on a laptop GPU with 4 GB:

| Phi-4-mini's cause | Share |
|---|---|
| Right | 48% (±7) |
| Partly right: the right place, but not the decisive detail | 35% |
| Wrong | 17% |

Causes marked **High** were right 61% of the time and wrong 7% of the time. Treat an explanation as a starting point, not
as a verdict.

Claude wrote the problems and graded the answers; no person has checked the grades yet. The method, the data and the
limits are in [Results](docs/how-it-works/07-results.md).

## How LogLens works

A walk through the whole flow, one step per page, from the raw log file to a checked explanation:

1. [Reading the log](docs/how-it-works/01-reading-logs.md): recognizing the format and taking exceptions apart
2. [Grouping problems](docs/how-it-works/02-grouping.md): from thousands of lines to a handful of problems, without AI
3. [Running a model on your PC](docs/how-it-works/03-running-models-locally.md): Foundry Local, Phi Silica and tokens
4. [What the model sees](docs/how-it-works/04-what-the-model-sees.md): building the prompt and reading the answer
5. [How a model writes](docs/how-it-works/05-how-a-model-writes.md): tokens, probabilities and why prompts are not rules
6. [Checking the answer](docs/how-it-works/06-checking-the-answer.md): how High, Medium and Low are decided
7. [Results](docs/how-it-works/07-results.md): how accurate the explanations are, how that was measured, and what does not work well

## License

MIT, see [LICENSE](LICENSE). Third-party material: [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
