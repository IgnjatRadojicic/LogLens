# 6. Checking the answer

[← 5. How a model writes](05-how-a-model-writes.md) · [Contents](../../README.md#how-loglens-works)

By now you have seen every step that leads to an explanation: the log is read, grouped, described to a model, and the
model writes an answer. The final question is the hardest one. *How much should you believe that answer?* This chapter
covers how LogLens answers that question, and, just as importantly, the attempts that did not work. I kept them in,
because they taught me more than the parts that did.

## The first attempt: ask the model

The first version simply asked. The answer format had one more field:

```text
"confidence": "high", "medium" or "low"
```

While this is all well and good on paper, it failed on the very first real log. On a Plantitask log, Phi-4-mini was
handed `Transaction is already completed` and answered with an invented cause (a "transaction conflict") and
`"confidence": "high"`. On a Redis outage, where the log plainly said the server could not be reached, it *also*
said high. A field that says "high" on both a right and a wrong answer carries no information at all.

[Chapter 5](05-how-a-model-writes.md) explains why. The model's self-rating is just more predicted text. It is pulled
by the same forces as the rest of the answer, and here the strongest pull was the worked example in the prompt, which
ended with `"confidence": "high"`.

## The second attempt: rules for each library

The next idea was to decide the level in C#, from the log alone. If the group carries a PostgreSQL error code, the
cause is in the log; if the exception is a known "server unreachable" type, the cause is in the log; and so on.

It works for the cases you thought of. The trouble is the cases you did not. Every rule is a statement about one
library (Npgsql, StackExchange.Redis, Hangfire), and a log from an app that uses RabbitMQ, or MySQL, or a library
written last month, would fall through every one of them. The quality of the check would depend on whether *we*
happened to know the library. So this idea was dropped before it was written.

What we wanted instead was a check that does not need to know anything about any library, but that does not take the
model's word for anything either. The model may provide *material*: a pointer, a yes, a no. Plain C# decides the
level, by fixed rules.

## Three levels

| Level | Meaning | How it is reached |
|---|---|---|
| **High** | The log states the cause. | Only by proof: the check below must pass. |
| **Medium** | Not shown that the log states the cause. | The default whenever High is not proven. |
| **Low** | Evidence *against* the cause. | Only from the double-check, described later. |

Notice the asymmetry. Medium is not "the model is probably wrong"; it means "nothing showed that the log backs this".
Many good explanations end up Medium, simply because the log does not say *why*. That is why the app shows a Medium
cause under the heading **Possible cause (not shown in the log)**, and a High one as the **Likely cause**.

## Step 1: point at a line, and let C# copy it

The first piece of material is the line the cause comes from. The obvious design is to ask the model to quote it, and
that was the first thing we tried. In a probe on five real groups, three quotes were exact copies and two were
*stitched*: half of one line glued to half of another, which looks like a quote but appears nowhere in the log. A
copy job is a job for code, not for a model.

So every line of the input now carries a number, and the model only has to give that number:

```text
[1] Problem group: exception
[2] Occurrences: 5
Exception chain:
[3]   System.InvalidOperationException: An unhandled exception has occurred while executing the request.
[4]   -> StackExchange.Redis.RedisConnectionException: The message timed out in the backlog attempting to send because no connection became available (5000ms) ...
```

The answer ends with `"evidenceLine": 4`, or 0 when no line states the cause, and C# looks the line up:

```csharp
// The text of input line [number], without its label; null when there is no such line.
public static string? LabelledLine(string text, int number)
{
    var label = $"[{number}] ";
    return text.Split('\n').FirstOrDefault(l => l.StartsWith(label, StringComparison.Ordinal))?[label.Length..].Trim();
}
```

There is one detail here that came straight out of testing. The first version numbered *every* line, section titles
included. In a live run, Phi-4-mini answered `7` for three of five groups, and two of those 7s were section titles
like `Exception chain:`, which state nothing. The worked example in the prompt happened to answer 7. The model was
copying the example's number, not reading the log. Two changes fixed it: titles (a line that is not indented, not a
`- ` list item, and ends with a colon) get no number, and the example points at a different line. In the next run
every pick was a real content line.

The outcome of step 1:

```csharp
if (explanation.EvidenceLine <= 0)
    return explanation with { Evidence = new Evidence(EvidenceLevel.Medium, "the log does not state the cause") };

if (ProblemPrompt.LabelledLine(input, explanation.EvidenceLine) is not { Length: > 0 } quote)
    return explanation with { Evidence = new Evidence(EvidenceLevel.Medium, $"the model pointed at line {explanation.EvidenceLine}, which does not exist") };
```

## Step 2: does that line state the cause? Ask both ways

Now we have a real line and the model's cause. Whether the one states the other is a question of meaning, which plain
C# cannot settle (comparing words fails on a paraphrase). So we ask the model, but a much narrower question than
"explain this log":

```text
Line: StackExchange.Redis.RedisConnectionException: The message timed out in the backlog attempting to send because no connection became available (5000ms) ...
Claim: The Redis service failed to connect to the Redis server due to a timeout or unavailable server.
Does the line state this cause? Answer with exactly Yes or No.
```

