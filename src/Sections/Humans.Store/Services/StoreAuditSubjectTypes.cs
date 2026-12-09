namespace Humans.Store.Services;

/// <summary>
/// Persisted strings, matched by exact equality when the audit log is read back: a contract with existing rows. Never
/// derive them from <c>nameof</c>, or a type rename orphans those rows.
/// </summary>
internal static class StoreAuditSubjectTypes
{
    public const string Product = "StoreProduct";
    public const string Order = "StoreOrder";
    public const string OrderLine = "StoreOrderLine";
    public const string Payment = "StorePayment";
    public const string Invoice = "StoreInvoice";
    public const string Settings = "StoreSettings";

    /// <summary>The whole Store, for an action over many orders at once.</summary>
    public const string Store = "Store";
}
