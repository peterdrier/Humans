using AwesomeAssertions;
using Humans.Store.Contracts;
using Humans.Store.Domain;
using Humans.Store.Services;

namespace Humans.Store.Tests.Services;

public class BalanceCalculatorTests
{
    [HumansFact]
    public void Calculate_EmptyOrder_IsZero()
    {
        var order = new Order();
        var result = BalanceCalculator.Compute(order);
        result.LinesSubtotalEur.Should().Be(0);
        result.VatTotalEur.Should().Be(0);
        result.DepositTotalEur.Should().Be(0);
        result.PaymentsTotalEur.Should().Be(0);
        result.BalanceEur.Should().Be(0);
        result.Lines.Should().BeEmpty();
    }

    [HumansFact]
    public void Calculate_SingleLine_Adds21PercentVat()
    {
        var lineId = Guid.NewGuid();
        var order = new Order
        {
            Lines = new List<OrderLine>
            {
                new() { Id = lineId, Qty = 2, UnitPriceSnapshot = 50m, VatRateSnapshot = 21m }
            }
        };

        var r = BalanceCalculator.Compute(order);
        r.LinesSubtotalEur.Should().Be(100m);
        r.VatTotalEur.Should().Be(21m);
        r.DepositTotalEur.Should().Be(0m);
        r.BalanceEur.Should().Be(121m);
        r.Lines.Should().ContainSingle().Which.Should().Be(
            new BalanceCalculator.LineTotals(lineId, 50m, 21m, null, 100m, 21m, 0m, 121m));
    }

    [HumansFact]
    public void Calculate_DepositLine_SkipsVat()
    {
        var lineId = Guid.NewGuid();
        var order = new Order
        {
            Lines = new List<OrderLine>
            {
                new() { Id = lineId, Qty = 1, UnitPriceSnapshot = 30m, VatRateSnapshot = 21m, DepositAmountSnapshot = 100m }
            }
        };

        var r = BalanceCalculator.Compute(order);
        r.LinesSubtotalEur.Should().Be(30m);
        r.VatTotalEur.Should().Be(6.30m);
        r.DepositTotalEur.Should().Be(100m);
        r.TotalDueEur.Should().Be(136.30m);
        r.BalanceEur.Should().Be(136.30m);
        r.Lines.Should().ContainSingle().Which.Should().Be(
            new BalanceCalculator.LineTotals(lineId, 30m, 21m, 100m, 30m, 6.30m, 100m, 136.30m));
    }

    [HumansFact]
    public void Calculate_NegativePayment_CountsAsRefund()
    {
        var lineId = Guid.NewGuid();
        var order = new Order
        {
            Lines = new List<OrderLine>
            {
                new() { Id = lineId, Qty = 1, UnitPriceSnapshot = 100m, VatRateSnapshot = 21m }
            },
            Payments = new List<Payment>
            {
                new() { AmountEur = 50m, Method = PaymentMethod.Stripe, MethodName = PaymentMethod.Stripe },
                new() { AmountEur = -10m, Method = PaymentMethod.Manual, MethodName = PaymentMethod.Manual }
            }
        };

        var r = BalanceCalculator.Compute(order);
        r.PaymentsTotalEur.Should().Be(40m);
        r.BalanceEur.Should().Be(81m);
        r.Lines.Should().ContainSingle().Which.Should().Be(
            new BalanceCalculator.LineTotals(lineId, 100m, 21m, null, 100m, 21m, 0m, 121m));
    }

