using AwesomeAssertions;
using Humans.Audit.Contracts;
using Humans.Auth.Contracts;
using Humans.Base.Authorization;
using Humans.Users.Contracts;
using Humans.Users.Data.Repositories;
using Humans.Users.Services;
using NSubstitute;

namespace Humans.Users.Tests.Services;

public class MedicalConditionsServiceTests
{
    private readonly IUserRepository _repo = Substitute.For<IUserRepository>();
    private readonly IUserService _userService = Substitute.For<IUserService>();
    private readonly IAuditLogService _audit = Substitute.For<IAuditLogService>();
    private readonly ISystemRoleService _roles = Substitute.For<ISystemRoleService>();
    private readonly FakeCurrentUserContext _caller = new();
    private readonly MedicalConditionsService _sut;
    private readonly Guid _actorId;

    public MedicalConditionsServiceTests()
    {
        _actorId = StubMember(null);
        _caller.AsUser(_actorId);
        _roles.IsUserBoardMemberAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns(true);
        _sut = new MedicalConditionsService(_repo, _userService, _audit, new UsersCaller(_caller, _userService, _roles));
    }

    [HumansFact]
    public async Task Reveal_TextOnFile_AuditsWithoutText()
    {
        var subjectId = StubMember("Epilepsy");

        var text = await _sut.RevealAsync(subjectId);

        text.Should().Be("Epilepsy");
        await _audit.Received(1).LogAsync(UsersAuditActions.MedicalConditionsRevealed, AuditSubjectTypes.User,
            subjectId, Arg.Is<string>(d => !d.Contains("Epilepsy")), _actorId,
            Arg.Any<Guid?>(), Arg.Any<string?>());
    }

    [HumansTheory]
    [Xunit.InlineData(null)]
    [Xunit.InlineData("")]
    public async Task Reveal_NothingOnFile_ReturnsNull(string? onFile)
    {
        var subjectId = StubMember(onFile);

        (await _sut.RevealAsync(subjectId)).Should().BeNull();

        await _audit.DidNotReceiveWithAnyArgs().LogAsync(default!, default!, default, default!, default(Guid));
    }

    [HumansFact]
    public async Task Reveal_UnknownMember_ReturnsNull()
    {
        (await _sut.RevealAsync(Guid.NewGuid())).Should().BeNull();

        await _audit.DidNotReceiveWithAnyArgs().LogAsync(default!, default!, default, default!, default(Guid));
    }

    [HumansFact]
    public async Task Reveal_MergedAwayId_AuditsSurvivor()
    {
        var survivorId = StubMember("Asthma");
        var mergedId = Guid.NewGuid();
        _userService.GetUserInfoAsync(mergedId, Arg.Any<CancellationToken>())
            .Returns(UserInfoFixtures.FromUser(new User { Id = survivorId, PreferredLanguage = "en" }));

        (await _sut.RevealAsync(mergedId)).Should().Be("Asthma");

        await _audit.Received(1).LogAsync(UsersAuditActions.MedicalConditionsRevealed, AuditSubjectTypes.User,
            survivorId, Arg.Any<string>(), _actorId, Arg.Any<Guid?>(), Arg.Any<string?>());
    }

    [HumansFact]
    public async Task Reveal_MergedAwayCaller_AuditsSurvivingActor()
    {
        var subjectId = StubMember("Epilepsy");
        var mergedActor = Guid.NewGuid();
        _userService.GetUserInfoAsync(mergedActor, Arg.Any<CancellationToken>())
            .Returns(UserInfoFixtures.FromUser(new User { Id = _actorId, PreferredLanguage = "en" }));
        _caller.AsUser(mergedActor);

        await _sut.RevealAsync(subjectId);

        await _audit.Received(1).LogAsync(UsersAuditActions.MedicalConditionsRevealed, AuditSubjectTypes.User,
            subjectId, Arg.Any<string>(), _actorId, Arg.Any<Guid?>(), Arg.Any<string?>());
    }

    [HumansFact]
    public async Task Reveal_GoneCaller_IsDeniedBeforeHealthRead()
    {
        var subjectId = StubMember("Epilepsy");
        _caller.AsUser(Guid.NewGuid());

        var reveal = () => _sut.RevealAsync(subjectId);

        await reveal.Should().ThrowAsync<AccessDeniedException>();
        await _repo.DidNotReceiveWithAnyArgs().GetByUserIdReadOnlyAsync(default);
    }

    [HumansFact]
    public async Task Reveal_NotBoardOrAdmin_IsDenied()
    {
        var subjectId = StubMember("Epilepsy");
        _roles.IsUserBoardMemberAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns(false);

        var reveal = () => _sut.RevealAsync(subjectId);

        await reveal.Should().ThrowAsync<AccessDeniedException>();
        await _audit.DidNotReceiveWithAnyArgs().LogAsync(default!, default!, default, default!, default(Guid));
    }

    private Guid StubMember(string? medical)
    {
        var id = Guid.NewGuid();
        _userService.GetUserInfoAsync(id, Arg.Any<CancellationToken>())
            .Returns(UserInfoFixtures.FromUser(new User { Id = id, PreferredLanguage = "en" }));
        _repo.GetByUserIdReadOnlyAsync(id, Arg.Any<CancellationToken>())
            .Returns(new Profile { UserId = id, MedicalConditions = medical });
        return id;
    }
}
