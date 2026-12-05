using AwesomeAssertions;
using Humans.Audit.Contracts;
using Humans.Users.Data.Repositories;
using Humans.Users.Domain;
using Humans.Users.Helpers;
using Humans.Users.Services;
using Humans.Users.Tests.Infrastructure;
using NodaTime;
using NSubstitute;

namespace Humans.Users.Tests.Services;

public sealed class ErasedAddressServiceTests : ServiceTestHarness
{
    private readonly ErasedAddressService _service;

    public ErasedAddressServiceTests() =>
        _service = new ErasedAddressService(new UserRepository(DbFactory, Clock), AuditLog);

    [HumansFact]
    public async Task RemoveAsync_Listed_AuditsWithoutTheAddress()
    {
        var ct = Xunit.TestContext.Current.CancellationToken;
        Db.ErasedAddresses.Add(new ErasedAddress
        {
            Fingerprint = ErasedAddressFingerprint.Compute("back@example.com"),
            ErasedOn = new LocalDate(2026, 12, 20),
        });
        await Db.SaveChangesAsync(ct);
        var admin = Guid.NewGuid();

        (await _service.RemoveAsync("Back@Example.com", admin, ct)).Should().BeTrue();

        (await _service.IsErasedAsync("back@example.com", ct)).Should().BeFalse();
        await AuditLog.Received(1).LogAsync(UsersAuditActions.ErasedAddressRemoved, ErasedAddressService.AuditSubjectType,
            Arg.Any<Guid>(), Arg.Is<string>(d => !d.Contains("back", StringComparison.OrdinalIgnoreCase)), admin);
    }

    [HumansFact]
    public async Task RemoveAsync_NotListed_ReturnsFalse()
    {
        (await _service.RemoveAsync("never@example.com", Guid.NewGuid(), Xunit.TestContext.Current.CancellationToken))
            .Should().BeFalse();
        AuditLog.ReceivedCalls().Should().BeEmpty();
    }
}