    [HumansFact]
    public void Calculate_DepositReturnThenRefund_SettlesOverage()
    {
        // €100 item + €50 deposit, paid in full; €30 of the deposit comes back → €30 owed
        // to the camp; refunding it lands the order on zero.
        var order = new Order
        {
            Lines = new List<OrderLine>
            {
                new() { Id = Guid.NewGuid(), Qty = 1, UnitPriceSnapshot = 100m, VatRateSnapshot = 0m, DepositAmountSnapshot = 50m }
            },
            Payments = new List<Payment>
            {
                new() { AmountEur = 150m, Method = PaymentMethod.Stripe, MethodName = PaymentMethod.Stripe },
                new() { AmountEur = 30m, Method = PaymentMethod.DepositReturn, MethodName = PaymentMethod.DepositReturn }
            }
        };

        BalanceCalculator.Compute(order).BalanceEur.Should().Be(-30m);

        order.Payments.Add(new Payment { AmountEur = -30m, Method = PaymentMethod.Refund, MethodName = PaymentMethod.Refund });

        BalanceCalculator.Compute(order).BalanceEur.Should().Be(0m);
    }

    // Paid rows count, and so does a pending refund. A Pending mandate (captured, not yet cleared)
    // and a Failed settlement (bounced) must NOT reduce the order balance.

    [HumansFact]
    public void Calculate_PendingRefund_CountsAtOnce()
    {
        var order = new Order
        {
            Lines = [new() { Id = Guid.NewGuid(), Qty = 1, UnitPriceSnapshot = 100m, VatRateSnapshot = 0m }],
            Payments =
            [
                new() { AmountEur = 700m, Method = PaymentMethod.Stripe, MethodName = PaymentMethod.Stripe, Status = PaymentStatus.Paid },
                new() { AmountEur = -600m, Method = PaymentMethod.Refund, MethodName = PaymentMethod.Refund, Status = PaymentStatus.Pending },
                new() { AmountEur = -600m, Method = PaymentMethod.Refund, MethodName = PaymentMethod.Refund, Status = PaymentStatus.Failed },
            ],
        };

        BalanceCalculator.Compute(order).BalanceEur.Should().Be(0m);
    }

    [HumansFact]
    public void Calculate_UnpaidPayments_AreIgnored()
    {
        var lineId = Guid.NewGuid();
        var order = new Order
        {
            Lines = new List<OrderLine>
            {
                new() { Id = lineId, Qty = 1, UnitPriceSnapshot = 100m, VatRateSnapshot = 0m }
            },
            Payments = new List<Payment>
            {
                new() { AmountEur = 40m, Method = PaymentMethod.Stripe, MethodName = PaymentMethod.Stripe, Status = PaymentStatus.Paid },
                new() { AmountEur = 30m, Method = PaymentMethod.Stripe, MethodName = PaymentMethod.Stripe, Status = PaymentStatus.Pending },
                new() { AmountEur = 25m, Method = PaymentMethod.Stripe, MethodName = PaymentMethod.Stripe, Status = PaymentStatus.Failed }
            }
        };

        var r = BalanceCalculator.Compute(order);

        r.PaymentsTotalEur.Should().Be(40m);
        r.BalanceEur.Should().Be(60m);
    }

    [HumansFact]
    public void Calculate_PendingOnly_IsNotPaid()
    {
        // SEPA mandate captured at checkout but not yet cleared: the order is still fully owed.
        var order = new Order
        {
            Lines = new List<OrderLine>
            {
                new() { Id = Guid.NewGuid(), Qty = 1, UnitPriceSnapshot = 50m, VatRateSnapshot = 0m }
            },
            Payments = new List<Payment>
            {
                new() { AmountEur = 50m, Method = PaymentMethod.Stripe, MethodName = PaymentMethod.Stripe, Status = PaymentStatus.Pending }
            }
        };

        var r = BalanceCalculator.Compute(order);

        r.PaymentsTotalEur.Should().Be(0m);
        r.BalanceEur.Should().Be(50m);
    }

    // Open orders are a running tab: totals track the *current* catalog price.
    // Issued orders are frozen and read their add-time snapshots forever.

    [HumansFact]
    public void Calculate_LowerCurrentPrice_Reprices()
    {
        var productId = Guid.NewGuid();
        var order = OpenOrderWithLine(productId, snapshotUnit: 50m, snapshotVat: 21m);
        var current = Prices((productId, 40m, 21m, null));

        var r = BalanceCalculator.Compute(order, current);

        r.LinesSubtotalEur.Should().Be(80m);   // 2 × current 40, not snapshot 50
        r.VatTotalEur.Should().Be(16.80m);
        r.BalanceEur.Should().Be(96.80m);
        r.Lines.Single().EffectiveUnitPrice.Should().Be(40m);
    }

