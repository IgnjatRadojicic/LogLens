# 1. Reading the log

[Contents](../../README.md#how-loglens-works) · [2. Grouping problems →](02-grouping.md)

Before LogLens can tell you anything about a log, it has to understand what it is looking at. That sounds trivial
until you put three real logs side by side. Here is the same kind of failure as written by three common setups:

```text
// Microsoft.Extensions.Logging, simple console format
fail: Shop.Api.Users.RegisterHandler[0]
      Registration failed for user 42
      Npgsql.PostgresException (0x80004005): 23505: duplicate key value violates unique constraint "IX_Users_Email"

// Serilog, compact JSON
{"@t":"2026-12-17T10:41:48.1Z","@mt":"Registration failed for user {UserId}","@l":"Error","UserId":42,"@x":"Npgsql.PostgresException ..."}

// NLog, a typical file layout
2026-12-17 10:41:48.1234|ERROR|Shop.Api.Users.RegisterHandler|Registration failed for user 42 Npgsql.PostgresException ...
```

Same failure, three shapes. One of them spreads an event over several lines, one fits it into a single JSON object,
and one squeezes it into pipe-separated columns. The first job of LogLens is to turn all of these into one common
shape, so that everything after this chapter never has to care where a log came from.

All of this lives in `LogLens.Core`, a library with no AI in it at all. Everything in this chapter and the next is
plain, deterministic C#: the same log always gives exactly the same result.

## The common shape: LogEvent

Whatever the format, each entry in the log becomes a `LogEvent`:

| Field | What it holds |
|---|---|
| `LineNumber` | Where the event starts in the file, so the app can jump to it |
| `Timestamp` | When it was logged, if the format has one |
| `Level` | Trace, Debug, Information, Warning, Error or Critical |
| `Category` | The logger's name, usually the class that logged it |
| `Message` | The message, without the exception text |
| `Exception` | The exception, already taken apart (more on this below) |
| `EventId`, `MessageTemplate` | Extra keys some formats carry, used later for grouping |
| `ContextBefore` | Up to 15 lines logged just before this event |

## Which format is it?

LogLens knows seven formats, plus a fallback for everything else:

| Name | Written by |
|---|---|
| `ilogger-simple` | Microsoft.Extensions.Logging, the default console format |
| `ilogger-json` | Microsoft.Extensions.Logging, JSON console format |
| `ilogger-systemd` | Microsoft.Extensions.Logging, systemd format |
| `serilog-text` | Serilog's default file layout |
| `serilog-console` | Serilog's console layout |
| `serilog-compact-json` | Serilog's compact JSON formatter (CLEF) |
| `nlog` | NLog's default layout |

You might expect a format to be chosen by the file's name or by a setting. It is not; you would have to configure
something before the first run, and LogLens should just work. Instead, each format knows how to answer one question:
*does an event start on this line?* LogLens takes the first 50 non-blank lines of the file, asks every format that
question for each line, and the format that recognizes the most lines wins:

```csharp
// Simplified from LogReader: the format that recognizes the most of the sample wins.
var sample = lines.Where(l => l.Trim().Length > 0).Take(50).ToList();
var best = Formats.MaxBy(format => sample.Count(format.IsEventStart));
```

When no format recognizes a single line, the fallback reader takes over. If detection ever gets it wrong, you can
skip it with `--format <name>`, and `loglens formats app.log` shows which format a file is read as.

### The fallback reader

The fallback reader is for logs LogLens has never seen: a custom layout, a container's output, a file someone pasted
together. It cannot know where events begin, so it looks for the two things that matter most. Every exception becomes
an event, with the line just before it as the message. A line that mentions a level word of Warning or above
(within its first 40 characters) and is not followed by an exception becomes an event of its own. Timestamps and
categories stay empty, which is a real loss for grouping, but far better than nothing.

## Taking an exception apart

An exception in a log is a block of text, and a long one. To group failures and to show you *your* code, LogLens needs
its parts, so `ExceptionParser` reads the text the way you would:

```text
System.InvalidOperationException: An unhandled exception has occurred.     ← type and message
 ---> StackExchange.Redis.RedisConnectionException: It was not possible...   ← inner exception
   at StackExchange.Redis.ConnectionMultiplexer.ExecuteSyncImpl[T](...)        ← a library frame
   at Plantitask.Api.Services.CacheService.GetAsync(String key) in            ← a frame from your app,
      C:\src\Plantitask.Api\Services\CacheService.cs:line 37                     with file and line
   --- End of inner exception stack trace ---
```

From this it builds an `ExceptionInfo` with:

- the **type** and **message** (messages can span several lines; PostgreSQL's `DETAIL:` lines are kept);
- the **inner exception** chain, from each `--->`;
- the inner exceptions of an `AggregateException`, from its `(Inner Exception #n)` blocks;
- the **frames**: method, parameters, file and line;
- the **data** block (`Exception data:`), which is where Npgsql puts its `SqlState` and constraint name.

A line only counts as the start of an exception when its type name ends in `Exception` and either contains a dot
(`System.TimeoutException`) or is followed by a colon and a message. That simple rule keeps an ordinary sentence like
"Exception handling is enabled" from being read as an exception.

Real logs throw some curve balls here, and the parser handles the ones we met. EF Core, for example, writes the
same exception *twice* in one event: once in its message and once as the exception itself. The parser stops at the
second header, so the copy does not turn into a fake inner exception.

## Your code or someone else's?

A stack trace from a modern .NET app is mostly framework: ASP.NET Core middleware, EF Core, Npgsql, the async
machinery. The frames you care about are the few from your own code. So every frame is marked as *in-app* or not:

- If `loglens.json` lists your namespaces in `appPrefixes`, a frame is in-app exactly when its method starts with
  one of them.
- Otherwise every frame is in-app unless it starts with a known library prefix: `System.`, `Microsoft.`, `Npgsql.`,
  `StackExchange.`, `Hangfire.`, `Serilog.`, `Polly.` and around twenty more. You can add your own with
  `libraryPrefixes`.

LogLens also guesses your namespaces from the log itself. The logger categories are usually your own class names
(`Plantitask.Api.Services.TaskService`), so the first part of each category that is not a library (`Plantitask.`)
is a good guess for `appPrefixes`. It looks at the first 2,000 events for this, which is plenty, since every
category shows up early in a log.

This one flag, in-app or not, is used everywhere later on. It decides which frames go into a group's key, which
methods the app shows under "Your code", and which frames the model gets to see.

[Contents](../../README.md#how-loglens-works) · [2. Grouping problems →](02-grouping.md)
