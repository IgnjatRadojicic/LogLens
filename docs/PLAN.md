# LogLens: plan

A local log and stack-trace explainer for .NET developers. Point it at a log file or paste an exception: it groups
the errors, explains each group and suggests a fix. Everything runs on the machine; no log line leaves it.

## Environment (installed 2026-12-15)

| Piece | Version / id | Notes |
|---|---|---|
| .NET SDK | 10.0.401 | already present |
| Foundry Local SDK | `Microsoft.AI.Foundry.Local` 2.5.0 (NuGet) | starts its own host (`foundry-local-host.exe`) and an OpenAI-compatible web service on 127.0.0.1; LogLens talks to it through Microsoft's OpenAI `IChatClient` |
| Foundry Local CLI | 0.14.0 (`winget Microsoft.FoundryLocal`) | optional: LogLens reuses its model cache when it exists |
| Model in use | `Phi-4-mini-instruct-generic-gpu:5` (3.7 GB, WebGPU) | runs on the RTX 3050: ~20-23 tok/s on its own, 6-16 tok/s overall in the first live run with other apps open; ~3.5-3.7 of 4 GB VRAM, plus 4-6 GB of RAM in the host |
| Model not usable | `phi-4-mini-instruct-openvino-gpu:2` (2.2 GB) | Foundry 0.14 bug: OpenVINO plugin fails to load (`OrtEpApi_ReleaseEpContextConfig_SinceV28`). Remove with `foundry cache` if space is needed |

Gotchas:
- LogLens chooses the variant itself (`VariantChooser`): NPU variants are skipped without an NPU, the variant that
  worked last time goes first, and one that crashed the host goes last. `LOGLENS_MODEL=<variant id>` forces one.
- The web service's port is picked at start (`127.0.0.1:0`); the SDK reports it. Never hard-code a port.
- **2,048 tokens per request**, prompt and answer limit together: the web service reserves GPU memory for prompt +
  max tokens, and past 2,048 Phi-4-mini spills out of the 4 GB GPU and runs about 10x slower (it does not fail).
  Never send a raw log: one compact group at a time, prompt at most 1,500 estimated tokens, answer at most 500.
- Never use the SDK's in-process `ChatSession` here: it reserves memory for the model's whole 131,072-token
  context (~16 GB) and froze the machine (microsoft/Foundry-Local#1207).
- Phi Silica needs package identity: in a plain exe Windows answers `CapabilityMissing`. So only the WinUI App
  (unsigned MSIX) uses it, and the CLI uses Foundry Local only. On this PC (no NPU) the App gets
  `NotSupportedOnCurrentSystem` and falls back to Foundry Local; only a Copilot+ PC can test Phi Silica itself.

## Architecture

```
LogLens.Core     log parsing, exception extraction, fingerprinting, grouping   (no AI, fully unit-tested)
LogLens.AI       IChatClient backends + prompts + structured result
                   FoundryLocalBackend  -> Foundry Local, Phi-4-mini (this PC)
                   Backends/            -> IExplanationBackend, IBackendSession, BackendSelector (first engine that
                                           can run; skips with a reason, never on cancel)
LogLens.AI.Windows PhiSilicaBackend     -> Windows AI LanguageModel (Copilot+ PCs, packaged app only)
LogLens.Cli      `loglens analyze <file>` / `loglens analyze -` (stdin); Foundry Local only
LogLens.App      desktop UI (day 2)
LogLens.Tests    xUnit, sample logs in tests/samples
```

Flow: read log -> extract exceptions (type, message, frames, inner exceptions) -> fingerprint
(type + top in-app frames, numbers and ids stripped) -> group with counts and first/last seen -> for each group,
ask the model for JSON `{ title, kind, category, severity, whatHappened, likelyCause, suggestedFix, confidence }`
-> cache by fingerprint.

The model only sees one group: the exception chain, up to 5 of the app's own frames, the facts and hints LogLens
worked out, and up to 5 lines logged just before that share a value with the failure (an order id, a GUID, an
email). Long ids are shortened.

## Day 1: engine and CLI

1. Solution scaffold (projects above, central package versions).
2. Parser for the common shapes: plain .NET stack traces, ASP.NET Core console logging, Serilog text/JSON,
   inner exceptions and `--- End of stack trace ---` blocks. Sample logs + tests.
3. Fingerprinting and grouping, with tests.
4. `FoundryLocalBackend` through Microsoft.Extensions.AI `IChatClient`: start Foundry's host through the SDK, choose
   and load the variant, JSON-shaped prompt, parse and validate the reply (retry once on bad JSON).
5. `PhiSilicaBackend` + `BackendSelector` (done; the selector is for the App, the CLI stays on Foundry Local).
6. CLI: `loglens analyze app.log` prints a ranked table of groups and streams each explanation.
7. Real logs and tuning (done 2026-12-18 on a Plantitask log; results and fixes in `DAY1.md`, Stage 7). Next: the
   evidence check (`evidence-check.md`) and better answers on subtle bugs.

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