A small model has a known habit of agreeing: asked "does X hold?", it leans towards yes. So the same question is
also asked the other way around, where the *right* answer is No:

```text
Is this cause something the line does not say? Answer with exactly Yes or No.
```

High needs a Yes to the first question **and** a No to the second. A model that simply agrees with everything says
Yes twice, and fails. The C# for this is a single line:

```csharp
// True only for a clear yes to the question and a clear no to its opposite.
private async Task<bool> ConfirmAsync(string question, string opposite, CancellationToken cancellationToken) =>
    await AskAsync(question, cancellationToken) == true && await AskAsync(opposite, cancellationToken) == false;
```

Note the `&&`: when the first answer is not a Yes, the second question is never asked, because nothing it could say
would change the result.

`AskAsync` reads the answer in one of two ways. When the backend sends logprobs ([chapter 5](05-how-a-model-writes.md#reading-the-probabilities-logprobs)),
it computes how big a share of the yes-plus-no probability went to yes, and only a share of 0.8 or more counts as a
clear Yes (0.2 or less is a clear No; anything in between is neither). Without logprobs it reads the first word of
the answer. Each question is asked at temperature 0 with a limit of 2 output tokens, so a check costs well under a
second or two.

## Step 3: the double-check, and why it does not work yet

Steps 1 and 2 can only prove the cause *is* in the log. They cannot catch a confident guess on a log that does not
contain the cause. For that there is a second idea, borrowed from research on model hallucinations: **a model that
knows the answer says the same thing every time; a model that is guessing says something different each time.**

So the double-check (`--double-check` in the CLI, a button in the app) does this:

1. Ask for the cause 3 more times, with a short prompt that only asks for the cause, at temperature 0.7 so the answers
   are allowed to differ.
2. Sort the causes into groups of the same meaning, asking the model "same cause?" and "different causes?" for each
   pair, both ways as in step 2.
3. Compare: if all samples agree with the shown cause, the level stays; if some agree, it drops one level; if none
   do, it becomes Low. A cause that two or more samples agree on among themselves is shown as an alternative.

```csharp
var checkedEvidence = agreeing == samples.Count
    ? current with { Reason = $"{current.Reason}; all {samples.Count} samples agree" }
    : agreeing > 0
        ? new Evidence(Lower(current.Level), $"{agreeing} of {samples.Count} samples agree with this cause")
        : new Evidence(EvidenceLevel.Low, $"none of {samples.Count} samples agrees with this cause");
```

On paper this is the most convincing part of the design. On Foundry Local it fell apart, and a traced run showed why:

- **The samples were identical.** All three came back word for word the same, temperature 0.7 or not. Foundry Local
  behaves as if it always picks the top token, so the method's basic assumption, that a guess varies, never got a
  chance.
- **The judge said "different" about identical text.** Asked whether two word-for-word identical causes describe the
  same cause, Phi-4-mini answered No.
- **The result was backwards.** The Redis outage, a textbook High, came out of the double-check as Low.

So the double-check is in the code but marked experimental. Two ways forward are open: varying the *input* instead of
the temperature (for example, leaving out a different section of the log for each sample), and letting plain C#
declare two identical strings the same before the model is ever asked.

## What the levels look like on a real log

On the five Plantitask groups that serve as LogLens's test set, the current version gives:

| Group | Evidence | Why |
|---|---|---|
| Redis server unreachable | **High** | The model pointed at the `RedisConnectionException` line, and both questions confirm it. |
| `Transaction is already completed` | Medium | The model pointed at the `Occurrences:` line, which states no cause. |
| Rate limit on the auth endpoints | Medium | The quoted line is one rate-limit hit; the judge would not confirm the cause from it. |
| EF Core query filter warning | Medium | The model pointed at the `Occurrences:` line again. |
| HTTPS port not found | Medium | The quoted line is the message itself; the cause (missing settings) is plausible, but no line states it. |

The two groups where the earlier versions went wrong are both handled correctly: the Redis outage is High, and the
transaction bug, where the model's old answer was a confident invention, is no longer presented as fact.

The table also shows the next thing to fix: twice, the model pointed at an `Occurrences:` line, a line that can
never state a cause. The check caught it and gave Medium, which is the right outcome, but it is a sign that the model
is still picking line numbers partly by habit.

## What I took away from this

- **Never let the model grade itself.** Give it narrow jobs that produce material (a line number, a yes, a no) and
  let code turn the material into a verdict.
- **Let code do what code is good at.** Copying a line, looking up a number, comparing two identical strings: a model
  can get these wrong, and code cannot.
- **Ask every yes/no question both ways.** It is the cheapest defence against a model that likes to agree.
- **Look at what the model is copying.** Twice, the model's answer turned out to be the worked example's answer.
- **Test against the real runtime early.** The double-check was sound in theory and in unit tests, and broken on the
  one runtime it had to run on, for a reason no unit test with a fake model could show.

[← 5. How a model writes](05-how-a-model-writes.md) · [Contents](../../README.md#how-loglens-works)
