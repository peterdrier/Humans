using Humans.Email.Contracts;
using Humans.Email.Services;

namespace Humans.Email.Models;

internal sealed record EmailOutboxViewModel(
    EmailOutboxStats Stats,
    int OutboxBatchSize,
    IReadOnlyList<DailySendCountRow> DailyCounts,
    IReadOnlyList<TemplateSendCountRow> TopTemplates);

internal sealed class EmailPreviewViewModel
{
    public Dictionary<string, List<EmailPreviewSample>> Previews { get; set; } = new(StringComparer.Ordinal);
    public string FromAddress { get; set; } = string.Empty;
}
