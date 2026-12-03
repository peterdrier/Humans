using AwesomeAssertions;
using Humans.Backdoor.Controllers;
using Humans.Backdoor.Models;
using Humans.Backdoor.Services;
using Humans.Users.Contracts;
using Humans.Base.Authorization;
using Humans.Base.Constants;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.Extensions.Localization;
using NodaTime;
using System.Security.Claims;
using NSubstitute;

namespace Humans.Backdoor.Tests.Controllers;

/// <summary>
/// The section's one page, at <c>/Backdoor</c>: page admission and service-provided key status.
/// </summary>
public class BackdoorControllerTests
{
    private readonly IBackdoorApiKeyService _keys = Substitute.For<IBackdoorApiKeyService>();
    private readonly IUserService _users = Substitute.For<IUserService>();
    private readonly IAuthorizationService _auth = Substitute.For<IAuthorizationService>();
    private readonly BackdoorController _sut;

    private readonly Guid _activeAdmin = Guid.NewGuid();
    private readonly Guid _suspendedAdmin = Guid.NewGuid();

    public BackdoorControllerTests()
    {
        _keys.ListAsync(Arg.Any<ClaimsPrincipal>(), Arg.Any<CancellationToken>()).Returns([]);
        _keys.GetOwnerCandidatesAsync(Arg.Any<CancellationToken>()).Returns([_activeAdmin]);
        _users.GetUserInfosAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(new ValueTask<IReadOnlyDictionary<Guid, UserInfo>>(
                new Dictionary<Guid, UserInfo>
                {
                    [_activeAdmin] = Info(_activeAdmin, UserState.Active),
                    [_suspendedAdmin] = Info(_suspendedAdmin, UserState.AdminSuspended),
                }));

        _users.GetUserInfoAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(ci => new ValueTask<UserInfo?>(Info(ci.Arg<Guid>(), UserState.Active)));

        _sut = new BackdoorController(_keys, Substitute.For<IBackdoorConnectionService>(), _users, _auth, Substitute.For<IStringLocalizer<BackdoorResource>>())
        {
            TempData = new TempDataDictionary(
                new DefaultHttpContext(), Substitute.For<ITempDataProvider>()),
        };
        SignIn(_activeAdmin, RoleNames.Admin);
    }

    [HumansFact]
    public async Task Index_NoScope_IsTurnedAway()
    {
        var me = Guid.NewGuid();
        SignIn(me);
        _keys.MayConnectAsync(me, Arg.Any<CancellationToken>()).Returns(false);

        var result = await _sut.Index(Xunit.TestContext.Current.CancellationToken);

        result.Should().BeOfType<ForbidResult>();
    }

    [HumansFact]
    public async Task Index_MemberWithoutKeyScope_HidesKeys()
    {
        var me = Guid.NewGuid();
        SignIn(me);
        _keys.MayConnectAsync(me, Arg.Any<CancellationToken>()).Returns(true);
        _keys.IsEligibleAsync(me, Arg.Any<CancellationToken>()).Returns(false);

        var result = await _sut.Index(Xunit.TestContext.Current.CancellationToken);

        result.Should().BeOfType<ViewResult>().Which.Model.Should()
            .BeOfType<BackdoorKeysViewModel>().Which.ShowsKeys.Should().BeFalse();
    }

    private void SignIn(Guid userId, params string[] roles)
    {
        Allow(PolicyNames.AdminOnly, roles.Contains(RoleNames.Admin));
        Allow(PolicyNames.BoardOrAdmin, roles.Contains(RoleNames.Admin) || roles.Contains(RoleNames.Board));
        _sut.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity(
                    [new Claim(ClaimTypes.NameIdentifier, userId.ToString()),
                        .. roles.Select(r => new Claim(ClaimTypes.Role, r))],
                    "test")),
            },
        };
    }

    private void Allow(string policy, bool allowed) =>
        _auth.AuthorizeAsync(Arg.Any<ClaimsPrincipal>(), Arg.Any<object?>(), policy)
            .Returns(allowed ? AuthorizationResult.Success() : AuthorizationResult.Failed());

    [HumansFact]
    public async Task Index_OwnerNoLongerEligible_ListsKeyUnusable()
    {
        var goodKey = Guid.NewGuid();
        var strandedKey = Guid.NewGuid();
        _keys.ListAsync(Arg.Any<ClaimsPrincipal>(), Arg.Any<CancellationToken>()).Returns([
            Row(goodKey, _activeAdmin, ownerEligible: true),
            Row(strandedKey, _suspendedAdmin, ownerEligible: false),
        ]);

        var model = await IndexModelAsync();

        // Neither row is revoked, but the service flags the suspended owner's key as one
        // ResolveOwnerAsync refuses — the page has to say so rather than badge it green.
        model.Keys.Single(k => k.Id == goodKey).IsUsable.Should().BeTrue();
        var stranded = model.Keys.Single(k => k.Id == strandedKey);
        stranded.IsRevoked.Should().BeFalse();
        stranded.IsUsable.Should().BeFalse();
    }

    private async Task<BackdoorKeysViewModel> IndexModelAsync()
    {
        var result = await _sut.Index(Xunit.TestContext.Current.CancellationToken);

        return result.Should().BeOfType<ViewResult>()
            .Which.Model.Should().BeOfType<BackdoorKeysViewModel>().Subject;
    }

    private static BackdoorKeyRow Row(Guid id, Guid ownerId, bool ownerEligible) => new(
        id, ownerId, "laptop", "hum_abcd", Instant.FromUnixTimeSeconds(0), null, null, null, ownerEligible, false, true);

    private static UserInfo Info(Guid id, UserState state) => UserInfo.Create(
        new User { Id = id, State = state, PreferredLanguage = "en" },
        [], [], profile: null);
}
