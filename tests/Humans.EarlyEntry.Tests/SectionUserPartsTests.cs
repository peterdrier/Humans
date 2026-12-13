using AwesomeAssertions;
using Humans.Base.Interfaces;

namespace Humans.EarlyEntry.Tests;

public sealed class SectionUserPartsTests
{
    [HumansFact]
    public void Parts_Section_ContributesProfileSidebarCard()
    {
        IUserPart contribution = new Section();

        contribution.Parts().Select(p => (p.Slot, p.Component.Name)).Should().BeEquivalentTo(
        [
            (UserPartSlots.ProfileSidebar, "EarlyEntryCardViewComponent"),
        ]);
    }
}
