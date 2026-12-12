using AwesomeAssertions;
using Humans.Base.Authorization;

namespace Humans.Consent.Tests.Services;

public sealed class ConsentCallerTests
{
    [HumansFact]
    public async Task RequireBoardOrAdmin_PlainMember_IsDenied()
    {
        var caller = TestConsentCaller.Create(new FakeCurrentUserContext().AsUser(Guid.NewGuid()), () => false);

        var act = () => caller.RequireBoardOrAdminAsync();

        await act.Should().ThrowAsync<AccessDeniedException>();
    }

    [HumansFact]
    public async Task RequireBoardOrAdmin_SystemCaller_IsDenied()
    {
        var caller = TestConsentCaller.Create(new FakeCurrentUserContext().AsSystem("job"));

        var act = () => caller.RequireBoardOrAdminAsync();

        await act.Should().ThrowAsync<AccessDeniedException>();
    }
}
