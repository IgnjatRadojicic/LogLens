# LogLens: plan

A local log and stack-trace explainer for .NET developers. Point it at a log file or paste an exception: it groups
the errors, explains each group and suggests a fix. Everything runs on the machine; no log line leaves it.

## Environment (installed 2026-12-15)

| Piece | Version / id | Notes |
|---|---|---|
| .NET SDK | 10.0.401 | already present |
| Foundry Local CLI | 0.14.0 (`winget Microsoft.FoundryLocal`) | daemon: `foundry server start`, OpenAI-compatible API |
| Model in use | `Phi-4-mini-instruct-generic-gpu:5` (3.7 GB, WebGPU) | runs on the RTX 3050, ~10 tok/s, uses ~3.3 of 4 GB VRAM |
| Model not usable | `phi-4-mini-instruct-openvino-gpu:2` (2.2 GB) | Foundry 0.14 bug: OpenVINO plugin fails to load (`OrtEpApi_ReleaseEpContextConfig_SinceV28`). Remove with `foundry cache` if space is needed |

Gotchas:
- Ask for the variant id, not the alias: `phi-4-mini` resolves to the broken OpenVINO build on this PC.
- The server port is not fixed (it was 54164); read it from `foundry server status` or the SDK, never hard-code it.
- Context is **4096 tokens**: never send a raw log. Parse and group first, send one compact group at a time.
- Phi Silica is not available on this PC (no NPU, LTSC). Its backend is written and selected at run time, but only a
  Copilot+ PC can test it.

## Architecture

```
LogLens.Core     log parsing, exception extraction, fingerprinting, grouping   (no AI, fully unit-tested)
LogLens.AI       IChatClient backends + prompts + structured result
                   FoundryLocalBackend  -> Foundry Local, Phi-4-mini (this PC)
                   PhiSilicaBackend     -> Windows AI LanguageModel (Copilot+ PCs, picked when ready)
                   BackendSelector      -> Phi Silica if available, else Foundry Local
LogLens.Cli      `loglens analyze <file>` / `loglens explain` (stdin)
LogLens.App      desktop UI (day 2)
LogLens.Tests    xUnit, sample logs in tests/samples
```

Flow: read log -> extract exceptions (type, message, frames, inner exceptions) -> fingerprint
(type + top in-app frames, numbers and ids stripped) -> group with counts and first/last seen -> for each group,
ask the model for JSON `{ summary, likelyCause, suggestedFix, confidence }` -> cache by fingerprint.

The model only sees one group: the exception type, message, top ~8 frames and up to 5 surrounding log lines.

## Day 1: engine and CLI

1. Solution scaffold (projects above, central package versions).
2. Parser for the common shapes: plain .NET stack traces, ASP.NET Core console logging, Serilog text/JSON,
   inner exceptions and `--- End of stack trace ---` blocks. Sample logs + tests.
3. Fingerprinting and grouping, with tests.
4. `FoundryLocalBackend` through Microsoft.Extensions.AI `IChatClient`: start/find the service, load the variant,
   JSON-shaped prompt, parse and validate the reply (retry once on bad JSON).
5. `PhiSilicaBackend` + `BackendSelector`.
6. CLI: `loglens analyze app.log` prints a ranked table of groups and streams each explanation.

## Day 2 (half day): UI and polish

Budget is 1.5 days in total, so day 2 is a half day.

1. Desktop UI: open/drop a log, list of groups (count, type, last seen), detail pane with the stack trace and the
   streamed explanation, backend badge (Phi Silica NPU / Foundry Local GPU).
2. Explanation cache (fingerprint -> result) so re-opening a log is instant.
3. README with setup, demo log, screenshots.

## Stretch

- Redaction pass before prompting (emails, tokens, connection strings), visible as a toggle.
- "Copy fix" button.

- Watch mode (tail a log file live).
- Explain against the source: if a solution folder is given, include the method body at the failing line.
- Compare backends: same group through Phi Silica and Phi-4-mini, side by side.
