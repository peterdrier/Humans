using AwesomeAssertions;

using NodaTime;

using Humans.Governance.Models;

namespace Humans.Governance.Tests.Models;

public class AssemblyVoteDraftFormViewModelTests
{
    [HumansFact]
    public void ToDraft_EmptyCandidateLine_IsDropped()
    {
        var form = new AssemblyVoteDraftFormViewModel
        {
            ItemType = AgendaItemType.Election,
            Options =
            [
                new() { Label = new(StringComparer.Ordinal) { ["en"] = "Alice" } },
                new() { Label = new(StringComparer.Ordinal) { ["en"] = " " } },
                new() { Label = new(StringComparer.Ordinal) { ["en"] = "Bob" } },
            ],
        };

        var draft = form.ToDraft(DateTimeZone.Utc);

        draft.Options.Select(o => (o.Label["en"], o.Order)).Should().Equal(("Alice", 0), ("Bob", 1));
    }
}
