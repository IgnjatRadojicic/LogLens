# 7. Results

[← 6. Checking the answer](06-checking-the-answer.md) · [Contents](../../README.md#how-loglens-works)

This chapter lists what was tested, how, and what came out, including what LogLens does badly. All runs used Phi-4-mini
on Foundry Local, on a laptop with an RTX 3050 (4 GB) and 16 GB of RAM.

## Summary

- On 200 synthetic problems with a known cause, Phi-4-mini's cause is **right in 48%** (±7), **partly right in 35%** and
  **wrong in 17%**.
- An answer marked **High** is right in 61% (±9) and wrong in 7%. A **Medium** one is right in 33% and wrong in 28%.
- A real log of 321 lines became 5 problems, without a duplicate.
- An explanation takes 8.5 seconds (median) in the accuracy test, and usually 10 to 20 seconds for a real app's problem.

The ± is the 95% margin of error that comes from testing 200 problems, or the 102 High answers. It does not cover the
[limits of the test](#limits).

## The accuracy test

It measures how often the cause in an explanation is the true one. The title and the fix are not graded.

### Setup

| | |
|---|---|
| Date | 18 December 2026 |
| LogLens | Version 0.2.0 |
| Model | Phi-4-mini on Foundry Local, on the GPU |
| Comparison | Claude Opus 5.5 |
| Data | 200 problems, their causes, all answers and all grades: [`tests/accuracy`](../../tests/accuracy) |

### Method

1. **The problems.** [`SampleGen`](../../tools/SampleGen/Accuracy) runs shop code that fails, 20 problems in each of 10
   areas such as orders, payments, imports and startup. Each writes its own log. No real server is involved: for
   Postgres, Redis or a payment provider, the code throws an exception with the message such a server causes.
2. **The causes.** Claude wrote the code and the true cause of each problem, before any model was asked. 176 logs show the
   cause; 24 show only the symptom. None of the problems was used to tune LogLens.
3. **The answers.** Phi-4-mini answered through LogLens, one problem at a time. Claude got the same descriptions and
   instructions, 50 problems at a time, with numbers in place of the problems' names and without the causes or the code.
4. **The grades.** Claude compared each answer with the true cause, in mixed order and without the models' names.

| Grade | When |
|---|---|
| **Right** | It names the true cause. Where the log shows only the symptom, it is also right to say so, or to name the failing step without inventing a reason. |
| **Partly** | It points to the right place, but misses the decisive part or adds a wrong one. |
| **Wrong** | It gives another cause, or only repeats the error although the log shows the cause. |

### Results

| Problems | Phi-4-mini right | Claude right |
|---|---|---|
| All 200 | 96 of 200 (48%) | 200 of 200 (100%) |
| Easy | 26 of 45 (58%) | 45 of 45 (100%) |
| Medium | 56 of 110 (51%) | 110 of 110 (100%) |
| Hard | 14 of 45 (31%) | 45 of 45 (100%) |
| The log shows the cause | 86 of 176 (49%) | 176 of 176 (100%) |
| The log shows only the symptom | 10 of 24 (42%) | 24 of 24 (100%) |

Of Phi-4-mini's other answers, 70 (35%) are partly right and 34 (17%) are wrong. Claude's column is not a neutral figure,
see [Limits](#limits).

The evidence level of Phi-4-mini's answers, next to their grade:

| Level | Answers | Right | Partly | Wrong |
|---|---|---|---|---|
| **High** | 102 | 62 (61%) | 33 (32%) | 7 (7%) |
| **Medium** | 89 | 29 (33%) | 35 (39%) | 25 (28%) |
| **Low** | 9 | 5 (56%) | 2 (22%) | 2 (22%) |

A High answer is right about twice as often as a Medium one, and rarely wrong. A third of them are only partly right:
the log states what they say, but the decisive part is missing. Nine Low answers are too few for a conclusion.

### Examples

Three of Phi-4-mini's answers, all marked High:

| Grade | The log says | Phi-4-mini's cause | True cause |
|---|---|---|---|
| **Right** | `OOM command not allowed when used memory > 'maxmemory', maxmemory-policy is noeviction` | The Redis cache exceeded its maximum memory limit and refused to accept the command to store the key report:8018. | Redis has reached its memory limit and may not remove old keys, so it refuses writes. |
| **Partly** | `No such host is known. (payment.exmaple.com:443)` | The Pay endpoint received a request for a non-existent or unreachable host (payment.example.com). | The host name is misspelled in the configured address: `exmaple`. |
| **Wrong** | `Renewal 5005 of the subscription from 2028-02-29 failed`, then `Year, Month, and Day parameters describe an un-representable DateTime.` | The method received a date parameter pointing to a non-existent date (2028-02-29). | 29 February 2028 exists. The code builds the same day one year later, 29 February 2029, which does not. |

In the second one Phi-4-mini even writes the name correctly, so the reader does not see the mistake in it.

### Limits

- **Claude is author and grader.** It wrote the problems and their causes, and graded all answers, including Claude's own.
  The two models' styles can be told apart without names. No person has checked the grades.
- **Claude's 100% is not a measure of Claude.** It shows that the descriptions hold enough to find the cause, so the
  mistakes come mostly from the small model.
- **The problems are synthetic.** Each log holds one problem, without the noise of a real app.
- **Right is not the same as helpful.** The test does not measure whether a developer finds the bug faster.

### Running it again

```
dotnet run --project tools/SampleGen -- accuracy tests/accuracy      # writes missing logs and the causes
dotnet run --project tools/AccuracyRun -- model tests/accuracy       # asks Phi-4-mini what it has not answered yet
```

The stored answers stay until `phi-4-mini.json` is deleted. The grades belong to the stored answers, so new answers need
new grades. A unit test compares the tables above, and the numbers in the README, with the stored grades.

## Phi-4-mini next to Claude on a real log

Phi-4-mini is a small model. To see how much that costs, Claude Opus 5.5 answered the same Plantitask problems:

1. Claude got the descriptions LogLens builds for the model ([chapter 4](04-what-the-model-sees.md)), in the format
   of 17 December 2026, and wrote its answers from those alone, without Plantitask's code and without seeing Phi-4-mini's.
2. The real reason for each problem was taken from Plantitask's code and from how the log was made.
3. Phi-4-mini's answers below are from the current version of LogLens.

| Problem | Phi-4-mini | Claude | Real reason |
|---|---|---|---|
| Redis outage | Redis is unavailable or timed out. **Right** | Nothing listens on `localhost:6379`. **Right** | Redis was stopped |
| Transaction is already completed | The group's transaction was already completed. **Repeats the error** | The broadcast queries the same `DbContext` just after its transaction was committed. **Right, without the exact place** | An EF interceptor runs the broadcast inside `CommitAsync`, while the finished transaction is still attached |
| Rate limit | More requests than the limit allows. **Right** | Many requests from one local client, such as a script. **Right** | The test script |
| EF Core query filter | `User` may be missing when `UserPlanGrant` is read, because of the filter. **Right** | The same. **Right** | The filter can hide a required `User` |
| HTTPS port | An HTTPS setting might be missing. **Right** | The app runs with the HTTP launch profile only. **Right, and more exact** | The HTTP launch profile |

| | Phi-4-mini | Claude |
|---|---|---|
| Right cause | 4 of 5 | 5 of 5 |
| Evidence level on the wrong one | Low | - |

The difference shows where the log does not give the reason. Phi-4-mini repeats the message; Claude combines the stack
trace, the line logged before it and what it knows about EF Core. Claude's fixes are also more specific: for the
transaction bug it suggests a separate `DbContext` for the broadcast, where Phi-4-mini suggests checking the task's state,
which would not solve it.

Five problems from one app are a small comparison, and it is not a neutral one. Claude graded both sets of answers,
including its own. It had also run the app and the script that produced the log, so it knew more than the descriptions
say.

## Evidence levels

The accuracy test shows how often a High answer is right. This one shows whether the check itself
([chapter 6](06-checking-the-answer.md)) recognizes a stated cause. It was measured against labelled cases. A case is a log line and a cause,
labelled *stated* (the line says all of the cause) or *not stated*. Most causes were written by Phi-4-mini, the rest by
Claude. Claude also set the labels, before seeing what the check said. Unclear cases were left out.

| Cases | Stated causes that got High | Not stated, but got High |
|---|---|---|
| 104 cases the rules were chosen on | 39 of 47 (83%) | 3 of 57 (5%) |
| A new log with 16 problems | 7 of 7 | 0 of 6 |

On the new log, the remaining three were two unclear causes and one Low.

The rule that a guess is never High makes the biggest difference on the 104 cases:

| Check | Stated, got High | Not stated, got High |
|---|---|---|
| Without that rule | 42 of 47 | 13 of 57 |
| With that rule | 39 of 47 | 3 of 57 |

**Low** was measured on exceptions from five logs, sorted beforehand by whether the log says why they happened:

| The log | Got Low |
|---|---|
| says why | 0 of 22 |
| does not say why | 6 of 19 |

No exception with a stated reason got a Low. The absence of a Low says little: most unexplained exceptions get Medium, or
High when the cause only repeats the error.

## Grouping

The real log comes from Plantitask, an ASP.NET Core app. It ran locally with Postgres and Redis while a script sent it
requests, and Redis was stopped partway through.

| Lines | Events | Problems found |
|---|---|---|
| 321 | 88 | **5** |

The five are a Redis outage (5 events, from 3 methods), a transaction bug, rate limits (9 events), an EF Core warning and
an HTTPS warning. Each is a separate problem, and none appears twice.

## Answers and speed

| | Result |
|---|---|
| Answers readable on the first attempt, in the accuracy test | 200 of 200 |
| Time per problem in that test | 8.5 seconds (median), 47 at most |
| The five Plantitask problems, including starting the model | 61 seconds |

Problems from a real app have longer descriptions and usually take 10 to 20 seconds. With little free RAM it can take
over a minute.

## The automated tests

LogLens has 472 unit tests. They need no model: a fake one returns prepared answers, so the tests cover everything
around the model, such as reading, grouping, building the prompt, reading the answer and choosing the level.

The sample logs in [`tests/samples`](../../tests/samples) are written by real ILogger, Serilog and NLog setups
([`tools/SampleGen`](../../tools/SampleGen)). The expected exception details are saved from the exception objects
themselves, so the parser is compared with what .NET really threw.

## What does not work well

- **Phi-4-mini often misses the reason.** In the accuracy test about half of its causes are fully right; most of the others
  describe the error without the decisive part.
- **High can repeat the error.** For `Index was outside the bounds of the array`, a cause that says the same is High. It is
  true, but not a reason.
- **The kind `expected` is almost never found.** Of the 19 problems in the accuracy test where a limit or check did its job,
  Phi-4-mini called 1 `expected`. It got all 168 crashes and 13 handled failures right. Claude got 165 of 168 crashes, 9 of
  13 handled failures and all 19 expected ones.
- **Phi Silica has not been tested** on a Copilot+ PC.
- **One labeller, Claude, set all the labels and grades.** The percentages are an indication, not an exact error rate.

[← 6. Checking the answer](06-checking-the-answer.md) · [Contents](../../README.md#how-loglens-works)