    [HumansFact]
    public void Calculate_HigherCurrentPrice_Reprices()
    {
        var productId = Guid.NewGuid();
        var order = new Order
        {
            State = OrderState.Open,
            Lines = new List<OrderLine>
            {
                new() { Id = Guid.NewGuid(), ProductId = productId, Qty = 1,
                        UnitPriceSnapshot = 50m, VatRateSnapshot = 21m, DepositAmountSnapshot = 10m }
            }
        };
        var current = Prices((productId, 60m, 10m, 25m));

        var r = BalanceCalculator.Compute(order, current);

        r.LinesSubtotalEur.Should().Be(60m);
        r.VatTotalEur.Should().Be(6m);       // 10% of 60, not snapshot 21%
        r.DepositTotalEur.Should().Be(25m);  // current deposit, not snapshot 10
        r.BalanceEur.Should().Be(91m);
        var line = r.Lines.Single();
        line.EffectiveUnitPrice.Should().Be(60m);
        line.EffectiveVatRate.Should().Be(10m);
        line.EffectiveDeposit.Should().Be(25m);
    }

    [HumansFact]
    public void Calculate_IssuedOrder_UsesSnapshot()
    {
        var productId = Guid.NewGuid();
        var order = OpenOrderWithLine(productId, snapshotUnit: 50m, snapshotVat: 21m);
        order.State = OrderState.InvoiceIssued;
        var current = Prices((productId, 40m, 21m, null));

        var r = BalanceCalculator.Compute(order, current);

        r.LinesSubtotalEur.Should().Be(100m); // 2 × snapshot 50; current 40 ignored
        r.Lines.Single().EffectiveUnitPrice.Should().Be(50m);
    }

    [HumansFact]
    public void Calculate_UnresolvedPrice_UsesSnapshot()
    {
        var order = OpenOrderWithLine(Guid.NewGuid(), snapshotUnit: 50m, snapshotVat: 21m);
        var current = Prices(); // no entry for this product

        var r = BalanceCalculator.Compute(order, current);

        r.LinesSubtotalEur.Should().Be(100m); // 2 × snapshot 50
        r.Lines.Single().EffectiveUnitPrice.Should().Be(50m);
    }

    [HumansFact]
    public void Calculate_RepricedBelowPayments_IsNegative()
    {
        var productId = Guid.NewGuid();
        var order = new Order
        {
            State = OrderState.Open,
            Lines = new List<OrderLine>
            {
                new() { Id = Guid.NewGuid(), ProductId = productId, Qty = 1, UnitPriceSnapshot = 100m, VatRateSnapshot = 0m }
            },
            Payments = new List<Payment>
            {
                new() { AmountEur = 100m, Method = PaymentMethod.Stripe, MethodName = PaymentMethod.Stripe }
            }
        };
        var current = Prices((productId, 60m, 0m, null));

        var r = BalanceCalculator.Compute(order, current);

        r.BalanceEur.Should().Be(-40m); // 60 due − 100 paid: credit owed
    }

    private static Order OpenOrderWithLine(Guid productId, decimal snapshotUnit, decimal snapshotVat) =>
        new()
        {
            State = OrderState.Open,
            Lines = new List<OrderLine>
            {
                new() { Id = Guid.NewGuid(), ProductId = productId, Qty = 2,
                        UnitPriceSnapshot = snapshotUnit, VatRateSnapshot = snapshotVat }
            }
        };

    private static IReadOnlyDictionary<Guid, BalanceCalculator.ProductPrice> Prices(
        params (Guid Id, decimal Unit, decimal Vat, decimal? Deposit)[] entries) =>
        entries.ToDictionary(e => e.Id, e => new BalanceCalculator.ProductPrice(e.Unit, e.Vat, e.Deposit));
}
