using AwesomeAssertions;
using Humans.Rideshare.Services;
using Humans.Rideshare.Tests.Infrastructure;
using Humans.Users.Contracts;
using Microsoft.EntityFrameworkCore;
using NSubstitute;

namespace Humans.Rideshare.Tests.Services;

public sealed class RideshareWorkTests : RideshareTestHarness
{
    [HumansFact]
    public async Task CancelOffer_PendingInterest_ResolvesPrompt()
    {
        var driver = ActiveUser();
        var trip = await SeedTripAsync(driver);
        var interest = await SeedInterestAsync(ActiveUser(), trip.Id);
        var service = NewService();
        await service.As(Caller, driver).CancelOfferAsync(trip.Id);

        (await service.GetMetersAsync(driver)).Should().BeEmpty();
        await NotificationResolve.Received(1).ResolveBySourceKeyAsync(RideshareNotificationSources.RideshareInterestReceived,
            RideshareService.InterestSourceKey(interest.Id), driver, CancellationToken.None);
    }

    [HumansFact]
    public async Task DeclineInterest_Pending_ResolvesPrompt()
    {
        var driver = ActiveUser();
        var trip = await SeedTripAsync(driver);
        var interest = await SeedInterestAsync(ActiveUser(), trip.Id);
        var service = NewService();
        await service.As(Caller, driver).DeclineInterestAsync(interest.Id);

        (await service.GetMetersAsync(driver)).Should().BeEmpty();
        await NotificationResolve.Received(1).ResolveBySourceKeyAsync(RideshareNotificationSources.RideshareInterestReceived,
            RideshareService.InterestSourceKey(interest.Id), driver, CancellationToken.None);
    }

    private Guid ActiveUser()
    {
        var id = SeedUser();
        Users.GetUserInfoAsync(id, Arg.Any<CancellationToken>()).Returns(
            new ValueTask<UserInfo?>(UserFixtures.MakeUserInfo(id) with { State = UserState.Active }));
        return id;
    }

    [HumansFact]
    public async Task ExpressInterest_Pending_MatchesDriverWork()
    {
        var driver = ActiveUser();
        var rider = ActiveUser();
        var trip = await SeedTripAsync(driver);
        var service = NewService();
        await service.As(Caller, rider).ExpressInterestAsync(trip.Id, null, 1, null);
        await using var db = OpenContext();
        var interest = await db.Interests.SingleAsync();
        var meter = (await service.GetMetersAsync(driver)).Should().ContainSingle().Subject;
        meter.PromptKeys.Should().ContainSingle().Which.Should().Be(
            (RideshareNotificationSources.RideshareInterestReceived.Name, RideshareService.InterestSourceKey(interest.Id)));
        Notifications.ReceivedCalls().Single().GetArguments()[9].Should().Be(RideshareService.InterestSourceKey(interest.Id));
        (await service.GetMetersAsync(rider)).Should().BeEmpty();
        await service.As(Caller, driver).AcceptInterestAsync(interest.Id);
        (await service.GetMetersAsync(driver)).Should().BeEmpty();
        await NotificationResolve.Received(1).ResolveBySourceKeyAsync(RideshareNotificationSources.RideshareInterestReceived,
            RideshareService.InterestSourceKey(interest.Id), driver, CancellationToken.None);
    }

    [HumansFact]
    public async Task GetMeters_RequestAnswer_BelongsToRider()
    {
        var driver = ActiveUser();
        var rider = ActiveUser();
        var trip = await SeedTripAsync(driver);
        var request = await SeedRequestAsync(rider);
        var service = NewService();
        await service.As(Caller, driver).ExpressInterestAsync(trip.Id, request.Id, 1, null);
        (await service.GetMetersAsync(rider)).Should().ContainSingle();
        (await service.GetMetersAsync(driver)).Should().BeEmpty();
        await service.As(Caller, rider).CancelRequestAsync(request.Id);
        (await service.GetMetersAsync(rider)).Should().BeEmpty();
        NotificationResolve.ReceivedCalls().Should().ContainSingle();
    }

    [HumansFact]
    public async Task GetMeters_SuspendedOwner_HidesPrompt()
    {
        var driver = ActiveUser();
        var trip = await SeedTripAsync(driver);
        await SeedInterestAsync(ActiveUser(), trip.Id);
        Users.GetUserInfoAsync(driver, Arg.Any<CancellationToken>()).Returns(
            new ValueTask<UserInfo?>(UserFixtures.MakeUserInfo(driver) with { State = UserState.Suspended }));
        (await NewService().GetMetersAsync(driver)).Should().BeEmpty();
    }

    [HumansFact]
    public async Task WithdrawInterest_Pending_ResolvesPrompt()
    {
        var driver = ActiveUser();
        var rider = ActiveUser();
        var trip = await SeedTripAsync(driver);
        var interest = await SeedInterestAsync(rider, trip.Id);
        var service = NewService();
        await service.As(Caller, rider).WithdrawInterestAsync(interest.Id);
        (await service.GetMetersAsync(driver)).Should().BeEmpty();
        await NotificationResolve.Received(1).ResolveBySourceKeyAsync(RideshareNotificationSources.RideshareInterestReceived,
            RideshareService.InterestSourceKey(interest.Id), rider, CancellationToken.None);
    }
}
