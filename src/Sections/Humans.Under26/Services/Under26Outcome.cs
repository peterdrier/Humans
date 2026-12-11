namespace Humans.Under26.Services;

/// <summary>What a finished check means for the person; each has its own message.</summary>
internal enum Under26Outcome
{
    Qualified,
    /// <summary>Under 18 on the event's first day.</summary>
    TooYoung,
    /// <summary>26 or older today.</summary>
    TooOld,
    NameMismatch,
    /// <summary>Didit has not finished, or is reviewing by hand.</summary>
    Pending,
    /// <summary>Didit declined the document or selfie, the check was abandoned, or it read no birth date.</summary>
    CheckFailed,
    /// <summary>The session was started for another account.</summary>
    NotYours,
    /// <summary>No open under-26 program for an event, so nothing can be granted.</summary>
    Unavailable,
}
