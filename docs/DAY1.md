# LogLens: Day 1 staged plan

Goal for the end of the day: `loglens analyze app.log` reads a real log in any of the six supported formats, prints
the error groups and an AI explanation for each one, running on Phi-4-mini through Foundry Local. Engine is tested;
Phi Silica backend compiles.

Rule for every stage: it ends with `dotnet build` and `dotnet test` green and a commit.

| Stage | What | Time | Elapsed |
|---|---|---|---|
| 0 | Scaffold + sample generator | 0:45 | 0:45 |
| 1 | Shared exception parser | 0:45 | 1:30 |
| 2 | Six log formats + auto-detect + fallback | 2:30 | 4:00 |
| 3 | Grouping + stack handlers + `loglens.json` | 1:15 | 5:15 |
| 4 | AI layer on Foundry Local | 1:45 | 7:00 |
| 5 | CLI | 0:45 | 7:45 |
| 6 | Phi Silica backend + selector (minimal) | 0:30 | 8:15 |
| 7 | Real logs incl. Plantitask, prompt tuning | 0:45 | 9:00 |

**Checkpoint at 4:00:** if Stage 2 is not done, NLog and systemd move to Day 2 morning and we continue.

**Cut order if behind:** systemd format, then NLog, then the `explain` command, then Phi Silica down to the
interface only. The six formats rank above everything except the AI layer and the CLI.

---

## Stage 0: scaffold + sample generator (0:45)

- Git repo, `LogLens.Core`, `LogLens.AI`, `LogLens.AI.Windows`, `LogLens.Cli`, `LogLens.Tests`, shared build
  settings, central package versions.
- `tools/SampleGen`: a small console app that logs through the **real** libraries (ILogger console default / JSON /
  systemd, Serilog text / compact JSON, NLog) and throws real exceptions: NullReference, nested, async,
  AggregateException, a `PostgresException`, Hangfire-style retries. Its output becomes the test samples.
- Why: hand-written samples are always slightly wrong. Generated ones are exact and can be regenerated.

**Done when:** solution builds, `SampleGen` writes 6 sample files to `tests/samples/`.

## Stage 1: shared exception parser (0:45)

The core that every format uses. Input: the text of one exception (identical in every logger, because they all
call `Exception.ToString()`). Output:
```
ExceptionInfo   Type, Message, Frames, Inner, InnerList (AggregateException)
FrameInfo       Method, File?, Line?, IsInApp
```
- `--->` inner exceptions, `--- End of ... stack trace ---` lines, async frames (`<Method>d__5.MoveNext()` becomes
  `Method`), `AggregateException` lists.
- Tests on raw exception text, independent of any logger.

**Done when:** every exception from `SampleGen` round-trips correctly.

## Stage 2: six formats + detection + fallback (2:30)

Each format is a small reader: it parses the header (time, level, category, message) and hands the exception text
to Stage 1.

| Order | Format | Time |
|---|---|---|
| 1 | ILogger console, simple (Plantitask) | 0:30 |
| 2 | ILogger console, JSON | 0:20 |
| 3 | Serilog text (default template) | 0:25 |
| 4 | Serilog compact JSON | 0:15 (reuses JSON plumbing) |
| 5 | NLog default layout | 0:20 |
| 6 | ILogger console, systemd | 0:15 |
| | Auto-detection | 0:15 |
| | Fallback | 0:10 |

- **Auto-detection:** each reader scores the first 50 lines, the best wins; `--format` overrides it.
- **Fallback:** if nothing matches (custom Serilog/NLog layout), scan for exception blocks directly. Exceptions are
  still found, just without time and level.
- Common output: `LogEvent` (Timestamp?, Level?, Category?, Message, Exception?, LineNumber, ContextBefore).

**Done when:** all 6 samples are detected correctly and produce the expected events; a custom-layout file still
yields its exceptions.

## Stage 3: grouping + stack handlers + config (1:15)

- Normalizer: GUIDs, numbers, quoted strings, emails, URLs become placeholders.
- Fingerprint: exception type + innermost type + top 3 in-app method names. No line numbers.
- Grouping: count, first/last seen, representative, up to 3 distinct messages, sorted by count.
- `loglens.json` (data): library prefixes, Postgres SqlState meanings, hints per exception type.
- C# handlers (logic):
  - `EfNpgsqlHandler`: unwraps `DbUpdateException` to the `PostgresException`, adds SqlState + meaning, extracts
    the constraint name.
  - `HangfireHandler`: merges retries of the same job into one group, counts attempts.

