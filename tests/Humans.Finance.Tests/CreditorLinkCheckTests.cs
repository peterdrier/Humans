using AwesomeAssertions;
using Humans.Audit.Contracts;
using Humans.Base.Caching;
using Humans.Budget.Contracts;
using Humans.Email.Contracts;
using Humans.Expenses.Contracts;
using Humans.Finance.Contracts;
using Humans.Finance.Data;
using Humans.Finance.Domain;
using Humans.Finance.Services;
using Humans.Holded.Contracts;
using Humans.Users.Contracts;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NodaTime;
using NodaTime.Testing;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace Humans.Finance.Tests;

/// <summary>The nightly creditor link check: drift is flagged and audited once, never rebound; a healthy binding's
/// legal name and IBAN are carried to Holded through the read-merge-write update.</summary>
public sealed class CreditorLinkCheckTests
{
    private static readonly Instant Now = Instant.FromUtc(2026, 12, 1, 4, 0);
    private const string Iban = "ES9121000418450200051332";
    private const string OtherIban = "DE89370400440532013000";

    private readonly Guid _member = Guid.NewGuid();
    private readonly IFinanceRepository _repo = Substitute.For<IFinanceRepository>();
    private readonly IHoldedService _holded = TestContacts.Holded();
    private readonly IHoldedWrite _write = Substitute.For<IHoldedWrite>();
    private readonly IAuditLogService _audit = Substitute.For<IAuditLogService>();
    private readonly IAuditViewerService _auditViewer = Substitute.For<IAuditViewerService>();
    private readonly IUserService _users = Substitute.For<IUserService>();
    private readonly IPaymentDetailsManagement _paymentDetails = Substitute.For<IPaymentDetailsManagement>();

    public CreditorLinkCheckTests()
    {
        _holded.IsConfigured.Returns(true);
        _holded.SyncContactsAsync(Arg.Any<CancellationToken>()).Returns(true);
        _auditViewer.GetFilteredAsync(default, default, default, default, default, default, default)
            .ReturnsForAnyArgs(new List<AuditEntry>());
        _users.GetUserInfoAsync(_member, Arg.Any<CancellationToken>())
            .Returns(UserInfo.Create(new User { Id = _member, FirstName = "Ana", LastName = "García" }, [], [], null));
        _paymentDetails.GetIbanAsync(_member, Arg.Any<CancellationToken>()).Returns(Iban);
        Bind(_member, "c1", 40000004);
    }

    private Service MakeService() => new(
        FixedOrgTimeZone.Madrid, _repo, Substitute.For<IBudgetService>(), _holded, _write,
        Substitute.For<IExpenseHoldedBookingService>(), new FakeClock(Now), _audit, _auditViewer, _users,
        Substitute.For<IEmailService>(), TestFinanceEmails.Create(), Options.Create(new SepaOptions()),
        new TrackedCache<string, Dictionary<string, int>>(
            "Finance.SepaStuckBankLines", warmOnStartup: false, NullLogger<Service>.Instance),
        _paymentDetails, TestFinanceCaller.Create(new()), NullLogger<Service>.Instance);

    private readonly List<HoldedCreditorContact> _bindings = [];

