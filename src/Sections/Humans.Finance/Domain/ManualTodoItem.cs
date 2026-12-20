using NodaTime;

namespace Humans.Finance.Domain;

/// <summary>A line a finance admin adds to <c>/Finance/ToDo</c> by hand. Holds no user id: who added or ticked it is in
/// the audit log.</summary>
internal sealed class ManualTodoItem
{
    public Guid Id { get; init; }
    public string Text { get; init; } = "";
    /// <summary>Euros; null when the admin gave none.</summary>
    public decimal? Amount { get; init; }
    public Instant CreatedAt { get; init; }
    /// <summary>Null while open.</summary>
    public Instant? DoneAt { get; set; }
}
