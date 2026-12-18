# 3. Running a model on your PC

[← 2. Grouping problems](02-grouping.md) · [Contents](../../README.md#how-loglens-works) · [4. What the model sees →](04-what-the-model-sees.md)

The first two chapters produced a short list of problems without any AI. Now each problem gets explained by a
language model, and in LogLens that model runs on your own machine. This chapter is about what that actually
involves: what a "local model" is, the two runtimes LogLens uses, and the one number (2,048) that shaped more of the
design than any other.

## What a local model is

When you use a cloud AI, the model sits in a data center and you send it your text. A local model is the same kind of
thing, sitting on your disk instead. It comes down to three pieces:

- **The weights.** A file of numbers learned during training. Phi-4-mini, the model LogLens uses, has 3.8 billion of
  them. Stored at full precision that would be over 7 GB, so the downloadable versions are *quantized*: each number
  is stored with fewer bits, which brings the model down to a few GB at a small cost in quality.
- **A runtime.** The program that loads the weights onto your hardware and runs the token-by-token loop described in
  [chapter 5](05-how-a-model-writes.md).
- **The hardware.** A GPU or an NPU (a chip built for AI work) does this many times faster than the CPU can.

The reason to go through all this trouble is in the README: no log line leaves your machine, and it costs nothing
per question. The price is that a small model on a laptop is slower and less capable than a large one in the cloud,
and much of this series is about working within that.

## Foundry Local

Foundry Local is Microsoft's runtime for running models on Windows. It keeps a *catalog* of models, each in several
*variants*: the same model prepared for different hardware. For Phi-4-mini there is a GPU variant (running through
WebGPU, so it works on any DirectX 12 graphics card), variants for NPUs, and a CPU variant. LogLens uses Foundry
Local through its .NET SDK, and on start-up it goes through these steps:

1. Start the Foundry host and read the catalog.
2. Find Phi-4-mini and pick the variant that suits this PC.
3. Download the hardware support it needs (an *execution provider*) and the variant itself, if they are not on disk
   yet. Models are kept in `%USERPROFILE%\.foundry\cache\models`, so this happens once.
4. Load the model onto the GPU or NPU.
5. Ask it a warm-up question ("Reply with the single word OK.") to prove it really answers.

On my laptop (an RTX 3050 with 4 GB) the whole start takes about 15 to 20 seconds once the model is downloaded.

### A separate process

The model does not run inside LogLens. The SDK starts a separate process, `foundry-local-host.exe`, the model runs
there, and LogLens talks to it through a small web service on your own machine (`http://127.0.0.1:<port>/v1`). Nothing
listens on the network; `127.0.0.1` is only reachable from the PC itself.

Why go the long way around? Because loading a model means native code, GPU drivers and gigabytes of memory, and any
of those can crash. If it crashes inside LogLens, LogLens is gone. If it crashes inside the host, LogLens gets an
ordinary exception, tells you which variant failed, and remembers it.

There was a second reason, and it cost me a frozen laptop to find. The SDK also offers an in-process `ChatSession`,
and the first version used it. To answer quickly, a model keeps a *KV cache*: a memory of the tokens it has processed
so far, about 128 KB per token for Phi-4-mini. `ChatSession` reserved that memory for the model's entire context of
131,072 tokens up front, about 16 GB, no matter how short the question was. On a machine with 16 GB of RAM, the whole
system froze while Windows tried to page it. The web service reserves only what one request needs, so that is the
road LogLens takes. (The bug is reported upstream as microsoft/Foundry-Local#1207.)

### Freeing the memory

The app can stop the model while it stays open. Foundry's own unload is not enough for that: it reports success, but on
the GPU the process keeps the model's memory (about 4 GB of RAM and 3.7 GB on the graphics card), and the next load
comes on top. So LogLens ends the process: it closes its connection, `foundry-local-host.exe` exits about 5 seconds
later, and only then does the app say that the memory is free. The next explanation starts a new process.

### One interface for every model

The web service speaks the same protocol as OpenAI's API, which means LogLens can use the ordinary OpenAI client for
.NET. That client is then wrapped in `IChatClient`, the common interface from **Microsoft.Extensions.AI**:

```csharp
// Connect to the local web service; the client needs a key, but Foundry does not check it.
var options = new OpenAIClientOptions
{
    Endpoint = new Uri($"{address}/v1"),
    RetryPolicy = new ClientRetryPolicy(maxRetries: 0),   // a failed answer is not retried blindly
    NetworkTimeout = TimeSpan.FromMinutes(10),            // a slow GPU may need minutes for one answer
};
IChatClient chatClient = new OpenAIClient(new ApiKeyCredential("local"), options).GetChatClient(variantId).AsIChatClient();

// From here on, nothing knows or cares which model or runtime answers.
var response = await chatClient.GetResponseAsync(messages, new ChatOptions { Temperature = 0.1f, MaxOutputTokens = 500 });
```

This is the most important design choice in the AI part of LogLens. Everything that builds prompts, reads answers
and checks evidence is written against `IChatClient`. The same code runs on Foundry Local, on Phi Silica, and on a
fake backend in the unit tests that answers with canned text.

### Choosing a variant, and remembering

Picking a variant is a small decision function, kept apart from the hardware code so it can be tested without a GPU.
It skips variants that cannot work on this PC (an NPU variant without an NPU, the CPU variant unless you allow it),
then sorts the rest:

1. a variant that crashed before goes last;
2. the variant that worked last time goes first;
3. then NPU before GPU before CPU, and WebGPU before other GPU providers;
4. then one that is already downloaded, then the smaller download.

What worked and what crashed is saved in `%LOCALAPPDATA%\LogLens\foundry.json`, so a variant that took the host down
once is not tried first again. If you want a particular variant, `--model <id>` in the CLI (or the `LOGLENS_MODEL`
environment variable) makes it the only one tried.

## The number 2,048

A model reads and writes in tokens, and every request has a size: the prompt's tokens plus the most tokens the answer
may have. The web service reserves KV cache memory for exactly that size. On a 4 GB GPU, I measured what happens as
the size grows:

| Request size | Where the KV cache lives | Speed |
|---|---|---|
| up to 2,048 tokens | on the GPU | about 30 tokens a second |
| 2,076 tokens | spills into shared system memory | about 3 tokens a second |

A cliff, not a slope: past 2,048 the model gets *ten times* slower. So LogLens never asks for more than 2,048 tokens in
one request. That single limit is the reason for the whole next chapter: everything the model gets to see about a
problem, *and* its answer, has to fit into 2,048 tokens.

## Phi Silica

Copilot+ PCs ship with a small language model built into Windows itself: **Phi Silica**, running on the NPU. There is
nothing to download, and it is fast and frugal with power. LogLens can use it through the Windows App SDK's
`Microsoft.Windows.AI.Text.LanguageModel` API, wrapped in the same `IChatClient` interface as above.

It comes with conditions, though:

- **A Copilot+ PC with an NPU.** On any other PC, Windows reports it as not supported.
- **An installed app.** Windows only offers the model to a *packaged* app that declares the `systemAIModels`
  capability. That is why Phi Silica works in the LogLens app (an MSIX package), but not in the `loglens` command-line
  tool.
- **Fewer options.** Temperature, TopP and TopK are passed through, but there is no limit on the answer's length and
  no JSON mode. LogLens's answer reader (chapter 4) copes with that.

## Which one runs

Each runtime is an `IExplanationBackend`, which can say whether it can run here, and why not:

```csharp
public interface IExplanationBackend
{
    string Name { get; }
    bool CanRun([NotNullWhen(false)] out string? reason);
    Task<IBackendSession> StartAsync(IProgress<BackendProgress>? progress, CancellationToken cancellationToken);
}
```

A small selector tries them in order and takes the first that starts. In the app, the default order is Phi Silica
first and Foundry Local second; you can also pick one in the settings. If none can run, you get a message listing
every backend and the reason it was skipped, rather than a bare "no model available".

[← 2. Grouping problems](02-grouping.md) · [Contents](../../README.md#how-loglens-works) · [4. What the model sees →](04-what-the-model-sees.md)
