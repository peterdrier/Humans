using Humans.Auth.Contracts;
using Humans.Base.Authorization;
using Humans.Base.Extensions;
using Humans.Camps.Contracts;
using Humans.Finance.Contracts;
using Humans.Permissions.Contracts;
using Humans.Settings.Contracts;
using Humans.Store.Authorization;
using Humans.Store.Contracts;
using Humans.Store.Domain;
using Humans.Store.Services.Dtos;
using Humans.Teams.Contracts;
using Humans.Users.Contracts;
using NodaTime;

namespace Humans.Store.Services;

/// <summary>The parts of an order the rules read. <see cref="State"/> is null for an order not created yet.</summary>
internal sealed record OrderAccess(
    Guid? CampSeasonId,
    Guid? TeamId,
    OrderState? State,
    LocalDate? ProductOrderableUntil = null,
    PaymentMethod? PaymentMethod = null)
{
    public bool IsTeamOrder => TeamId is not null;

    public static OrderAccess Of(Order order, LocalDate? productOrderableUntil = null, PaymentMethod? method = null) =>
        new(order.CampSeasonId, order.TeamId, order.State, productOrderableUntil, method);

    /// <summary>Null for a resource that is not an order.</summary>
    public static OrderAccess? Of(object? resource) => resource switch
    {
        OrderDto order => new(order.CampSeasonId, order.TeamId, order.State),
        OrderCreateContext create => new(create.CampSeasonId, create.TeamId, State: null),
        OrderPaymentContext payment => new(payment.Order.CampSeasonId, payment.Order.TeamId, payment.Order.State,
            PaymentMethod: payment.Method),
        OrderLineContext line => new(line.Order.CampSeasonId, line.Order.TeamId, line.Order.State, line.ProductOrderableUntil),
        _ => null,
    };
}