**Done when:** 1,000 errors of 3 kinds give 3 groups; Hangfire retries merge; a Postgres error carries its SqlState.

## Stage 4: AI layer on Foundry Local (1:45)

- `Explanation`: `Title, Category, Severity, Explanation, LikelyCause, SuggestedFix, Confidence`.
- `PromptBuilder`: ~1,500-token budget per group, now including the handler and config hints.
- `Prompts/explain.md`: role, rules ("use only the facts given; say so if unsure"), JSON schema, 2 worked examples.
- `ExplanationService` on `IChatClient`: parse and validate JSON, retry once, low-confidence fallback.
- `FoundryLocalBackend`: SDK start + load by variant id (`Phi-4-mini-instruct-generic-gpu:5`, overridable by
  `LOGLENS_MODEL`); fallback to `foundry server status` for the endpoint.

**Done when:** a group from a real sample comes back as a valid `Explanation` in under ~15 s.

## Stage 5: CLI (0:45)

```
loglens analyze <file> [--top 10] [--no-ai] [--json] [--format <name>] [--model <id>]
loglens explain   (stdin)
```
- Shows the detected format, then the group table, then each explanation as a panel.

**Done when:** `analyze` works on all 6 samples; `--no-ai` works with Foundry stopped.

## Stage 6: Phi Silica backend + selector (0:30, minimal)

- `LogLens.AI.Windows` with `PhiSilicaBackend`, `BackendSelector` (Phi Silica first, then Foundry Local).
- Compile-only on this PC; one test that the selector falls back.

**Done when:** everything builds and the selector's fallback is tested with fake engines.

**Done (2026-12-17):**
- `LogLens.AI/Backends`: `IExplanationBackend` (an engine before it starts: `CanRun`, `StartAsync`),
  `IBackendSession` (a started engine), `BackendSelector`, `FoundryExplanationBackend`.
- `LogLens.AI.Windows`: `PhiSilicaBackend`, `PhiSilicaChatClient` (Windows' `LanguageModel` as an `IChatClient`),
  `PhiSilicaExplanationBackend`.
- An engine is skipped when it cannot run, when its check throws, or when it fails to start; cancelling never tries
  the next one. 7 tests in `BackendSelectorTests`.
- Phi Silica needs package identity, so it lives only in the WinUI App (unsigned MSIX). The CLI stays on Foundry
  Local. Generating text through Phi Silica is untested: that needs a Copilot+ PC.

## Stage 7: real logs and tuning (0:45)

- Run `analyze` on a real Plantitask log (`dotnet run > plantitask.log` while clicking through the app) and on the
  samples.
- Check explanations by hand, tune `explain.md`, record valid-JSON rate and seconds per group.
- README, commit, tag `day1`.

**Done (2026-12-17/18):**
- Real log: the Plantitask API run locally (Postgres, Redis in WSL) with a curl script sent at it, Redis stopped
  midway. Phi-4-mini on Foundry Local: 13 groups, 13/13 valid JSON, 382 s with the model load, median ~10 s a group
  (42-94 s for four groups while RAM was nearly full).
- Grouping fixes from that log (13 -> 5 groups): the parser stops at a second copy of the exception (EF Core logs it
  twice), a failure logged by a library and then by the app is one group, message keys turn value-like words into
  `{*}`, and a server that cannot be reached is keyed by its innermost message (host and port), with every calling
  method kept in `ErrorGroup.Places`.
- Answers: right on the Redis outage, wrong on the "transaction is already completed" bug (it said conflict or
  isolation level), generic on message-only warnings, and `confidence: high` on the wrong answers. Self-rated
  confidence is replaced by a checked evidence level, see `docs/evidence-check.md`.
- No `day1` tag: the first release is `v0.1.0` (CLI zip and the App's MSIX).

---

## Risks and fallbacks

| Risk | Fallback |
|---|---|
| Foundry Local SDK does not match CLI 0.14 | Read the endpoint from `foundry server status`, connect directly |
| WebGPU model slow or unstable | One request at a time; CPU variant as backup |
| Broken JSON from the model | Shorter schema, stricter examples, retry, temperature 0.2 |
| Stage 2 overruns | Cut systemd, then NLog |
| Phi Silica needs a Limited Access Feature unlock | Keep it compile-only, explain it in the README |

## Not on Day 1

Desktop UI, explanation cache, redaction, cross-group root cause, `known-issues.md`: Day 2 or stretch.
