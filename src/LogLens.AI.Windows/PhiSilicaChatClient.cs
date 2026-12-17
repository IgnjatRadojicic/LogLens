using System.Runtime.CompilerServices;
using Microsoft.Extensions.AI;
using Microsoft.Windows.AI.Text;

namespace LogLens.AI.Windows;

/// <summary>
/// The translator between LogLens and Phi Silica: it speaks <see cref="IChatClient"/> (a list of chat messages in,
/// a <see cref="ChatResponse"/> out) on one side and Windows' <see cref="LanguageModel"/> on the other. Because of it,
/// <c>ProblemExplainer</c> uses Phi Silica exactly like Foundry Local, without knowing which one answers.
/// </summary>
/// <remarks>
/// <para>
/// How a request is translated: the system messages become the system prompt of a fresh
/// <see cref="LanguageModelContext"/>, the other messages are joined into the one prompt string Phi Silica takes, and
/// <see cref="ChatOptions.Temperature"/>, <see cref="ChatOptions.TopP"/> and <see cref="ChatOptions.TopK"/> are copied
/// into <see cref="LanguageModelOptions"/>. A new context per request, so one group's problem never leaks into the
/// next group's answer.
/// </para>
/// <para>
/// What has no counterpart and is ignored: <see cref="ChatOptions.MaxOutputTokens"/> (Phi Silica has no answer limit
/// to set) and <see cref="ChatOptions.ResponseFormat"/> (no JSON mode; the prompt already asks for JSON, and the
/// reader takes the first complete JSON object). Phi Silica reports no token counts either, so
/// <see cref="ChatResponse.Usage"/> stays empty.
/// </para>
/// <para>
/// The client does not own the model: <see cref="PhiSilicaBackend"/> creates it and frees it, so
/// <see cref="Dispose"/> does nothing.
/// </para>
/// </remarks>
public sealed class PhiSilicaChatClient(LanguageModel model) : IChatClient
{
    /// <summary>The name answers carry in <see cref="ChatResponse.ModelId"/>, for the "which model" line.</summary>
    public const string ModelId = "Phi Silica";

    private readonly ChatClientMetadata _metadata = new("windows-ai", providerUri: null, defaultModelId: ModelId);

    /// <exception cref="PhiSilicaUnavailableException">
    /// Phi Silica refused the request as a whole (policy, game mode, prompt too long, an internal error); the message
    /// says which. A prompt or answer stopped by content moderation is not an exception: it comes back as an empty
    /// answer with <see cref="ChatFinishReason.ContentFilter"/>, so only that one group goes unexplained.
    /// </exception>
    public async Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        var list = messages.ToList();
        var systemPrompt = Join(list.Where(m => m.Role == ChatRole.System));
        var prompt = Join(list.Where(m => m.Role != ChatRole.System));

        using var context = model.CreateContext(systemPrompt);
        var result = await model.GenerateResponseAsync(context, prompt, ToOptions(options)).AsTask(cancellationToken);

        return result.Status switch
        {
            LanguageModelResponseStatus.Complete => Response(result.Text, ChatFinishReason.Stop),
            LanguageModelResponseStatus.PromptBlockedByContentModeration or
            LanguageModelResponseStatus.ResponseBlockedByContentModeration => Response(text: "", ChatFinishReason.ContentFilter),
            _ => throw new PhiSilicaUnavailableException(
                $"Phi Silica did not answer: {result.Status} (0x{result.ExtendedError.HResult:X8}).", result.ExtendedError),
        };
    }

    /// <summary>
    /// Not real streaming: the whole answer arrives as one update. LogLens waits for complete answers anyway, because
    /// it can only read the JSON once it is whole.
    /// </summary>
    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages, ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var response = await GetResponseAsync(messages, options, cancellationToken);
        foreach (var update in response.ToChatResponseUpdates())
        {
            yield return update;
        }
    }

    /// <summary>The usual <see cref="IChatClient"/> lookup: its metadata, or the client itself.</summary>
    public object? GetService(Type serviceType, object? serviceKey = null) =>
        serviceKey is not null ? null
        : serviceType == typeof(ChatClientMetadata) ? _metadata
        : serviceType.IsInstanceOfType(this) ? this
        : null;

    /// <summary>Nothing to free: the model belongs to <see cref="PhiSilicaBackend"/>.</summary>
    public void Dispose()
    {
    }

    private static string Join(IEnumerable<ChatMessage> messages) => string.Join("\n\n", messages.Select(m => m.Text));

    private static LanguageModelOptions ToOptions(ChatOptions? options)
    {
        var result = new LanguageModelOptions();
        if (options?.Temperature is { } temperature)
        {
            result.Temperature = temperature;
        }

        if (options?.TopP is { } topP)
        {
            result.TopP = topP;
        }

        if (options?.TopK is { } topK)
        {
            result.TopK = (uint)topK;
        }

        return result;
    }

    private static ChatResponse Response(string text, ChatFinishReason finishReason) =>
        new(new ChatMessage(ChatRole.Assistant, text)) { ModelId = ModelId, FinishReason = finishReason };
}