/// <summary>
/// Who may do what to a store order: the one copy of the rules, which the services enforce and the authorization
/// handler asks. Store admins pass first, except billing on team orders, finance payment methods (Admin/FinanceAdmin)
/// and DeletePayment (Admin). The TeamsAdmin path is additive: one who is also a camp lead still gets camp rights
/// through the lead path. Non-admin line edits are denied past the product's OrderableUntil.
/// </summary>
internal sealed class StoreCaller(
    ICurrentUserContext caller,
    IUserService users,
    ISystemRoleService roles,
    ICampService campService,
    IPermissionService permissions,
    ISettingsService settingsService,
    IClock clock)
{
    /// <summary>The caller's account, the survivor for a merged-away cookie; null for nobody and system callers.</summary>
    public async Task<Guid?> GetUserIdAsync(CancellationToken ct = default) =>
        caller.UserId is { } id ? (await users.GetUserInfoAsync(id, ct))?.Id : null;

    public async Task<Guid> RequireUserIdAsync(CancellationToken ct = default) =>
        await GetUserIdAsync(ct) ?? throw new AccessDeniedException("Only a signed-in member does this.");

    /// <summary>Admin, Store Admin or Finance Admin.</summary>
    public async Task<Guid> RequireStoreAdminAsync(CancellationToken ct = default)
    {
        var userId = await RequireUserIdAsync(ct);
        if (!await IsStoreAdminAsync(userId, ct))
            throw new AccessDeniedException("Only a Store Admin does this.");
        return userId;
    }

    /// <summary>Store admins and Teams Admins read every counterparty's orders.</summary>
    public async Task<bool> ReadsAllOrdersAsync(Guid userId, CancellationToken ct = default) =>
        await IsStoreAdminAsync(userId, ct) || await roles.HasActiveRoleAsync(userId, TeamsRoles.TeamsAdmin, ct);

    public async Task<bool> CanAsync(OrderAccess order, OrderOperationRequirement op, CancellationToken ct = default) =>
        await GetUserIdAsync(ct) is { } userId && await AllowsAsync(userId, order, op, ct);

    /// <summary>The caller, when the operation is open to them. A missing order passes, for the command to refuse.</summary>
    public async Task<Guid> RequireAsync(OrderAccess? order, OrderOperationRequirement op, CancellationToken ct = default)
    {
        var userId = await RequireUserIdAsync(ct);
        if (order is not null && !await AllowsAsync(userId, order, op, ct))
            throw new AccessDeniedException("The caller may not do this to the store order.");
        return userId;
    }

    private async Task<bool> IsStoreAdminAsync(Guid userId, CancellationToken ct) =>
        await IsFinanceAdminAsync(userId, ct) || await roles.HasActiveRoleAsync(userId, StoreRoles.StoreAdmin, ct);

    private async Task<bool> IsFinanceAdminAsync(Guid userId, CancellationToken ct) =>
        await roles.IsUserAdminAsync(userId, ct) || await roles.HasActiveRoleAsync(userId, FinanceRoles.FinanceAdmin, ct);

    private async Task<bool> AllowsAsync(Guid userId, OrderAccess order, OrderOperationRequirement op, CancellationToken ct)
    {
        if (await IsStoreAdminAsync(userId, ct))
            return await StoreAdminMayAsync(userId, order, op, ct);

        var pastDeadline = order.ProductOrderableUntil is { } until
            && IsLineEdit(op)
            && clock.TodayIn(settingsService.GetActiveEventSettings()?.TimeZone) > until;

        if (await roles.HasActiveRoleAsync(userId, TeamsRoles.TeamsAdmin, ct)
            && (op == OrderOperationRequirement.View
                || (order.IsTeamOrder && CanManageNonStoreAdminOrder(op, order, pastDeadline, canDelete: true))))
            return true;

        var ownsOrder = order.CampSeasonId is { } sid
            ? (await campService.GetCampSeasonByIdAsync(sid, ct))?.IsLead(userId) == true
            : order.TeamId is { } tid
                && await permissions.HasAsync(StorePermissions.TeamOrders, new Owner(TeamOwner.Kind, tid), ct);
        return ownsOrder && CanManageNonStoreAdminOrder(op, order, pastDeadline, canDelete: false);
    }

    private async Task<bool> StoreAdminMayAsync(Guid userId, OrderAccess order, OrderOperationRequirement op, CancellationToken ct)
    {
        // Even admins can't Pay or EditCounterparty a team order: it has no billing.
        if (order.IsTeamOrder && IsTeamBillingBlocked(op))
            return false;
        var needsFinance = op == OrderOperationRequirement.RecordFinancePayment
            || (op == OrderOperationRequirement.RecordPayment
                && order.PaymentMethod is PaymentMethod.Refund or PaymentMethod.BankTransfer or PaymentMethod.WriteOff);
        if (needsFinance && !await IsFinanceAdminAsync(userId, ct))
            return false;
        return op != OrderOperationRequirement.DeletePayment || await roles.IsUserAdminAsync(userId, ct);
    }

    private static bool IsTeamBillingBlocked(OrderOperationRequirement op)
        => op == OrderOperationRequirement.EditCounterparty
            || op == OrderOperationRequirement.Pay
            || op == OrderOperationRequirement.IssueInvoice
            || op == OrderOperationRequirement.RecordPayment
            || op == OrderOperationRequirement.RecordFinancePayment
            || op == OrderOperationRequirement.DeletePayment;

    /// <summary>Only the lead/coordinator path applies this, so a TeamsAdmin still reaches Delete on a team order.</summary>
    private static bool IsStoreAdminOnly(OrderOperationRequirement op)
        => op == OrderOperationRequirement.Delete
            || op == OrderOperationRequirement.IssueInvoice
            || op == OrderOperationRequirement.RecordPayment
            || op == OrderOperationRequirement.RecordFinancePayment
            || op == OrderOperationRequirement.DeletePayment;

    private static bool IsLineEdit(OrderOperationRequirement op)
        => op == OrderOperationRequirement.AddLine || op == OrderOperationRequirement.RemoveLine;

    private static bool IsMutating(OrderOperationRequirement op)
        => IsLineEdit(op) || op == OrderOperationRequirement.EditCounterparty;

    private static bool CanManageNonStoreAdminOrder(
        OrderOperationRequirement op, OrderAccess order, bool pastDeadline, bool canDelete)
    {
        if (order.IsTeamOrder && IsTeamBillingBlocked(op)) return false;
        if (!canDelete && IsStoreAdminOnly(op)) return false;
        if (IsMutating(op) && order.State is not (null or OrderState.Open)) return false;
        return !IsLineEdit(op) || !pastDeadline;
    }
}
