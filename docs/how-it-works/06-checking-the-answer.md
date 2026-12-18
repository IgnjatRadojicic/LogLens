# 6. Checking the answer

[← 5. How a model writes](05-how-a-model-writes.md) · [Contents](../../README.md#how-loglens-works) · [7. Results →](07-results.md)

The log is read, grouped and described to a model, and the model writes an answer. *How much should you believe that
answer?* LogLens puts an evidence level on every explanation: High, Medium or Low. This chapter describes how that level
is decided.

Two things it is not based on:

- **The model's own opinion.** The answer format has no field for confidence. A self-rating would be more predicted text,
  pulled by the same forces as the rest of the answer ([chapter 5](05-how-a-model-writes.md)).
- **Rules about libraries.** Nothing in the check knows Npgsql, Redis or Hangfire, so it works the same for a library it
  has never seen.

The model only provides *material*: a line number, a yes, a no. Plain C# decides the level, by fixed rules.

## Three levels

| Level | Meaning | How it is reached |
|---|---|---|
| **High** | The log states the cause. | The line the model points at states every sentence of it, and none is worded as a guess. |
| **Medium** | The log shows the problem, but not that this is its cause. | The model points at a line that was logged, but the check for High does not pass. |
| **Low** | Nothing in the log backs the cause. | The model points at no line, or at one that cannot back anything. |

Notice what the levels do *not* say. Low is not "the model is wrong"; it means the cause is unsupported. And High is
not "this is the whole story". When a log only says *what* broke, such as `Index was outside the bounds of the array`,
a cause that repeats it is High, because the log does state it. It is true, but it does not tell you why the index was
wrong. The app shows a High cause as the **Likely cause**, and the others as a **Possible cause**, with the reason.

## Step 1: point at a line, and let C# copy it

The first piece of material is the line the cause comes from. The model does not quote it, because a small model can
change a quote or join two lines into one. Copying is a job for code.

So the lines of the input carry a number, and the model only has to give that number:

```text
[1] Problem group: exception
[2] Level: Error (highest seen)
[3] Logged by: Microsoft.AspNetCore.Diagnostics.ExceptionHandlerMiddleware
[4] Occurrences: 5, first 2026-12-17 10:42:38, last 2026-12-17 10:43:10
Message:
[5] - An unhandled exception has occurred while executing the request.
Exception chain:
[6]   StackExchange.Redis.RedisConnectionException: The message timed out in the backlog attempting to send because no connection became available (5000ms) ...
[7]   -> StackExchange.Redis.RedisConnectionException: It was not possible to connect to the redis server(s) localhost:6379/Interactive. ConnectTimeout
```

The answer contains `"evidenceLine": 6`, or 0 when no line states the cause, and C# looks the line up:

```csharp
// The text of input line [number], without its label; null when there is no such line.
public static string? LabelledLine(string text, int number)
{
    var label = $"[{number}] ";
    return text.Split('\n').FirstOrDefault(l => l.StartsWith(label, StringComparison.Ordinal))?[label.Length..].TrimEnd();
}
```

Not every line gets a number:

- **Section titles never do.** A title such as `Exception chain:` (not indented, not a `- ` list item, ending with a
  colon) states nothing a cause could come from.
- **Details about the group only do when there is an exception.** Lines such as `Occurrences: 1` start at the edge, while
  everything that was logged is indented or a list item, so C# can tell them apart without knowing any library. A
  detail can never back a cause, so with an exception, picking one means the model found no line for its cause. Without
  an exception, Phi-4-mini picks them out of habit, even when the message states the cause, so there they get no number.

The outcome of step 1, simplified:

```csharp
if (explanation.EvidenceLine <= 0)     return Low("the model found no line for it");
if (line is null)                      return Low("the model pointed at a line that does not exist");
if (!ProblemPrompt.IsContent(line))    return Low("the model pointed at a detail about the group");
if (ProblemPrompt.IsFrame(line))       return Medium("the log shows where it failed, but not this cause");
```

## Step 2: does that line state the cause?

Now we have a real line and the model's cause. Whether the one states the other is a question of meaning, which plain
C# cannot settle (comparing words fails on a paraphrase). So we ask the model, but a much narrower question than
"explain this log":

```text
Line: StackExchange.Redis.RedisConnectionException: The message timed out in the backlog attempting to send because no connection became available (5000ms) ...
Claim: The Redis service failed to connect to the Redis server due to a timeout or unavailable server.
Does the line state this cause? Answer with exactly No or Yes.
```

Two rules stand around that question:

- **One question per sentence.** A cause often starts with a fact and ends with a guess, and asked about the whole, the
  model says Yes because of the first half. So every sentence needs its own Yes.
- **A guess is never High.** A cause with "likely", "might" or "possibly" in it is a guess in the model's own words, so
  it gets Medium without asking.

`AskAsync` reads the answer in one of two ways. When the backend sends logprobs ([chapter 5](05-how-a-model-writes.md#reading-the-probabilities-logprobs)),
it computes how big a share of the yes-plus-no probability went to yes, and only a share of 0.8 or more counts as a
clear Yes (0.2 or less is a clear No; anything in between is neither). Without logprobs it reads the first word of
the answer. Each question is asked at temperature 0 with a limit of 2 output tokens, and takes about 0.4 seconds on a
laptop GPU. When a question fails, the level is Medium, with "the check could not run" as the reason.

## What the levels look like on a real log

On the five Plantitask groups, the current version gives:

| Group | Evidence | Why |
|---|---|---|
| Redis server unreachable | **High** | The exception line states the cause. |
| Rate limit on the auth endpoints | **High** | The message states it: too many requests. |
| EF Core query filter warning | Medium | The model words its cause as a guess ("might not be available"). |
| HTTPS port not found | Medium | A good guess ("might be missing"), but the log does not say it. |
| `Transaction is already completed` | **Low** | The model pointed at `Occurrences:`, so it found no line for its cause. |

For the last one, the model's cause only repeats the error, and Low tells you not to rely on it.

How often an answer with each level is right is measured in [chapter 7](07-results.md#the-accuracy-test).

[← 5. How a model writes](05-how-a-model-writes.md) · [Contents](../../README.md#how-loglens-works) · [7. Results →](07-results.md)
