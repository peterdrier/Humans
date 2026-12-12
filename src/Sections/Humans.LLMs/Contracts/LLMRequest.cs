namespace Humans.LLMs.Contracts;

/// <summary>
/// One call to a model. <c>Caller</c> names the calling feature as <c>/LLMs</c> lists it, e.g. <c>Agent</c>. A null
/// <c>Model</c> uses the default model and effort set on <c>/LLMs</c>. <c>Effort</c> (<c>low</c> to <c>max</c>) is sent only
/// to a model that accepts it; null on the default model uses the default effort, null on any other model sends none.
/// <c>JsonOutputSchema</c>, when set, makes the model answer
/// with one JSON object matching that schema, as the text of the response.
/// <c>DisallowToolUse</c> is sent as tool_choice "none" so the model must answer in text from the tool results already
/// in Messages; tools stay defined because the API rejects a history with tool_use blocks and no tool definitions.
/// </summary>
public sealed record LLMRequest(
    string Caller,
    string? Model,
    string SystemCacheablePrefix,
    IReadOnlyList<LLMMessage> Messages,
    IReadOnlyList<LLMToolDefinition> Tools,
    int MaxOutputTokens,
    bool DisallowToolUse = false,
    string? JsonOutputSchema = null,
    string? Effort = null);

/// <summary>
/// One turn sent to the model; <c>Role</c> is <c>user</c>, <c>assistant</c> or <c>tool</c>. <c>AssistantContent</c>,
/// when set, is sent instead of Text and ToolCalls: models that think require an assistant tool-use turn to come back
/// exactly as produced, thinking blocks and their order included.
/// </summary>
public sealed record LLMMessage(
    string Role,
    string? Text,
    IReadOnlyList<LLMToolCall>? ToolCalls,
    IReadOnlyList<LLMToolResult>? ToolResults,
    IReadOnlyList<LLMContentBlock>? AssistantContent = null);

public sealed record LLMToolDefinition(string Name, string Description, string JsonSchema);

public sealed record LLMToolCall(string Id, string Name, string JsonArguments);

public sealed record LLMToolResult(string ToolCallId, string Content, bool IsError);

/// <summary>One block of an assistant response, kept so the turn can be replayed unchanged.</summary>
public abstract record LLMContentBlock;

public sealed record LLMTextBlock(string Text) : LLMContentBlock;

public sealed record LLMThinkingBlock(string Thinking, string Signature) : LLMContentBlock;

public sealed record LLMRedactedThinkingBlock(string Data) : LLMContentBlock;

public sealed record LLMToolUseBlock(LLMToolCall Call) : LLMContentBlock;

/// <summary>
/// One chunk of a streamed response: a text delta, a completed tool call, a cumulative <c>Usage</c> snapshot, or the
/// <c>Final</c> event that ends the stream. <c>AssistantContent</c> (the blocks in order, for replay) and
/// <c>Failure</c> ride on the final event.
/// </summary>
public sealed record LLMStreamEvent(
    string? TextDelta,
    LLMToolCall? ToolCall,
    LLMUsage? Final,
    LLMUsage? Usage = null,
    IReadOnlyList<LLMContentBlock>? AssistantContent = null,
    LLMFailure? Failure = null);

/// <summary>Token counts, cumulative within one call, with the resolved model id. <c>StopReason</c> is the provider's, or <c>error</c>.</summary>
public sealed record LLMUsage(
    int InputTokens,
    int OutputTokens,
    int CacheReadTokens,
    int CacheCreationTokens,
    string? StopReason,
    string? Model = null);

/// <summary>
/// Why a call failed, as a short code, never the provider's message. <c>OutOfCredit</c>: the provider refused the call
/// for billing.
/// </summary>
public sealed record LLMFailure(bool OutOfCredit, string Reason);
