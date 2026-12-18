# 5. How a model writes

[← 4. What the model sees](04-what-the-model-sees.md) · [Contents](../../README.md#how-loglens-works) · [6. Checking the answer →](06-checking-the-answer.md)

The previous chapters treated the model as a black box: a prompt goes in, an answer comes out. That is good enough
to *call* a model, but it is not good enough to *trust* one. Almost every design decision in the last chapter of this
series (how LogLens checks an answer) follows from a few plain facts about how a language model produces text. This
chapter covers those facts. None of it is specific to LogLens; it holds for Phi-4-mini, for Phi Silica, and for the
large models in the cloud alike.

## One token at a time

A model does not write a sentence; it writes a *token*, then another, then another. A token is a piece of text from a
fixed list the model was trained with, its *vocabulary*. For Phi-4-mini that list holds about 200,000 entries:
whole words (`database`), pieces of words (`Npg`, `sql`), punctuation, spaces, digits. Note that `Yes`, `yes` and
` yes` (with a leading space) are three *different* entries with three different numbers. That detail will matter
later.

Writing an answer is a loop:

```text
input  = the prompt
repeat:
    score every token in the vocabulary      (about 200,000 numbers)
    turn the scores into probabilities
    pick one token
    append it to the answer, and to the input
until the answer ends or the token budget runs out
```

The line to keep your eye on is the last one inside the loop. Whatever the model writes becomes part of the input
for the next token. We will come back to it shortly, because it is the most useful thing in this chapter.

## From scores to probabilities

For each position, the model's weights (3.8 billion fixed numbers in Phi-4-mini, set once during training) turn the
input into one score per vocabulary token. These raw scores are called *logits*. A step called *softmax* turns them
into probabilities that add up to 1:

```text
p(token) = e^score(token) / (sum of e^score over all tokens)
```

So if the question was "Does the line state this cause? Answer with exactly Yes or No.", the first answer position
might look like this:

| Token | Probability |
|---|---|
| `Yes` | 0.70 |
| ` yes` | 0.15 |
| `yes` | 0.05 |
| `No` | 0.09 |
| everything else, together | 0.01 |

Two things follow straight from the formula. First, every token keeps *some* probability, because `e` raised to any
number is above zero. Second, nothing in the formula knows about rules or instructions; it only knows scores.

## Temperature

Before softmax, the scores are divided by the *temperature*. A low temperature stretches the gaps between scores, so
the top token wins almost every time; a high one flattens them, so less likely tokens get picked now and then.
Temperature 0 is treated as "always take the top token", which makes the answer deterministic: the same input gives
the same output.

LogLens asks for its explanations at temperature 0.1 and for its yes/no questions at 0. In practice it turned out not
to matter: Foundry Local, the runtime LogLens uses, answered *word for word* the same way on repeated runs, even when
we asked for temperature 0.7. It behaves as if it always picks the top token. Keep that in mind; it comes back in the
next chapter, where we needed the randomness and did not get it.

## Your own words become your input

Now back to that last line of the loop. Because each token the model writes is appended to its input, its own
earlier output steers everything after it. The model tends to stay consistent with what it has already written,
for the simple reason that this text is now part of what it is continuing.

This has a very practical consequence: **the order of the fields in a JSON answer is the order in which the model
makes its decisions.** LogLens's first prompt asked for the fields in this order:

```text
{"title", "kind", "category", "severity", "whatHappened", "likelyCause", "suggestedFix", ...}
```

For a log that said `Transaction is already completed`, the very first thing Phi-4-mini wrote was:

```text
{"title": "Transaction conflict while updating task progress",
```

It wrote that title with nothing to go on but the log and a reflex: the word "transaction" pulls in the usual
transaction problems, and a conflict is one of them. From that moment on, "conflict" was part of its input. Five
fields later, when it reached `likelyCause`, the most consistent continuation was a conflict-shaped cause. The title
had decided the cause before any reasoning took place.

The fix costs nothing but a different order. The current prompt asks for a sober restatement first and the
decisions last:

```text
{"logShows": "only what the lines say: where it failed, the message, how often",
 "likelyCause", "suggestedFix", "evidenceLine", "title", "kind", "category", "severity"}
```

Restating what is in front of it is something a small model does well; it is mostly copying. And once the model has
written "the broadcaster failed while a task was being created", *those* words are its most recent input when it
reaches the cause. On the same log, the answer stopped inventing a conflict and wrote that the update came after the
transaction had already completed, which is what the message says. This is the idea behind what is usually called
*chain of thought*: let a model write intermediate steps, because each step it writes is material for the next.

## A prompt is not a rule

Here is the fact that surprised me most when I started. A prompt has no special status inside the model. Your
instructions are turned into tokens and processed by the same fixed weights as the log lines that follow them. There
is no separate "rules" part that the model consults.

Why, then, do models follow instructions at all? Because after their initial training they were trained further on
many examples of instructions followed by answers that obey them. That makes an answer that matches an instruction
*very likely*. It does not make it *certain*, and when something else in the input pulls harder, the instruction
loses.

We watched this happen twice:

```text
// The instruction said:
"When the input is not enough, ... set confidence to \"low\"."

// The worked example right below it ended with:
"confidence": "high"}

// Phi-4-mini, on a cause it had invented:
"confidence": "high"}
```

And later, after the example answer was changed to point at line 7 of its input, three of five real answers pointed
at line 7 too, whatever line 7 happened to be. An example is text right in front of the model; to a small model it
is often the strongest pull in the whole prompt.

You may wonder whether a stronger instruction would help ("ALWAYS answer with exactly Yes"). It helps a little: it
raises the score of `Yes`. But remember the softmax formula: it can push ` yes` down to half a percent, never to zero.
Only something *outside* the model can make a token impossible. Some runtimes can do that: before softmax they set
the score of every forbidden token to minus infinity, and `e` to the minus infinity is exactly zero. That is a filter
applied by code, not a request made to the model.

## What this means for LogLens

Put together, these facts shape how LogLens uses a model:

- **Do not ask the model how sure it is.** Its answer is just more predicted text, pulled by the same forces as
  everything else.
- **Check what can be checked outside the model,** in plain C#.
- **Give the model narrow tasks.** "Does this one line state this one claim?" is far easier to get right than
  "explain everything and rate yourself".
- **Control what the model writes first,** because it steers everything after.
- **Treat every prompt change as an experiment,** and measure it on the same set of problems before and after.

## Reading the probabilities: logprobs

One more tool belongs here, because the next chapter relies on it. Many model servers can return, along with the
answer, the probability of each token they picked and of the few best alternatives. They send them as natural
logarithms (*logprobs*), which are always zero or below; `Math.Exp` turns them back into probabilities:

```csharp
// The first answer token's top candidates, as the server reports them.
// "Yes", "yes" and " yes" are separate tokens, so their shares are added up.
double Share(string word) => candidates
    .Where(c => c.Token.Trim().Equals(word, StringComparison.OrdinalIgnoreCase))
    .Sum(c => Math.Exp(c.LogProbability));

var yes = Share("yes");
var no = Share("no");
var yesShare = yes / (yes + no);   // how sure the "yes" was, ignoring junk tokens
```

With these numbers, a "Yes" at 0.55 can be told apart from a "Yes" at 0.97, which is a far better signal than any
confidence the model writes about itself. The catch: the server has to send them. Foundry Local does not; asked
directly for logprobs, it answers with `"logprobs": null`. LogLens is written to use them when a backend provides them
and to fall back to the plain answer when it does not.

[← 4. What the model sees](04-what-the-model-sees.md) · [Contents](../../README.md#how-loglens-works) · [6. Checking the answer →](06-checking-the-answer.md)
