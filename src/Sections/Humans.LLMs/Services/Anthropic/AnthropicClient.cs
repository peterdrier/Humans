using System.Net;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Anthropic.Core;
using Anthropic.Exceptions;
using Anthropic.Models.Messages;
using Humans.Base.Extensions;
using Microsoft.Extensions.Options;
using Humans.LLMs.Contracts;
using SdkAnthropicClient = Anthropic.AnthropicClient;

namespace Humans.LLMs.Services.Anthropic;

internal sealed class AnthropicClient : IAnthropicClient
{
    private readonly SdkAnthropicClient _sdk;
    private readonly ILogger<AnthropicClient> _logger;

    public AnthropicClient(IOptions<AnthropicOptions> options, ILogger<AnthropicClient> logger)
    {
        var opts = options.Value;
        _sdk = new SdkAnthropicClient(new ClientOptions
        {
            ApiKey = opts.ApiKey,
            Timeout = opts.Timeout,
        });
        _logger = logger;
    }

    internal AnthropicClient(SdkAnthropicClient sdk, ILogger<AnthropicClient> logger)
    {
        _sdk = sdk;
        _logger = logger;
    }

    public async IAsyncEnumerable<LLMStreamEvent> StreamAsync(
        LLMRequest request,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        using var timer = _logger.TimeOperation();
        var sdkRequest = new MessageCreateParams
        {
            Model = request.Model ?? throw new ArgumentException("LLMsService sets the model before the call.", nameof(request)),
            MaxTokens = request.MaxOutputTokens,
            System = new List<TextBlockParam>
            {
                new(request.SystemCacheablePrefix)
                {
                    CacheControl = new CacheControlEphemeral(),
                },
            },
            Messages = MapMessages(request.Messages),
            Tools = request.Tools
                .Select(t => (ToolUnion)new Tool
                {
                    Name = t.Name,
                    Description = t.Description,
                    InputSchema = InputSchema.FromRawUnchecked(ParseObject(t.JsonSchema)),
                })
                .ToList(),
            ToolChoice = request.DisallowToolUse ? new ToolChoice(new ToolChoiceNone()) : null,
            OutputConfig = BuildOutputConfig(request),
        };

        long inputTokens = 0;
        long outputTokens = 0;
        long cacheReadTokens = 0;
        long cacheCreationTokens = 0;
        string? stopReason = null;
        LLMFailure? failure = null;
        bool streamCompleted = false;

        // Tool args stream as input_json_delta; accumulate per-block and emit on content_block_stop.
        var pendingToolBlocks = new Dictionary<long, (string Id, string Name, System.Text.StringBuilder Json)>();
        // Every block of the response by index, so a tool-use turn can be replayed exactly as produced.
        var responseBlocks = new SortedDictionary<long, ResponseBlock>();

        LLMUsage Snapshot(string? reason = null) => new(
            ClampToInt(inputTokens), ClampToInt(outputTokens), ClampToInt(cacheReadTokens),
            ClampToInt(cacheCreationTokens), reason);

        // Stream failures get a synthetic "error" final event, so callers always see the stream end.
        var enumerator = _sdk.Messages.CreateStreaming(sdkRequest, cancellationToken).GetAsyncEnumerator(cancellationToken);
        try
        {
            while (true)
            {
                bool moved;
                try
                {
                    moved = await enumerator.MoveNextAsync().ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
                {
                    if (ex is AnthropicServiceException or AnthropicIOException or HttpRequestException
                        or IOException or TimeoutException or OperationCanceledException)
                    {
                        var reason = ex is AnthropicIOException && ex.InnerException is { } transportFailure
                            ? transportFailure.Message : ex.Message;
                        _logger.LogWarning("Anthropic streaming call failed; emitting synthetic error finalizer: {Reason}", reason);
                    }
                    else
                        _logger.LogError(ex, "Anthropic streaming call failed; emitting synthetic error finalizer.");
                    failure = Classify(ex);
                    break;
                }

                if (!moved) break;
                var evt = enumerator.Current;

                if (evt.TryPickStart(out var startEvent))
                {
                    inputTokens = startEvent.Message.Usage.InputTokens;
                    outputTokens = startEvent.Message.Usage.OutputTokens;
                    cacheReadTokens = startEvent.Message.Usage.CacheReadInputTokens ?? 0;
                    cacheCreationTokens = startEvent.Message.Usage.CacheCreationInputTokens ?? 0;
                    yield return new LLMStreamEvent(null, null, null, Usage: Snapshot());
                    continue;
                }

                if (evt.TryPickContentBlockDelta(out var deltaEvent))
                {
                    if (deltaEvent.Delta.TryPickText(out var textDelta))
                    {
                        if (responseBlocks.TryGetValue(deltaEvent.Index, out var textBlock))
                            textBlock.Content.Append(textDelta.Text);
                        yield return new LLMStreamEvent(textDelta.Text, null, null);
                    }
                    else if (deltaEvent.Delta.TryPickThinking(out var thinkingDelta))
                    {
                        if (responseBlocks.TryGetValue(deltaEvent.Index, out var thinkingBlock))
                            thinkingBlock.Content.Append(thinkingDelta.Thinking);
                    }
                    else if (deltaEvent.Delta.TryPickSignature(out var signatureDelta))
                    {
                        if (responseBlocks.TryGetValue(deltaEvent.Index, out var signedBlock))
                            signedBlock.Signature += signatureDelta.Signature;
                    }
                    else if (deltaEvent.Delta.TryPickInputJson(out var inputJsonDelta))
                    {
                        if (pendingToolBlocks.TryGetValue(deltaEvent.Index, out var pending))
                        {
                            pending.Json.Append(inputJsonDelta.PartialJson);
                        }
                    }
                    continue;
                }

                if (evt.TryPickContentBlockStart(out var blockStartEvent))
                {
                    var started = blockStartEvent.ContentBlock;
                    if (started.TryPickText(out var startedText))
                        responseBlocks[blockStartEvent.Index] = new ResponseBlock(ResponseBlockKind.Text, startedText.Text);
                    else if (started.TryPickThinking(out var startedThinking))
                        responseBlocks[blockStartEvent.Index] = new ResponseBlock(ResponseBlockKind.Thinking, startedThinking.Thinking)
                        {
                            Signature = startedThinking.Signature,
                        };
                    else if (started.TryPickRedactedThinking(out var redacted))
                        responseBlocks[blockStartEvent.Index] = new ResponseBlock(ResponseBlockKind.RedactedThinking, redacted.Data);

                    if (started.TryPickToolUse(out var toolUseBlock))
                    {
                        pendingToolBlocks[blockStartEvent.Index] = (
                            toolUseBlock.ID,
                            toolUseBlock.Name,
                            new System.Text.StringBuilder());
                    }
                    continue;
                }

                if (evt.TryPickContentBlockStop(out var blockStopEvent))
                {
                    if (pendingToolBlocks.Remove(blockStopEvent.Index, out var completed))
                    {
                        // "{}" so JsonDocument.Parse won't fail on zero-arg tools.
                        var jsonArgs = completed.Json.Length > 0 ? completed.Json.ToString() : "{}";
                        var call = new LLMToolCall(completed.Id, completed.Name, jsonArgs);
                        responseBlocks[blockStopEvent.Index] = new ResponseBlock(ResponseBlockKind.ToolUse, "") { ToolCall = call };
                        yield return new LLMStreamEvent(null, call, null);
                    }
                    continue;
                }

                if (evt.TryPickDelta(out var messageDeltaEvent))
                {
                    // Usage here is cumulative.
                    inputTokens = messageDeltaEvent.Usage.InputTokens ?? inputTokens;
                    outputTokens = messageDeltaEvent.Usage.OutputTokens;
                    cacheReadTokens = messageDeltaEvent.Usage.CacheReadInputTokens ?? cacheReadTokens;
                    cacheCreationTokens = messageDeltaEvent.Usage.CacheCreationInputTokens ?? cacheCreationTokens;

                    var sr = messageDeltaEvent.Delta.StopReason;
                    if (sr is not null)
                    {
                        stopReason = sr.Raw();
                    }
                    yield return new LLMStreamEvent(null, null, null, Usage: Snapshot());
                    continue;
                }

                if (evt.TryPickStop(out _))
                {
                    streamCompleted = true;
                    yield return new LLMStreamEvent(
                        null,
                        null,
                        Snapshot(stopReason),
                        AssistantContent: [.. responseBlocks.Values.Select(b => b.ToContentBlock())]);
                }
            }
        }
        finally
        {
            await enumerator.DisposeAsync().ConfigureAwait(false);
        }

        if (!streamCompleted)
        {
            if (failure is null)
                _logger.LogError("Anthropic stream ended before message_stop; preserving known usage in an error finalizer.");
            yield return new LLMStreamEvent(
                null,
                null,
                Snapshot("error"),
                Failure: failure ?? new LLMFailure(OutOfCredit: false, "stream_incomplete"));
        }
    }

    public async Task<int> CountTokensAsync(
        string model, string text, CancellationToken cancellationToken = default)
    {
        // Counted as the cached System block, the way it is sent. count_tokens needs a non-empty messages array, so a
        // placeholder rides along: hence ≈, not exact.
        var request = new MessageCountTokensParams
        {
            Model = model,
            System = new List<TextBlockParam> { new(text) },
            Messages = new List<MessageParam>
            {
                new UserMessageParam(new List<ContentBlockParam> { new(new TextBlockParam(".")) }),
            },
        };

        var result = await ReadAsync(() => _sdk.Messages.CountTokens(request, cancellationToken: cancellationToken))
            .ConfigureAwait(false);
        return ClampToInt(result.InputTokens);
    }

    private static async Task<T> ReadAsync<T>(Func<Task<T>> read)
    {
        try
        {
            return await read().ConfigureAwait(false);
        }
        catch (AnthropicServiceException ex)
        {
            throw new HttpRequestException(ex.Message, ex);
        }
        catch (AnthropicIOException ex)
        {
            throw new IOException(ex.InnerException?.Message ?? ex.Message, ex);
        }
    }

    /// <summary>A short code, never the message: provider messages can quote the prompt.</summary>
    private static LLMFailure Classify(Exception ex)
    {
        if (ex is AnthropicApiException { StatusCode: HttpStatusCode.PaymentRequired })
            return new LLMFailure(OutOfCredit: true, BillingError);
        // Anthropic also reports an empty balance as a 400 invalid_request_error; only its message tells them apart.
        if (ex is AnthropicApiException { StatusCode: HttpStatusCode.BadRequest } bad
            && bad.Message.Contains("credit balance is too low", StringComparison.OrdinalIgnoreCase))
            return new LLMFailure(OutOfCredit: true, BillingError);
        if (ex is AnthropicServiceException { Type: { } type } && type.Raw() is { Length: > 0 } raw)
            return new LLMFailure(OutOfCredit: string.Equals(raw, BillingError, StringComparison.Ordinal), raw);
        return new LLMFailure(OutOfCredit: false, ex.GetType().Name);
    }

    // A property set to null is sent as JSON null, so each one is set only when it has a value.
    private static OutputConfig? BuildOutputConfig(LLMRequest request) => (request.Effort, request.JsonOutputSchema) switch
    {
        (null, null) => null,
        ({ } effort, null) => new OutputConfig { Effort = MapEffort(effort) },
        (null, { } schema) => new OutputConfig { Format = new JsonOutputFormat { Schema = ParseObject(schema) } },
        ({ } effort, { } schema) => new OutputConfig
        {
            Effort = MapEffort(effort),
            Format = new JsonOutputFormat { Schema = ParseObject(schema) },
        },
    };

    private static Effort MapEffort(string effort) => effort switch
    {
        "low" => Effort.Low,
        "medium" => Effort.Medium,
        "high" => Effort.High,
        "xhigh" => Effort.Xhigh,
        "max" => Effort.Max,
        _ => throw new ArgumentOutOfRangeException(nameof(effort), effort, "Unknown effort level"),
    };

    private static Dictionary<string, JsonElement> ParseObject(string json) =>
        JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json)
        ?? new Dictionary<string, JsonElement>(StringComparer.Ordinal);

