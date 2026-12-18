# The accuracy test

200 problems with a known cause, to measure how often LogLens's explanation is right.

| File | What it holds |
|---|---|
| `logs/` | One log per problem, written by code that really fails ([`tools/SampleGen/Accuracy`](../../tools/SampleGen/Accuracy)) |
| `key.json` | The true cause of each problem, read from that code and written before any model was asked |
| `phi-4-mini.json` | LogLens's answers with Phi-4-mini, with evidence levels |
| `claude-opus.json` | Claude Opus 5.5's answers to the same texts |
| `grades.json` | Every answer compared with the true cause |

## How an answer is graded

Only the cause is graded, not the title or the fix.

| Grade | When |
|---|---|
| **right** | It names the true cause. Where the log does not show the cause (`causeInLog: false`), it is also right to say so, or to name the failing step without inventing a reason. |
| **partly** | It points to the right place, but leaves out the decisive part or adds a wrong one. |
| **wrong** | It states another cause, or only repeats the error message although the log shows the cause. |

## Running it again

```
dotnet run --project tools/SampleGen -- accuracy tests/accuracy      # writes new problems; existing logs stay
dotnet run --project tools/AccuracyRun -- model tests/accuracy       # asks the local model what it has not answered yet
```

Delete `phi-4-mini.json` to ask everything again. The grades belong to the stored answers, so new answers need new grades.
