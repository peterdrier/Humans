namespace Humans.Tickets.Models;

// View-only states with no domain enum, so <status-badge> picks their colour from EnumBadgeMap.

internal enum OnsiteState
{
    Onsite,
}

internal enum OrderMatchState
{
    Matched,
    Unmatched,
}

internal enum TicketHoldingState
{
    HasTicket,
    NoTicket,
}

internal enum PlatformSettingState
{
    Set,
    Missing,
}

internal enum PlatformConnectionState
{
    Configured,
    NotConfigured,
}

internal enum SaleCancellationState
{
    Cancelled,
}

internal enum ReconBalanceState
{
    Balanced,
    OutOfBalance,
}

internal enum ResaleHoldState
{
    Stuck,
}
