using Humans.Notifications.Contracts;
using Humans.Notifications.Services;

namespace Humans.Notifications.Models;

internal sealed record NotificationInboxViewModel(
    IReadOnlyList<NotificationRowDto> Rows,
    IReadOnlyList<NotificationMeter> Meters,
    int UnreadCount,
    int WorkCount,
    bool Incomplete,
    string ActiveTab,
    string? SearchTerm);

internal sealed record NotificationBadgeViewModel(int Count, bool Incomplete);