    private const string BillingError = "billing_error";

    private static int ClampToInt(long value) => value > int.MaxValue ? int.MaxValue : (int)value;

    private static List<MessageParam> MapMessages(IReadOnlyList<LLMMessage> messages)
    {
        var result = new List<MessageParam>(messages.Count);

        foreach (var msg in messages)
        {
            var contentBlocks = new List<ContentBlockParam>();

            if (msg.AssistantContent is not null)
            {
                contentBlocks.AddRange(msg.AssistantContent.Select(MapAssistantBlock));
            }
            else if (msg.Text is not null)
            {
                contentBlocks.Add(new ContentBlockParam(new TextBlockParam(msg.Text)));
            }

            if (msg.AssistantContent is null && msg.ToolCalls is not null)
            {
                foreach (var tc in msg.ToolCalls)
                {
                    contentBlocks.Add(MapToolUse(tc));
                }
            }

            if (msg.ToolResults is not null)
            {
                foreach (var tr in msg.ToolResults)
                {
                    contentBlocks.Add(new ContentBlockParam(
                        new ToolResultBlockParam(tr.ToolCallId)
                        {
                            Content = (ToolResultBlockParamContent)tr.Content,
                            IsError = tr.IsError,
                        }));
                }
            }

            result.Add(string.Equals(msg.Role, "assistant", StringComparison.OrdinalIgnoreCase)
                ? new AssistantMessageParam(contentBlocks)
                : new UserMessageParam(contentBlocks));
        }

        return result;
    }

