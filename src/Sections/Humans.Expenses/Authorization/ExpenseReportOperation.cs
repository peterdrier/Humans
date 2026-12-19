namespace Humans.Expenses.Authorization;

internal enum ExpenseReportOperation
{
    View,
    Edit,
    Submit,
    Withdraw,
    Endorse,
    CoordinatorReject,
    Approve,
    FinanceReject,
    /// <summary>Finance-admin only, and only after approval.</summary>
    RequeueHoldedPush,
    /// <summary>Whoever may Endorse or Approve, while the report awaits them.</summary>
    DeclineLine,
    /// <summary>The submitter at any status (it is their own profile), or a finance admin while Edit is open.</summary>
    SetIban,
    /// <summary>The line pages: the submitter at any status, read-only after submission; a finance admin while Edit is
    /// open.</summary>
    ViewLines,
    /// <summary>Admin or Finance Admin, inside their edit window (Draft, Submitted, CoordinatorEndorsed).</summary>
    AddNoReceiptLine,
}