    private void Bind(Guid userId, string contactId, int? accountNum)
    {
        _bindings.Add(new HoldedCreditorContact
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            HoldedContactId = contactId,
            SupplierAccountNum = accountNum,
            Source = CreditorContactSource.Auto,
            CreatedAt = Now,
            UpdatedAt = Now,
        });
        _repo.GetCreditorContactsAsync(Arg.Any<CancellationToken>()).Returns(_bindings.ToList());
    }

    private void Contacts(params HoldedContactDto[] contacts) =>
        _holded.GetContactsAsync(Arg.Any<CancellationToken>()).Returns(TestContacts.Synced(contacts));

    private static HoldedContactDto Contact(string id, int? num, string? name = "Ana García", string? iban = Iban) =>
        new() { Id = id, SupplierAccountNum = num, Name = name, Iban = iban };

    private Task NoContactUpdateAsync() =>
        _write.DidNotReceiveWithAnyArgs().UpdateContactIdentityAsync(default!, default, default, default, default);

    [HumansFact]
    public async Task CheckCreditorLinks_ContactOnOtherAccount_FlagsWithoutRebind()
    {
        Contacts(Contact("c1", 40000060, name: "Someone Else"));

        var result = await MakeService().CheckCreditorLinksAsync();

        result.Drifted.Should().Be(1);
        await _repo.DidNotReceiveWithAnyArgs().UpsertCreditorContactAsync(default!, default, default);
        await NoContactUpdateAsync();
        await _audit.Received(1).LogAsync(FinanceAuditActions.HoldedCreditorDriftDetected, "HoldedCreditorAccount",
            _member, Arg.Is<string>(d => d.Contains("40000060") && d.Contains("40000004") && d.Contains("c1")),
            Service.CreditorLinkCheckJobName, _member, nameof(User));
    }

    [HumansFact]
    public async Task CheckCreditorLinks_ContactGone_FlagsDrift()
    {
        Contacts();

        var result = await MakeService().CheckCreditorLinksAsync();

        result.Drifted.Should().Be(1);
        await _audit.Received(1).LogAsync(FinanceAuditActions.HoldedCreditorDriftDetected, "HoldedCreditorAccount",
            _member, Arg.Is<string>(d => d.Contains("gone") && d.Contains("40000004")),
            Service.CreditorLinkCheckJobName, _member, nameof(User));
        await NoContactUpdateAsync();
    }

    [HumansFact]
    public async Task CheckCreditorLinks_RepeatedDrift_AuditsOnce()
    {
        Contacts(Contact("c1", 40000060));
        string? description = null;
        _audit.LogAsync(FinanceAuditActions.HoldedCreditorDriftDetected, Arg.Any<string>(), Arg.Any<Guid>(),
                Arg.Do<string>(d => description = d), Arg.Any<string>(), Arg.Any<Guid?>(), Arg.Any<string?>())
            .Returns(Task.CompletedTask);
        await MakeService().CheckCreditorLinksAsync();
        _auditViewer.GetFilteredAsync("HoldedCreditorAccount", _member, null,
                Arg.Is<IReadOnlyList<string>>(a => a.SequenceEqual(new[] { "HoldedCreditorDriftDetected" })), 1,
                Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .Returns(new List<AuditEntry> { Entry(description!) });

        await MakeService().CheckCreditorLinksAsync();

        await _audit.Received(1).LogAsync(FinanceAuditActions.HoldedCreditorDriftDetected, Arg.Any<string>(),
            Arg.Any<Guid>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<Guid?>(), Arg.Any<string?>());
    }

    private AuditEntry Entry(string description) => new(
        Guid.NewGuid(), Now, FinanceAuditActions.HoldedCreditorDriftDetected, null, null, "HoldedCreditorAccount",
        _member, _member, null, null, null, null, _member, nameof(User), description);

    [HumansFact]
    public async Task CheckCreditorLinks_IdentityChanged_UpdatesHolded()
    {
        Contacts(Contact("c1", 40000004, name: "Ana Old", iban: OtherIban));

        var result = await MakeService().CheckCreditorLinksAsync();

        result.Updated.Should().Be(1);
        await _write.Received(1).UpdateContactIdentityAsync("c1", 40000004, "Ana García", Iban, CancellationToken.None);
        await _audit.Received(1).LogAsync(FinanceAuditActions.HoldedCreditorContactUpdated, "HoldedCreditorAccount",
            _member,
            Arg.Is<string>(d => d.Contains("Ana Old") && d.Contains("Ana García") && !d.Contains(Iban) && !d.Contains(OtherIban)),
            Service.CreditorLinkCheckJobName, _member, nameof(User));
        await _repo.DidNotReceiveWithAnyArgs().UpsertCreditorContactAsync(default!, default, default);
    }

    [HumansFact]
    public async Task CheckCreditorLinks_IdentityUnchanged_WritesNothing()
    {
        // Spacing and case are not a change: Holded shows the IBAN grouped, Humans stores it compact.
        Contacts(Contact("c1", 40000004, name: " Ana  García ", iban: "es91 2100 0418 4502 0005 1332"));

        var result = await MakeService().CheckCreditorLinksAsync();

        result.Should().Be(new Models.CreditorLinkCheckResult(1, 0, 0, 0));
        await NoContactUpdateAsync();
        await _audit.DidNotReceiveWithAnyArgs().LogAsync(default!, default!, default, default!, default(string)!);
    }

    [HumansFact]
    public async Task CheckCreditorLinks_NoIbanInHumans_LeavesHoldedIban()
    {
        _paymentDetails.GetIbanAsync(_member, Arg.Any<CancellationToken>()).Returns((string?)null);
        Contacts(Contact("c1", 40000004, name: "Ana Old", iban: OtherIban));

        await MakeService().CheckCreditorLinksAsync();

        await _write.Received(1).UpdateContactIdentityAsync("c1", 40000004, "Ana García", null, CancellationToken.None);
    }

    [HumansFact]
    public async Task CheckCreditorLinks_SharedContact_IsNotUpdated()
    {
        var other = Guid.NewGuid();
        Bind(other, "c1", 40000004);
        Contacts(Contact("c1", 40000004, name: "Ana Old"));

        await MakeService().CheckCreditorLinksAsync();

        await NoContactUpdateAsync();
    }

    [HumansFact]
    public async Task CheckCreditorLinks_UnresolvedBinding_IsSkipped()
    {
        _bindings.Clear();
        Bind(_member, "c1", null);
        Contacts(Contact("c1", 40000060, name: "Ana Old"));

        var result = await MakeService().CheckCreditorLinksAsync();

        result.Checked.Should().Be(0);
        await NoContactUpdateAsync();
        await _audit.DidNotReceiveWithAnyArgs().LogAsync(default!, default!, default, default!, default(string)!);
    }

    [HumansFact]
    public async Task CheckCreditorLinks_UpdateRefused_CountsFailureWithoutAudit()
    {
        Contacts(Contact("c1", 40000004, name: "Ana Old"));
        _write.UpdateContactIdentityAsync(default!, default, default, default, default)
            .ThrowsAsyncForAnyArgs(new HoldedPermanentException("supplier_record moved"));

        var result = await MakeService().CheckCreditorLinksAsync();

        result.Failed.Should().Be(1);
        await _audit.DidNotReceiveWithAnyArgs().LogAsync(default!, default!, default, default!, default(string)!);
    }

    [HumansFact]
    public async Task CheckCreditorLinks_HoldedNotConfigured_ChecksNothing()
    {
        _holded.IsConfigured.Returns(false);

        var result = await MakeService().CheckCreditorLinksAsync();

        result.SkippedReason.Should().NotBeNull();
        await _holded.DidNotReceiveWithAnyArgs().SyncContactsAsync(default);
        await NoContactUpdateAsync();
    }
}
