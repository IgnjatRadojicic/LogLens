# 4. What the model sees

[← 3. Running a model on your PC](03-running-models-locally.md) · [Contents](../../README.md#how-loglens-works) · [5. How a model writes →](05-how-a-model-writes.md)

The previous chapter ended with a hard limit: one request to the model may use at most 2,048 tokens, prompt and answer
together. This chapter is about what goes into those tokens. It covers how LogLens describes one problem to the
model, how it makes the description fit, and what it does with the answer that comes back.

It is worth saying plainly up front: **the model never sees your log.** It sees a description of one problem group,
written by LogLens, that is usually a dozen lines long. Everything the model knows about your problem is in that
description, so this is where the quality of an explanation is won or lost.

## Two messages

Every request is a short conversation of two messages:

- The **system message** holds the instructions: who the model is talking to, the exact JSON shape to answer in,
  the rules, and two worked examples. It is the same for every group, and it lives in
  [`explain.md`](../../src/LogLens.AI/Explaining/Prompts/explain.md), an embedded resource, so it can be read and
  changed like any text file.
- The **user message** describes one problem group.

Here is a real user message, for a bug in Plantitask's dashboard:

```text
[1] Problem group: exception
[2] Level: Error
[3] Logged by: Plantitask.Api.Services.TreeProgressBroadcaster, Microsoft.EntityFrameworkCore.Query
[4] Occurrences: 1, at 2026-12-17 10:45:57
Message:
[5] - Error broadcasting tree update to group 2069d36e…
Exception chain:
[6]   System.InvalidOperationException: Transaction is already completed
Your code, nearest the cause first:
[7]   at Plantitask.Infrastructure.Services.DashboardService.GetGroupTreeProgressAsync(Guid groupId) in DashboardService.cs:line 359
[8]   at Plantitask.Api.Services.TreeProgressBroadcaster.BroadcastTreeUpdateAsync(Guid groupId) in TreeProgressBroadcaster.cs:line 38
Logged just before the first one, mentioning 2069d36e…:
[9] - Information Plantitask.Infrastructure.Services.TaskService: User 9b2259f7… creating task in group 2069d36e…
```

Everything in it comes from the grouping in chapter 2. A few details are worth a closer look.

**The numbers in brackets** let the model point at a line instead of quoting it; chapter 6 explains why that matters.
Section titles (`Exception chain:`) get no number, because they state nothing a cause could come from. When the problem
has no exception, details such as `Occurrences:` get none either.

**Only your frames.** The real stack trace for this failure is long, and almost all of it is EF Core and ASP.NET Core.
The model gets the two frames from your code, nearest the cause first. Framework frames only appear, under a
heading that says so, when the exception has no frames from your code at all.

**Ids are shortened** to their first 8 characters (`2069d36e…`). The model only needs to tell ids apart, and a full
GUID, 36 characters of hex and dashes, costs a surprising number of tokens out of a very tight budget.

**The context lines are filtered.** "Logged just before" could be any line written in the moments before the failure,
and on a busy server most of those belong to other requests running at the same time. Feeding them to the model invites
it to connect things that have nothing to do with each other. So LogLens only includes lines that share a value with the
failure (here, the group id `2069d36e…`) and says so in the title. When no line shares a value, the whole section is
left out. The app still shows you those lines; only the model does not get them.

The last line of the example is also its most useful one. A task was being created in the same group at the moment
the dashboard query failed, which is the clue to the real bug.

## Making it fit

The 2,048 tokens are split up front:

| Part | Tokens |
|---|---|
| The answer | at most 500 |
| System message and user message together | at most 1,500 |
| Spare, for the chat template's own tokens | 48 |

The system message is fixed, so the user message gets whatever is left. Most groups fit easily, but a group with long
messages, a deep exception chain and plenty of context does not. Instead of cutting the text off at some arbitrary
character, LogLens builds the description again with tighter limits, step by step, until it fits:

```csharp
// From generous to minimal: the text is built with each in turn until it fits.
private static readonly Limits[] Steps =
[
    new(ContextLines: 5, Messages: 3, Frames: 5, MessageChars: 600),
    new(ContextLines: 3, Messages: 3, Frames: 4, MessageChars: 400),
    new(ContextLines: 2, Messages: 2, Frames: 3, MessageChars: 300),
    new(ContextLines: 0, Messages: 1, Frames: 2, MessageChars: 200),
    new(ContextLines: 0, Messages: 1, Frames: 1, MessageChars: 120),
    new(ContextLines: 0, Messages: 1, Frames: 1, MessageChars: 120, ChainLevels: 2),
];
```

Notice the order in which things are given up: context lines first, then extra messages and frames, and the
exception chain last. That order is a judgment about what an explanation needs most. Only if even the last step is too
long is the text cut, with `(cut to fit)` at the end so the model knows. The unit tests check that none of the sample
groups ever reaches that point.

### Counting tokens without a tokenizer

To know whether a text fits, you need its token count, and the exact count needs the model's own tokenizer. LogLens
builds the prompt before it knows which backend will answer, and Phi Silica and Phi-4-mini are different models with
different tokenizers. So LogLens estimates:

```csharp
public static int EstimateTokens(string text) => (text.Length + 2) / 3;   // a third of the characters, rounded up
```

English prose runs at about four characters per token, so this deliberately overestimates. Log text, with its
namespaces, ids and punctuation, is denser, and three characters per token kept every real group safely inside the
budget. An estimate that is a little pessimistic costs some detail; one that is optimistic costs a ten times slower
answer (chapter 3), so the choice was easy.

## Asking

The request goes out with three options:

```csharp
new ChatOptions
{
    MaxOutputTokens = 500,                      // the answer's share of the budget
    Temperature = 0.1f,                         // as close to "always the most likely token" as practical
    ResponseFormat = ChatResponseFormat.Json,   // ask the runtime for JSON
}
```

A low temperature makes answers repeatable: the same group gives the same explanation, which is what you expect from a
tool. (Chapter 5 explains temperature properly.)

## Reading the answer

The answer is meant to be one JSON object:

```json
{"logShows": "...", "likelyCause": "...", "suggestedFix": "...", "evidenceLine": 6,
 "title": "...", "kind": "crash", "category": "database", "severity": "medium"}
```

In practice, a small model's JSON is not always clean, and Phi Silica has no JSON mode at all. So the reader is
forgiving about form and strict about content:

- It takes the text from the first `{` to the end of that object, so a code fence or a friendly sentence around the
  JSON does no harm.
- Keys are matched ignoring case and punctuation (`likely_cause` works), trailing commas and comments are allowed,
  and a list where a sentence was expected is joined into one.
- An unknown `kind` or `severity` becomes "unknown" rather than an error; any `category` is accepted.
- But an answer with no JSON object, an object cut off in the middle, or an empty `title`, `logShows`, `likelyCause`
  or `suggestedFix` is rejected, with the reason.

A rejected answer gets one second chance. The question is asked again with a note at the end that says what went
wrong:

```text
Your previous answer was cut off at its length limit. Keep every field to one or two sentences and answer with only the JSON object.
Your previous answer could not be read: <the reason> Answer with only the JSON object.
```

You may wonder why the bad answer itself is not sent back with a "please fix this", as you would in a chat. It would
cost up to 500 more tokens, which the budget does not have, and it would put the bad answer right in front of the
model, inviting it to repeat it (chapter 5 shows how strongly a model copies what it sees). If the second answer fails too, the group is shown as failed, with the reason, rather
than with half an explanation.

## Deciding the kind

The model writes `kind` (`crash`, `handled-failure` or `expected`) as part of its answer, but that word is not the final
one. A rate limiter that turns a request away is doing its job, so its kind should be `expected`. After a readable
answer, LogLens asks about the kind separately, with two narrow questions below the logged message and exception chain:

```text
Does this report a deliberate limit or check doing its job? Answer with exactly No or Yes.
Does this report that something broke or went wrong? Answer with exactly No or Yes.
```

Only a clear Yes to the first and a clear No to the second changes the kind to `expected`. Anything else, including a
question that fails, leaves the kind as the model wrote it, and when it already wrote `expected`, nothing is asked. The
questions show the model what was logged and not its own explanation, which it would only be agreeing with. This is
the weakest of the checks: Phi-4-mini answers Yes to both questions about a rate limit, which leaves its kind at
`handled-failure`.

## Remembering

Explaining a group takes seconds, so an explanation is kept. The app stores it in
`%LOCALAPPDATA%\LogLens\explanations.json`, keyed by the group's fingerprint id from chapter 2, together with the model
that wrote it and when. Open the same log tomorrow, or a new log with the same problem, and the explanation is there
at once. The file carries a format version; when the shape of an explanation changes, older entries are simply not
loaded, and those groups are explained again.

In the app, **Explain All** puts every unexplained group in a queue and works through it one group at a time, in list
order. Whatever group you select jumps to the front, so the one you are looking at is never
waiting behind twenty others.

[← 3. Running a model on your PC](03-running-models-locally.md) · [Contents](../../README.md#how-loglens-works) · [5. How a model writes →](05-how-a-model-writes.md)
