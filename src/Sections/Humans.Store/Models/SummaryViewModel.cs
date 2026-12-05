using Humans.Settings.Contracts;
using Humans.Store.Contracts;

namespace Humans.Store.Models;

internal sealed record SummaryViewModel(SummaryDto Summary, IReadOnlyList<EventSettingsInfo> Events);