    private static ContentBlockParam MapAssistantBlock(LLMContentBlock block) => block switch
    {
        LLMTextBlock t => new ContentBlockParam(new TextBlockParam(t.Text)),
        LLMThinkingBlock t => new ContentBlockParam(new ThinkingBlockParam { Thinking = t.Thinking, Signature = t.Signature }),
        LLMRedactedThinkingBlock r => new ContentBlockParam(new RedactedThinkingBlockParam { Data = r.Data }),
        LLMToolUseBlock u => MapToolUse(u.Call),
        _ => throw new ArgumentOutOfRangeException(nameof(block), block.GetType().Name, "Unknown assistant block"),
    };

    private static ContentBlockParam MapToolUse(LLMToolCall call)
    {
        var input = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(call.JsonArguments)
                    ?? new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        return new ContentBlockParam(new ToolUseBlockParam { ID = call.Id, Name = call.Name, Input = input });
    }

    private enum ResponseBlockKind { Text, Thinking, RedactedThinking, ToolUse }

    private sealed class ResponseBlock(ResponseBlockKind kind, string initial)
    {
        public System.Text.StringBuilder Content { get; } = new(initial);
        public string Signature { get; set; } = "";
        public LLMToolCall? ToolCall { get; init; }

        public LLMContentBlock ToContentBlock() => kind switch
        {
            ResponseBlockKind.Text => new LLMTextBlock(Content.ToString()),
            ResponseBlockKind.Thinking => new LLMThinkingBlock(Content.ToString(), Signature),
            ResponseBlockKind.RedactedThinking => new LLMRedactedThinkingBlock(Content.ToString()),
            _ => new LLMToolUseBlock(ToolCall!),
        };
    }
}
