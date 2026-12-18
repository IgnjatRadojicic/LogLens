# 2. Grouping problems

[← 1. Reading the log](01-reading-logs.md) · [Contents](../../README.md#how-loglens-works) · [3. Running a model on your PC →](03-running-models-locally.md)

After the previous chapter, a log is a list of `LogEvent`s. A busy log can easily produce thousands of them, and
hardly anyone wants to read thousands of anything. What you actually want to know is: *how many different things
went wrong, and which ones matter?* Answering that is the job of grouping, and it is the part of LogLens I consider
the most valuable. The model in the later chapters explains; grouping is what makes there be something worth
explaining.

## Why there is no AI here

You may wonder why a project built around a language model does not let the model do the grouping. It could; you
could hand it the log and ask for "the distinct problems". There are three good reasons not to.

First, **a log is too big.** The model LogLens runs locally works with about 2,000 tokens at a time (chapter 3 explains
why), which is a few dozen log lines. A log has thousands. Second, **grouping must be repeatable.** If you open the
same log twice, you must see the same problems, with the same counts, in the same order; otherwise you cannot trust
any of them. A deterministic algorithm gives you that for free. Third, **it must be fast and testable.** Plain string work runs in
milliseconds where a model takes seconds per answer, and every rule in it has unit tests with real logs written by
ILogger, Serilog and NLog.

So the division of labour is simple. Plain C# turns thousands of lines into a handful of problems; the model gets
one problem at a time.

## What gets grouped

Not every event is a problem. An event is *groupable* when it has an exception (at any level) or a level of Warning
or above:

```csharp
public static bool IsGroupable(LogEvent logEvent) =>
    logEvent.Exception is not null || logEvent.Level >= LogSeverity.Warning;
```

Information and Debug lines are not thrown away, though. They show up later as the lines logged just before a
problem, which is often where the real story is.

## The fingerprint

Every groupable event gets a **fingerprint**: a short text key that describes *what* went wrong while leaving out
*when*, *for whom* and *with which values*. Events with the same fingerprint are the same problem. The trick is
choosing the key, and LogLens tries four kinds, most stable first:

| Kind | Used when | Built from |
|---|---|---|
| Exception | the event has an exception | outer type, innermost type, and the 3 frames nearest the cause |
| EventId | the logger gave an event id | logger category and event id |
| Template | the format kept the message template | level, category and template (`Order {OrderId} failed`) |
| Message | anything else | level, category and the message with its values removed |

An exception fingerprint looks like this:

```text
System.InvalidOperationException | System.InvalidOperationException | Plantitask.Api.Services.DashboardService.GetGroupTreeProgressAsync | ...
```

Notice what is *not* in it: the message. Exception messages are full of values (ids, emails, timestamps), and two
failures with different ids are still one problem. The frames are in, and they come from your code whenever there
are any, because the same exception thrown from two different methods of yours is usually two different bugs.

The key is also turned into a short id, the first 10 hex characters of its SHA-256 hash (`4f1c9e02ab`). The CLI
prints it, and the explanation cache uses it to recognize a problem it has already explained.

## Removing the values

For the Message kind, and for a few other places, a message has to lose its values first. `MessageNormalizer` does
that with a series of rules. Some real examples from the tests:

```text
Token expired at 2026-12-15T16:42:16.102+01:00          →  Token expired at {date}
Response {"name":"UNPROCESSABLE_ENTITY",...} from PayPal →  Response {json} from PayPal
Request timed out after 1500ms                           →  Request timed out after {n}ms
PayPal returned 404 for order 7                          →  PayPal returned 404 for order {n}
Rate limit hit on /api/auth/login by ip:::1              →  Rate limit hit on {*} by {*}
Failed to send verification code to ana@example.com      →  Failed to send verification code to {email}
```

Look closely at the fourth line. `404` survived and `7` did not. A number after words like "returned" or "status" that
looks like an HTTP status code is kept, because a 404 and a 500 are different problems. And in the fifth line, whole
words that *look* like values (they contain a slash, a colon, a dot or a digit) became `{*}`. That rule came from a
real log, where the rate limiter's message named a different path and user each time, and each variation showed up as
a "different" problem that was really the same one.

## The same failure, logged twice

Here is a problem every .NET developer has seen without noticing it. When your handler throws, ASP.NET Core logs the
exception. Your own code may have logged it a moment earlier. And EF Core logs it too, before your code even sees it.
One failure, three log entries, three loggers. Counted naively, it looks like three problems.

LogLens treats two exception events as **duplicates** when all of these hold:

- they come from *different* loggers;
- they are at most 3 events and 2 seconds apart;
- they are the same failure: the same types and messages all the way down the exception chain, and one copy's stack
  frames are a prefix of the other's (the outer logger saw the same frames plus a few more).

The copy with more frames is kept, since it shows more of your code, and the others are counted as
`DuplicatesSkipped`. In code, the core of it is a small buffer: only the latest exception waits, and the next event
either turns out to be its duplicate or pushes it out.

## A server that is down

One case needed a rule of its own. When Redis or a database is down, *every* method that talks to it fails, and each
one has different frames. By the frame rule above, that is one problem per calling method, which is exactly wrong:
it is one problem, *the server is down*.

So for a short list of exception types that mean "could not connect" (by default `RedisConnectionException` and
`SocketException`; you can add your own with `connectionFailures` in `loglens.json`), the fingerprint is built from
the innermost exception's type and message instead of the frames. The message names the server, so ports are kept:

```text
Connection refused 127.0.0.1:5432   →   Connection refused {n}:5432
```

Two servers on one host are still two problems, and every method that called the dead server is kept in the group's
`Places`, so you can see who was affected.

## Facts and hints

While grouping, small **handlers** look at each event for things worth spelling out, and add them to the group as
plain sentences called *facts*:

| Handler | Example fact |
|---|---|
| EF Core and PostgreSQL | PostgreSQL error 23505 (unique_violation), constraint IX_Users_Email, table public.users. |
| HTTP status | HTTP status 404 (Not Found) from a call to another service. |
| Hangfire | Hangfire: 4 failed attempts across 1 job (42); 1 job gave up after the last retry (42). |

Some handlers also add to the fingerprint. A unique violation on `IX_Users_Email` and one on `IX_Orders_Number` are
the same exception type from the same method, but they are clearly different problems.

*Hints* are advice you write yourself in `loglens.json`, keyed by exception type: "Expected when a free user hits the
plan limit." The model sees facts and hints as reliable information, which is how you teach LogLens about your own
app without touching its code.

## What a group holds, and in what order

The result of all this is a list of `ErrorGroup`s. Each one holds the fingerprint, a full example event, the count,
the highest level, the first and last time it was seen, every logger that reported it, up to 3 distinct messages,
the facts and hints, and up to 5 places in your code nearest the throw.

Groups are ordered by highest level, then by count, then by where they first appear in the log. A Critical that
happened once comes before an Error that happened a hundred times, which is usually what you want when you are
deciding what to look at first.

When you open several logs at once (say, a rotated `app.log` and `app-1.log`), each is grouped on its own and the
groups are then merged by fingerprint: counts are added, loggers and hints are combined, and you can see which file
each one came from.

## How well does it work?

The real test was a log from Plantitask, an app of mine, run locally with Postgres and Redis while a script sent it
requests and Redis was stopped halfway through. The first version of the grouping found **13** problems in it. Going
through them by hand showed four mistakes: EF Core's double-written exception, the same failure logged by a library
and then by the app, rate-limit messages that differed only in their values, and the Redis outage split by calling
method. Each became one of the rules in this chapter, and the same log now gives **5** groups, each a real and
distinct problem.

[← 1. Reading the log](01-reading-logs.md) · [Contents](../../README.md#how-loglens-works) · [3. Running a model on your PC →](03-running-models-locally.md)
