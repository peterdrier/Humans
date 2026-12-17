using Humans.Audit.Contracts;
using Humans.Base.Demo;
using Humans.Base.Interfaces;
using Humans.Budget.Contracts;
using Humans.Email.Contracts;
using Humans.Expenses.Data;
using Humans.Expenses.Services;
using Humans.Expenses.Services.Demo;
using Humans.Expenses.Services.Dtos;
using Humans.Expenses.Tests.Infrastructure;
using Humans.Finance.Contracts;
using Humans.Holded.Contracts;
using Humans.Permissions.Contracts;
using Humans.Users.Contracts;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NodaTime;
using NSubstitute;

namespace Humans.Expenses.Tests.Services;

public class ExpensesDemoStoryTests
{
    [HumansFact]
    public async Task TellAsync_HoldedConfigured_MakesNoClaims()
    {
        // Holded has no test company, so a host with a key must never hold demo claims.
        var repo = Substitute.For<IExpenseRepository>();
        var finance = Substitute.For<IFinanceService>();
        var holded = Substitute.For<IHoldedService>();
        holded.IsConfigured.Returns(true);
        var world = Substitute.For<IDemoWorld>();

        await Story(repo, finance, holded).TellAsync(world, CancellationToken.None);

        await world.DidNotReceiveWithAnyArgs().EnsureAsync(default!, default!, default!, default);
        await finance.DidNotReceiveWithAnyArgs().ListExpenseAccountsAsync(default, default);
        await repo.DidNotReceiveWithAnyArgs().AddDraftAsync(default!, default);
    }

    private static ExpensesDemoStory Story(IExpenseRepository repo, IFinanceService finance, IHoldedService holded)
    {
        var budget = Substitute.For<IBudgetService>();
        var users = Substitute.For<IUserService>();
        var roles = Substitute.For<Humans.Auth.Contracts.ISystemRoleService>();
        var audit = Substitute.For<IAuditLogService>();
        var preapprovals = Substitute.For<Humans.Preapprovals.Contracts.IPreapprovalService>();
        var preapprovalWrites = Substitute.For<Humans.Preapprovals.Contracts.IPreapprovalWrite>();
        var clock = SystemClock.Instance;
        var caller = new ExpenseCaller(new FakeCurrentUserContext(), users, roles, budget,
            Substitute.For<IPermissionService>(), preapprovals);
        var reports = new ExpenseReportService(repo, caller, Substitute.For<IFileStorage>(), budget, users, roles, audit,
            Substitute.For<IAuditViewerService>(), holded, finance, Substitute.For<IFinanceWrite>(), preapprovals,
            preapprovalWrites, clock, NullLogger<ExpenseReportService>.Instance, Options.Create(new TravelReimbursementConfig()));
        var review = new ExpenseReviewService(repo, reports, caller, budget, Substitute.For<IPermissionService>(), users,
            roles, Substitute.For<IEmailService>(), TestExpensesEmails.Create(), audit, preapprovals, preapprovalWrites,
            clock, NullLogger<ExpenseReviewService>.Instance);
        return new ExpensesDemoStory(reports, review, finance, budget, holded);
    }
}
