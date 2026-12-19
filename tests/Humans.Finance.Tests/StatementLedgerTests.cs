using AwesomeAssertions;
using Humans.Finance.Models;
using Humans.Finance.Services;
using Humans.Holded.Contracts;
using NodaTime;
using Xunit;

namespace Humans.Finance.Tests;

public class StatementLedgerTests
{
    private const int Bank = 57200001;
    private const int OtherBank = 57200002;
    private const int Stripe = 44100001;
    private const int Sales = 70500000;
    private const int Services = 62900000;
    private const int Fund = 10100000;
    private const int Reserves = 11300000;
    private const int Retained = 12000000;
    private const int Result = 12900000;
    private static readonly LocalDate Start = new(2026, 1, 1);
    private static readonly LocalDate End = new(2026, 12, 31);
    private static readonly DateTimeZone Madrid = DateTimeZoneProviders.Tzdb["Europe/Madrid"];
    private static readonly Dictionary<int, HoldedChartAccountInfo> Chart = new()
    {
        [Stripe] = new(Stripe, "Stripe receivable", null, false, 0m),
        [Bank] = new(Bank, "Operating bank", null, false, 0m),
        [Sales] = new(Sales, "Ticket sales", null, false, 0m),
    };

    [HumansFact]
    public void Build_AccrualJournal_ReconcilesBothPresentations()
    {
        HoldedLedgerLineInfo[] journal =
        [
            .. Entry(1, Start, "opening", (Bank, 1000m), (Fund, -800m), (Reserves, -50m), (Retained, -150m)),
            .. Entry(2, Start.PlusDays(1), "ticket sale", (Stripe, 242m), (Sales, -200m), (47700000, -42m)),
            .. Entry(3, Start.PlusDays(2), "Stripe payout", (Bank, 232m), (62600000, 10m), (Stripe, -242m)),
            .. Entry(4, Start.PlusDays(3), "unsettled ticket sale", (Stripe, 121m), (Sales, -100m), (47700000, -21m)),
            .. Entry(5, Start.PlusDays(4), "supplier invoice", (60000000, 40m), (47200000, 8.40m), (40000000, -48.40m)),
            .. Entry(6, Start.PlusDays(5), "expense", (Services, 60m), (Bank, -60m)),
            .. Entry(7, Start.PlusDays(6), "duplicate expense", (Services, 15m), (Bank, -15m)),
            .. Entry(8, Start.PlusDays(7), "reversal", (Bank, 15m), (Services, -15m)),
            .. Entry(9, Start.PlusDays(8), "bank transfer", (OtherBank, 50m), (Bank, -50m)),
            .. Entry(10, Start.PlusDays(9), "equipment purchase", (21700000, 100m), (Bank, -100m)),
            .. Entry(11, Start.PlusDays(10), "loan drawdown", (Bank, 300m), (17000000, -300m)),
            .. Entry(12, Start.PlusDays(11), "reserve allocation", (Retained, 100m), (Reserves, -100m)),
            .. Entry(13, End, "depreciation", (68100000, 20m), (28100000, -20m)),
        ];

        var balance = Report(journal, StatementReport.Balance);
        var receivable = AssertBoth(balance, "Receivables including Stripe", "B.IV · Deudores comerciales y otros, incluido Stripe", 121m);
        receivable.Should().Equal(new StatementSource(Stripe, "Stripe receivable", 121m));
        AssertBoth(balance, "Cash and cash equivalents", "B.VIII · Efectivo y equivalentes", 1372m)
            .Should().BeEquivalentTo([new StatementSource(Bank, "Operating bank", 1322m), new StatementSource(OtherBank, null, 50m)]);
        AssertBoth(balance, "Property and equipment", "A.III · Inmovilizado material", 80m);
        AssertBoth(balance, "Tax receivables and input VAT", "B.IV · Créditos fiscales e IVA soportado", 8.40m);
        AssertBoth(balance, "Taxes due and output VAT", "C.VI · Deudas fiscales e IVA repercutido", 63m);
        AssertBoth(balance, "Total assets", "Total activo", 1581.40m);
        AssertBoth(balance, "Total liabilities", "Total pasivo", 411.40m);
        AssertBoth(balance, "Net assets", "A · Patrimonio neto", 1170m);
        AssertBoth(balance, "Assets less liabilities and net assets", "Activo menos pasivo y patrimonio neto", 0m);

        var income = Report(journal, StatementReport.Income);
        Row(income.Standard, "Income").Amount.Should().Be(300m);
        Row(income.Standard, "Expenses").Amount.Should().Be(-130m);
        AssertBoth(income, "Sales and services", "2 · Ventas e ingresos mercantiles", 300m)
            .Should().Equal(new StatementSource(Sales, "Ticket sales", 300m));
        AssertBoth(income, "Surplus or deficit", "A.5 · Excedente del ejercicio", 170m);
        Row(income.Spain, "Patrimonio final").Amount.Should().Be(1170m);

        var cash = Report(journal, StatementReport.Cash);
        var receipts = Row(cash.Standard, "Operating receipts");
        receipts.Amount.Should().Be(247m);
        receipts.Sources.Should().Equal(new StatementSource(Bank, "Operating bank", 232m, 3), new StatementSource(Bank, "Operating bank", 15m, 8));
        Row(cash.Standard, "Operating payments").Amount.Should().Be(-75m);
        Row(cash.Spain, "3 · Cambios en el capital corriente").Amount.Should().Be(-18m);
        Row(cash.Spain, "13 · Movimiento de reservas").Amount.Should().Be(100m);
        Row(cash.Spain, "13 · Fondos propios al cierre").Amount.Should().Be(1170m);
        Row(cash.Spain, "16 · IVA repercutido pendiente").Amount.Should().Be(63m);
        Row(cash.Spain, "Diferencia con los cobros y pagos por explicar").Amount.Should().Be(0m);
        AssertBoth(cash, "Net operating cash flow", "5 · Flujo de explotación observado", 172m);
        AssertBoth(cash, "Net investing cash flow", "8 · Flujo de inversión", -100m);
        AssertBoth(cash, "Net financing cash flow", "Flujo de financiación", 300m);
        AssertBoth(cash, "Opening cash", "Efectivo inicial", 1000m);
        AssertBoth(cash, "Net cash change", "E · Variación neta", 372m);
        AssertBoth(cash, "Closing cash", "Efectivo final", 1372m);
        AssertBoth(cash, "Unreconciled difference", "Diferencia sin conciliar", 0m);

        var netAssets = Report(journal, StatementReport.NetAssets);
        AssertBoth(netAssets, "Opening net assets", "Patrimonio inicial", 1000m);
        AssertBoth(netAssets, "Reserve movements", "I · Movimientos de reservas", 100m);
        AssertBoth(netAssets, "Allocation of prior results", "I · Aplicación de excedentes", -100m);
        AssertBoth(netAssets, "Change in net assets", "J · Variación total", 170m);
        AssertBoth(netAssets, "Closing net assets", "Patrimonio final", 1170m);
        AssertBoth(netAssets, "Unreconciled difference", "Diferencia sin conciliar", 0m);
    }

    [HumansFact]
    public void Build_YearEndTransfer_PreservesPeriodActivity()
    {
        var nextYear = Start.PlusYears(1);
        HoldedLedgerLineInfo[] journal =
        [
            .. Entry(1, Start, "apertura", (Bank, 100m), (Fund, -100m)),
            .. Entry(2, End, "sale", (Bank, 75m), (Sales, -75m)),
            .. Entry(3, End, "expense", (Services, 25m), (Bank, -25m)),
            .. Entry(4, End, "regularización", (Sales, 75m), (Services, -25m), (Result, -50m)),
            .. Entry(5, End, "cierre", (Bank, -150m), (Fund, 100m), (Result, 50m)),
            .. Entry(6, nextYear, "apertura", (Bank, 150m), (Fund, -100m), (Result, -50m)),
            .. Entry(7, nextYear, "sale", (Bank, 15m), (Sales, -15m)),
            .. Entry(8, nextYear.PlusDays(1), "reserve allocation", (Result, 50m), (Reserves, -50m)),
        ];

        AssertBoth(Report(journal, StatementReport.Income), "Surplus or deficit", "A.5 · Excedente del ejercicio", 50m);
        AssertBoth(Report(journal, StatementReport.Balance), "Unallocated result including open income accounts",
            "A-1.IV · Excedente pendiente, incluidas cuentas abiertas", 50m)
            .Should().Contain(new StatementSource(Result, null, 50m));
        AssertBoth(Report(journal, StatementReport.Cash), "Closing cash", "Efectivo final", 150m);

        var nextEnd = nextYear.PlusDays(1);
        AssertBoth(Report(journal, StatementReport.Income, nextYear, nextEnd), "Surplus or deficit", "A.5 · Excedente del ejercicio", 15m);
        var cash = Report(journal, StatementReport.Cash, nextYear, nextEnd);
        AssertBoth(cash, "Opening cash", "Efectivo inicial", 150m);
        AssertBoth(cash, "Closing cash", "Efectivo final", 165m);
        AssertBoth(cash, "Net cash change", "E · Variación neta", 15m);
        var netAssets = Report(journal, StatementReport.NetAssets, nextYear, nextEnd);
        AssertBoth(netAssets, "Opening net assets", "Patrimonio inicial", 150m);
        AssertBoth(netAssets, "Reserve movements", "I · Movimientos de reservas", 50m);
        AssertBoth(netAssets, "Allocation of prior results", "I · Aplicación de excedentes", -50m);
        AssertBoth(netAssets, "Closing net assets", "Patrimonio final", 165m);
    }

    [HumansFact]
    public void Build_MadridSubperiod_CutsOffAtLocalMidnight()
    {
        var june = new LocalDate(2026, 6, 1);
        HoldedLedgerLineInfo[] journal =
        [
            .. Entry(1, Start, "opening", (Bank, 100m), (Fund, -100m)),
            .. Entry(2, Start.PlusDays(1), "earlier sale", (Bank, 20m), (Sales, -20m)),
            .. Entry(3, Instant.FromUtc(2026, 6, 30, 21, 59), "last June sale", (Bank, 40m), (Sales, -40m)),
            .. Entry(4, Instant.FromUtc(2026, 6, 30, 22, 0), "first July sale", (Bank, 80m), (Sales, -80m)),
        ];

        var cash = Report(journal, StatementReport.Cash, june, june.PlusDays(29));
        AssertBoth(cash, "Opening cash", "Efectivo inicial", 120m);
        AssertBoth(cash, "Closing cash", "Efectivo final", 160m);
        AssertBoth(cash, "Net cash change", "E · Variación neta", 40m);
        AssertBoth(Report(journal, StatementReport.Income, june, june.PlusDays(29)), "Surplus or deficit", "A.5 · Excedente del ejercicio", 40m);
    }

    [HumansFact]
    public void Build_CapitalGrantTransfers_RecognisesGrantOnce()
    {
        HoldedLedgerLineInfo[] journal =
        [
            .. Entry(1, Start, "opening", (Bank, 100m), (Fund, -100m)),
            .. Entry(2, Start.PlusDays(1), "capital grant award", (47080000, 120m), (94000000, -120m)),
            .. Entry(3, Start.PlusDays(2), "grant portion released", (84000000, 30m), (74600000, -30m)),
            .. Entry(4, End, "transfer to capital grants", (94000000, 120m), (84000000, -30m), (13000000, -90m)),
            .. Entry(5, End, "regularization", (74600000, 30m), (Result, -30m)),
        ];

        var balance = Report(journal, StatementReport.Balance);
        AssertBoth(balance, "Capital grants and donations", "A-3 · Subvenciones, donaciones y legados", 90m);
        AssertBoth(balance, "Valuation and direct adjustments", "A-2 · Ajustes de valor e imputaciones pendientes", 0m);
        AssertBoth(balance, "Net assets", "A · Patrimonio neto", 220m);
        var income = Report(journal, StatementReport.Income);
        AssertBoth(income, "Surplus or deficit", "A.5 · Excedente del ejercicio", 30m);
        var netAssets = Report(journal, StatementReport.NetAssets);
        AssertBoth(netAssets, "Recognised directly in net assets", "C · Imputación directa", 120m);
        AssertBoth(netAssets, "Reclassified to surplus", "D · Reclasificaciones al excedente", -30m);
        Row(netAssets.Spain, "E · Imputación neta").Amount.Should().Be(90m);
        AssertBoth(netAssets, "Change in net assets", "J · Variación total", 120m);
        AssertBoth(netAssets, "Unreconciled difference", "Diferencia sin conciliar", 0m);
    }

    [HumansFact]
    public void Build_ProductPools_ReportsOneContributionPerPool()
    {
        HoldedLedgerLineInfo[] journal =
        [
            .. Entry(1, Start, "opening", (Bank, 100m), (Fund, -100m)),
            .. Entry(2, Start, "sales", (Bank, 265m), (75900004, -40m), (75900005, -60m), (75900006, -160m), (75900010, -5m)),
            .. Entry(3, Start, "supplier", (62900133, 75m), (62900124, 45m), (62900117, 25m), (Bank, -145m)),
            .. Entry(4, Start, "department recharge", (Services, 15m), (62990008, -10m), (62990001, -5m)),
            .. Entry(5, Start, "unmapped product", (Bank, 30m), (75900099, -30m)),
        ];
        var chart = journal.Select(l => l.AccountNum).Concat([62900142, 62990011]).Distinct()
            .ToDictionary(n => n, n => new HoldedChartAccountInfo(n, "Account", null, false, 0m));

        foreach (var mode in Enum.GetValues<StatementMode>())
        {
            var statement = StatementLedger.Build(journal, chart, Madrid, Start, End, mode, StatementReport.Income);
            statement.Products.Should().HaveCount(3);
            var containers = statement.Products.Single(p => string.Equals(p.Product, "Containers", StringComparison.Ordinal));
            containers.Income.Should().Be(100m);
            containers.Cost.Should().Be(75m);
            containers.Margin.Should().Be(35m);
            statement.Products.Single(p => string.Equals(p.Product, "Power", StringComparison.Ordinal)).Margin.Should().Be(95m);
            statement.Products.Single(p => string.Equals(p.Product, "Pallets", StringComparison.Ordinal)).Margin.Should().BeNull();
            statement.Issues.Should().ContainSingle().Which.Account.Should().Be(75900099);
            Row(statement, mode == StatementMode.Standard ? "Surplus or deficit" : "A.5 · Excedente del ejercicio")
                .Amount.Should().Be(150m);
        }
    }

    [HumansFact]
    public void Build_TicketsWithoutMatchedCost_KeepsContributionUnknown()
    {
        HoldedLedgerLineInfo[] journal =
        [
            .. Entry(1, Start, "opening", (Bank, 100m), (Fund, -100m)),
            .. Entry(2, Start, "tickets", (Bank, 50m), (72100001, -50m)),
        ];
        var chart = new Dictionary<int, HoldedChartAccountInfo>(Chart) { [72100001] = new(72100001, "Tickets", null, false, 0m) };
        var income = StatementLedger.Build(journal, chart, Madrid, Start, End, StatementMode.Standard, StatementReport.Income);
        var tickets = income.Products.Should().ContainSingle().Which;
        tickets.Income.Should().Be(50m);
        tickets.Cost.Should().BeNull();
        tickets.Margin.Should().BeNull();
        Row(income, "Surplus or deficit").Amount.Should().Be(50m);
    }

    [HumansFact]
    public void Build_UnlabelledYearEnd_EscalatesExactReset()
    {
        var next = Start.PlusYears(1);
        HoldedLedgerLineInfo[] journal =
        [
            .. Entry(7, Start, "asiento de apertura 2026", (Bank, 50m), (Fund, -50m)),
            .. Entry(1, Start, "sale", (Bank, 15m), (Sales, -15m)),
            .. Entry(2, End, "entry", (Sales, 15m), (Result, -15m)),
            .. Entry(3, End, "entry", (Bank, -65m), (Fund, 50m), (Result, 15m)),
            .. Entry(4, next, "entry", (Bank, 65m), (Fund, -50m), (Result, -15m)),
        ];
        var cash = StatementLedger.Build(journal, Chart, Madrid, Start, next, StatementMode.Standard, StatementReport.Cash);
        cash.Issues.Select(i => i.Entry).Should().Equal(3, 4);
        Row(cash, "Opening cash").Amount.Should().Be(50m);
        Row(cash, "Net cash change").Amount.Should().Be(15m);
        Row(cash, "Closing cash").Amount.Should().Be(65m);
    }

    [HumansFact]
    public void Build_LateNumberedOpening_PrecedesJanuaryActivity()
    {
        var next = Start.PlusYears(1);
        HoldedLedgerLineInfo[] journal =
        [
            .. Entry(7, Start, "opening", (Bank, 50m), (Fund, -50m)),
            .. Entry(8, End, "sale", (Bank, 15m), (Sales, -15m)),
            .. Entry(9, End, "regularización", (Sales, 15m), (Result, -15m)),
            .. Entry(10, End, "entry", (Bank, -65m), (Fund, 50m), (Result, 15m)),
            .. Entry(1, next, "sale", (Bank, 10m), (Sales, -10m)),
            .. Entry(4, next, "entry", (Bank, 65m), (Fund, -50m), (Result, -15m)),
        ];

        foreach (var mode in Enum.GetValues<StatementMode>())
        {
            var cash = StatementLedger.Build(journal, Chart, Madrid, next, next, mode, StatementReport.Cash);
            cash.Issues.Select(i => i.Entry).Should().Equal(10, 4);
            var es = mode == StatementMode.Spain;
            Row(cash, es ? "Efectivo inicial" : "Opening cash").Amount.Should().Be(65m);
            Row(cash, es ? "E · Variación neta" : "Net cash change").Amount.Should().Be(10m);
            Row(cash, es ? "Efectivo final" : "Closing cash").Amount.Should().Be(75m);
        }
    }

    [HumansTheory]
    [InlineData("Cierre del ejercicio 2026", "Apertura del ejercicio 2027")]
    [InlineData("Asiento de cierre ejercicio 2026", "Asiento de apertura ejercicio 2027")]
    public void Build_SpanishOpeningAfterLateInvoice_ReplacesPriorBook(string close, string open)
    {
        var next = Start.PlusYears(1);
        HoldedLedgerLineInfo[] journal =
        [
            .. Entry(1, Start, "opening", (Bank, 100m), (Fund, -100m)),
            .. Entry(2, End, close, (Bank, -100m), (Fund, 100m)),
            .. Entry(3, End, "late invoice", (Services, 10m), (41000000, -10m)),
            .. Entry(4, next, open, (Bank, 100m), (Fund, -100m)),
        ];

        var cash = StatementLedger.Build(journal, Chart, Madrid, next, next, StatementMode.Standard, StatementReport.Cash);
        Row(cash, "Closing cash").Amount.Should().Be(100m);
        Row(cash, "Net financing cash flow").Amount.Should().Be(0m);
        cash.Issues.Should().NotContain(i => i.Entry == 2);
        cash.Issues.Where(i => i.Entry == 4).Select(i => i.Account).Should().BeEquivalentTo([Services, 41000000]);
    }

    [HumansFact]
    public void Build_CashRegisterClose_PreservesRealPayment()
    {
        HoldedLedgerLineInfo[] journal =
        [
            .. Entry(1, Start, "opening", (Bank, 110m), (Fund, -100m), (41000000, -10m)),
            .. Entry(2, End, "Cierre de caja", (41000000, 10m), (Bank, -10m)),
        ];
        var cash = Report(journal, StatementReport.Cash);
        AssertBoth(cash, "Net operating cash flow", "5 · Flujo de explotación observado", -10m);
    }

    [HumansFact]
    public void Build_AdjustmentAfterClose_PreservesRealPayment()
    {
        HoldedLedgerLineInfo[] journal =
        [
            .. Entry(1, Start, "opening", (Bank, 100m), (Fund, -100m)),
            .. Entry(2, End, "expense", (Services, 20m), (Bank, -20m)),
            .. Entry(3, End, "regularización", (Result, 20m), (Services, -20m)),
            .. Entry(4, End, "cierre", (Fund, 100m), (Result, -20m), (Bank, -80m)),
            .. Entry(5, End, "correction", (Services, 10m), (Bank, -10m)),
        ];
        var cash = StatementLedger.Build(journal, Chart, Madrid, Start, End, StatementMode.Standard, StatementReport.Cash);
        cash.Issues.Should().ContainSingle().Which.Entry.Should().Be(5);
        Row(cash, "Closing cash").Amount.Should().Be(70m);
        Row(cash, "Net financing cash flow").Amount.Should().Be(0m);
    }

    [HumansFact]
    public void Build_PartialClose_PreservesPreCloseBalances()
    {
        HoldedLedgerLineInfo[] journal =
        [
            .. Entry(1, Start, "opening", (Bank, 100m), (Fund, -100m)),
            .. Entry(2, End, "closing", (Bank, -10m), (Fund, 10m)),
        ];
        var cash = StatementLedger.Build(journal, Chart, Madrid, Start, End, StatementMode.Standard, StatementReport.Cash);
        cash.Issues.Should().Contain(i => i.Entry == 2 && i.Difference == 90m);
        Row(cash, "Closing cash").Amount.Should().Be(100m);
        Row(cash, "Net financing cash flow").Amount.Should().Be(0m);
    }

    [HumansFact]
    public void Build_CloseOmittingAccrual_ReportsDifferencesWithoutCashFlow()
    {
        HoldedLedgerLineInfo[] journal =
        [
            .. Entry(1, Start, "opening", (Bank, 100m), (Fund, -100m)),
            .. Entry(2, End, "expense", (Services, 20m), (Bank, -20m)),
            .. Entry(3, End, "accrual", (Services, 5m), (41000000, -5m)),
            .. Entry(4, End, "regularización", (Result, 20m), (Services, -20m)),
            .. Entry(5, End, "cierre", (Fund, 100m), (Result, -20m), (Bank, -80m)),
        ];

        var balance = StatementLedger.Build(journal, Chart, Madrid, Start, End, StatementMode.Standard, StatementReport.Balance);
        Row(balance, "Total assets").Amount.Should().Be(80m);
        Row(balance, "Total liabilities").Amount.Should().Be(5m);
        Row(balance, "Net assets").Amount.Should().Be(75m);
        balance.Issues.Where(i => i.Entry == 5).Select(i => i.Difference).Should().BeEquivalentTo([-5m, 5m]);
        var cash = StatementLedger.Build(journal, Chart, Madrid, Start, End, StatementMode.Spain, StatementReport.Cash);
        Row(cash, "Efectivo final").Amount.Should().Be(80m);
        Row(cash, "E · Variación neta").Amount.Should().Be(-20m);
        Row(cash, "Pendiente de clasificación").Amount.Should().Be(0m);
    }

    [HumansFact]
    public void Build_IncompleteLabelledClose_ExcludesRemainingLeg()
    {
        HoldedLedgerLineInfo[] journal =
        [
            .. Entry(1, Start, "apertura ejercicio 2026", (Bank, 100m), (Fund, -100m)),
            .. Entry(2, End, "asiento de cierre del ejercicio 2026", (Bank, -100m)),
        ];

        var cash = StatementLedger.Build(journal, Chart, Madrid, Start, End, StatementMode.Standard, StatementReport.Cash);
        cash.Issues.Should().Contain(i => i.Entry == 2 && i.Account == Fund && i.Difference == 100m);
        Row(cash, "Closing cash").Amount.Should().Be(100m);
        Row(cash, "Net cash change").Amount.Should().Be(0m);
    }

    [HumansFact]
    public void Build_NoncashGrantRelease_DoesNotCreateOperatingCash()
    {
        HoldedLedgerLineInfo[] journal =
        [
            .. Entry(1, Start, "opening", (Bank, 100m), (13200000, -100m)),
            .. Entry(2, End, "release", (84210000, 50m), (74700000, -50m)),
        ];

        var cash = Report(journal, StatementReport.Cash);
        AssertBoth(cash, "Net operating cash flow", "5 · Flujo de explotación observado", 0m);
        Row(cash.Spain, "2 · Ajustes del resultado identificados").Amount.Should().Be(-50m);
        Row(cash.Spain, "Diferencia con los cobros y pagos por explicar").Amount.Should().Be(0m);
    }

    [HumansFact]
    public void Build_RealisedExchange_KeepsRevaluationSeparate()
    {
        HoldedLedgerLineInfo[] journal =
        [
            .. Entry(1, Start, "opening", (Bank, 200m), (57300001, 50m), (40000000, -100m), (Fund, -150m)),
            .. Entry(2, Start.PlusDays(1), "payment", (Bank, -102m), (40000000, 100m), (66800000, 2m)),
            .. Entry(3, End, "revaluation", (57300001, -3m), (66800000, 3m)),
        ];

        var cash = Report(journal, StatementReport.Cash);
        AssertBoth(cash, "Net operating cash flow", "5 · Flujo de explotación observado", -102m);
        AssertBoth(cash, "Exchange effect", "D · Efecto del tipo de cambio", -3m);
        Row(cash.Spain, "1 · Excedente antes de impuestos").Amount.Should().Be(-5m);
        Row(cash.Spain, "2 · Ajustes del resultado identificados").Amount.Should().Be(3m);
        Row(cash.Spain, "Diferencia con los cobros y pagos por explicar").Amount.Should().Be(0m);
    }

    [HumansFact]
    public void Build_DirectOperatingReceipts_ReconcilesNote30()
    {
        HoldedLedgerLineInfo[] journal =
        [
            .. Entry(1, Start, "opening", (Bank, 100m), (Fund, -100m)),
            .. Entry(2, Start, "donation", (Bank, 50m), (74700000, -50m)),
            .. Entry(3, Start, "grant", (Bank, 10m), (74800000, -10m)),
            .. Entry(4, Start, "charge", (Bank, -4m), (66900000, 4m)),
            .. Entry(5, Start, "other income", (Bank, 1m), (76900000, -1m)),
        ];

        var cash = Report(journal, StatementReport.Cash);
        AssertBoth(cash, "Net operating cash flow", "5 · Flujo de explotación observado", 57m);
        Row(cash.Spain, "Diferencia con los cobros y pagos por explicar").Amount.Should().Be(0m);
    }

    [HumansFact]
    public void Build_MissingLeg_FlagsIncompleteCash()
    {
        HoldedLedgerLineInfo[] journal =
        [
            .. Entry(1, Start, "opening", (Bank, 100m), (Fund, -100m)),
            .. Entry(2, End, "sale", (Bank, 10m)),
        ];
        var cash = StatementLedger.Build(journal, Chart, Madrid, Start, End, StatementMode.Standard, StatementReport.Cash);
        cash.Issues.Should().Contain(i => i.Entry == 2 && i.Difference == -10m);
        Row(cash, "Unclassified cash").Amount.Should().Be(10m);
        Row(cash, "Net operating cash flow").Amount.Should().Be(0m);
    }

    [HumansFact]
    public void Build_PartialEquipmentPayment_KeepsVatInInvesting()
    {
        HoldedLedgerLineInfo[] journal =
        [
            .. Entry(1, Start, "opening", (Bank, 100m), (Fund, -100m)),
            .. Entry(2, Start, "equipment", (21700000, 100m), (47200000, 21m), (52300000, -90m), (Bank, -31m)),
        ];
        var cash = Report(journal, StatementReport.Cash);
        AssertBoth(cash, "Net operating cash flow", "5 · Flujo de explotación observado", 0m);
        AssertBoth(cash, "Net investing cash flow", "8 · Flujo de inversión", -31m);
        Row(cash.Spain, "16 · IVA soportado pendiente").Amount.Should().Be(21m);
        Row(cash.Spain, "Diferencia con los cobros y pagos por explicar").Amount.Should().Be(0m);
    }

    [HumansFact]
    public void Build_SupplierEquipmentSettlement_TracksInvestmentAcrossPeriods()
    {
        var paid = Start.PlusMonths(1);
        HoldedLedgerLineInfo[] journal =
        [
            .. Entry(1, Start, "opening", (Bank, 200m), (Fund, -200m)),
            .. Entry(2, Start, "computer", (21700000, 100m), (47200000, 21m), (40000000, -121m)),
            .. Entry(3, paid, "supplier payment", (40000000, 121m), (Bank, -121m)),
        ];
        foreach (var from in new[] { Start, paid })
        {
            var cash = Report(journal, StatementReport.Cash, from, End);
            AssertBoth(cash, "Net operating cash flow", "5 · Flujo de explotación observado", 0m);
            AssertBoth(cash, "Net investing cash flow", "8 · Flujo de inversión", -121m);
            AssertBoth(cash, "Closing cash", "Efectivo final", 79m);
            Row(cash.Spain, "Diferencia con los cobros y pagos por explicar").Amount.Should().Be(0m);
            Row(cash.Spain, "16 · IVA soportado pendiente").Amount.Should().Be(21m);
        }
        var unpaid = Report(journal, StatementReport.Cash, Start, paid.PlusDays(-1));
        AssertBoth(unpaid, "Net cash change", "E · Variación neta", 0m);
    }

    [HumansFact]
    public void Build_SupplierReopening_TracksOnlyOutstandingInvestment()
    {
        var next = Start.PlusYears(1);
        HoldedLedgerLineInfo[] journal =
        [
            .. Entry(1, Start, "opening", (Bank, 200m), (Fund, -200m)),
            .. Entry(2, Start, "computer", (21700000, 100m), (41000000, -100m)),
            .. Entry(3, Start.PlusDays(1), "part payment", (41000000, 30m), (Bank, -30m)),
            .. Entry(4, End, "cierre", (Bank, -170m), (Fund, 200m), (21700000, -100m), (41000000, 70m)),
            .. Entry(5, next, "apertura", (Bank, 170m), (Fund, -200m), (21700000, 100m), (41000000, -70m)),
            .. Entry(6, next, "settlement", (41000000, 70m), (Bank, -70m)),
            .. Entry(7, next, "services", (Services, 30m), (41000000, -30m)),
            .. Entry(8, next, "payment", (41000000, 30m), (Bank, -30m)),
        ];
        var firstYear = Report(journal, StatementReport.Cash);
        AssertBoth(firstYear, "Net investing cash flow", "8 · Flujo de inversión", -30m);
        var cash = Report(journal, StatementReport.Cash, next, next);
        AssertBoth(cash, "Net investing cash flow", "8 · Flujo de inversión", -70m);
        AssertBoth(cash, "Net operating cash flow", "5 · Flujo de explotación observado", -30m);
        AssertBoth(cash, "Closing cash", "Efectivo final", 70m);
    }

    [HumansFact]
    public void Build_ChangedSupplierOpening_RequiresAllocationReview()
    {
        var next = Start.PlusYears(1);
        HoldedLedgerLineInfo[] journal =
        [
            .. Entry(1, Start, "opening", (Bank, 200m), (Fund, -200m)),
            .. Entry(2, End, "equipment", (21700000, 100m), (40000000, -100m)),
            .. Entry(3, next, "apertura", (Bank, 200m), (Fund, -200m), (21700000, 100m), (47200000, 21m), (40000000, -121m)),
            .. Entry(4, next, "payment", (40000000, 121m), (Bank, -121m)),
        ];
        var cash = StatementLedger.Build(journal, Chart, Madrid, next, next, StatementMode.Standard, StatementReport.Cash);
        cash.Issues.Should().Contain(i => i.Entry == 3 && i.Account == 40000000 && i.Difference == -21m);
        cash.Issues.Should().Contain(i => i.Entry == 2 && i.Account == 40000000);
        Row(cash, "Net investing cash flow").Amount.Should().Be(0m);
        Row(cash, "Closing cash").Amount.Should().Be(79m);
    }

    [HumansFact]
    public void Build_MixedSupplierBalance_IdentifiesPurchaseForReview()
    {
        var paid = Start.PlusDays(2);
        HoldedLedgerLineInfo[] journal =
        [
            .. Entry(1, Start, "opening", (Bank, 300m), (Fund, -300m)),
            .. Entry(2, Start, "computer", (21700000, 100m), (41000000, -100m)),
            .. Entry(3, Start.PlusDays(1), "services", (Services, 100m), (41000000, -100m)),
            .. Entry(4, paid, "payment", (41000000, 100m), (Bank, -100m)),
        ];

        foreach (var mode in Enum.GetValues<StatementMode>())
        {
            var cash = StatementLedger.Build(journal, Chart, Madrid, paid, End, mode, StatementReport.Cash);
            cash.Issues.Should().Contain(i => i.Entry == 2 && i.Account == 41000000);
            Row(cash, mode == StatementMode.Spain ? "Efectivo final" : "Closing cash").Amount.Should().Be(200m);
        }
    }

    [HumansTheory]
    [InlineData(66900000)]
    [InlineData(66200000)]
    public void Build_AccruedFinanceCost_OffsetsTradePayableOnce(int account)
    {
        HoldedLedgerLineInfo[] journal =
        [
            .. Entry(1, Start, "opening", (Bank, 100m), (Fund, -100m)),
            .. Entry(2, Start, "accrual", (account, 4m), (41000000, -4m)),
            .. Entry(3, End, "payment", (41000000, 4m), (Bank, -4m)),
        ];
        var cash = Report(journal, StatementReport.Cash);
        AssertBoth(cash, "Net operating cash flow", "5 · Flujo de explotación observado", -4m);
        Row(cash.Spain, "2 · Ajustes del resultado identificados").Amount.Should().Be(0m);
        Row(cash.Spain, "Diferencia con los cobros y pagos por explicar").Amount.Should().Be(0m);
    }

    [HumansFact]
    public void Build_AccruedFinanceIncome_OffsetsTradeReceivableOnce()
    {
        HoldedLedgerLineInfo[] journal =
        [
            .. Entry(1, Start, "opening", (Bank, 100m), (Fund, -100m)),
            .. Entry(2, End, "accrual", (44000000, 8m), (76900000, -8m)),
        ];
        var cash = Report(journal, StatementReport.Cash);
        AssertBoth(cash, "Net operating cash flow", "5 · Flujo de explotación observado", 0m);
        Row(cash.Spain, "3 · Cambios en el capital corriente").Amount.Should().Be(-8m);
    }

    [HumansFact]
    public void Build_PriorIncomeTaxSettlement_ExcludesCreditorFromWorkingCapital()
    {
        HoldedLedgerLineInfo[] journal =
        [
            .. Entry(1, Start, "opening", (Bank, 120m), (Fund, -100m), (47520000, -20m)),
            .. Entry(2, Start, "tax payment", (Bank, -20m), (47520000, 20m)),
        ];
        var cash = Report(journal, StatementReport.Cash);
        AssertBoth(cash, "Net operating cash flow", "5 · Flujo de explotación observado", -20m);
        Row(cash.Spain, "3 · Cambios en el capital corriente").Amount.Should().Be(0m);
        Row(cash.Spain, "Diferencia con los cobros y pagos por explicar").Amount.Should().Be(0m);
    }

    private static (StatementPeriod Standard, StatementPeriod Spain) Report(
        IReadOnlyList<HoldedLedgerLineInfo> journal, StatementReport report, LocalDate? from = null, LocalDate? to = null)
    {
        var standard = StatementLedger.Build(journal, Chart, Madrid, from ?? Start, to ?? End, StatementMode.Standard, report);
        var spain = StatementLedger.Build(journal, Chart, Madrid, from ?? Start, to ?? End, StatementMode.Spain, report);
        standard.Issues.Should().BeEmpty();
        spain.Issues.Should().BeEmpty();
        return (standard, spain);
    }

    private static IReadOnlyList<StatementSource> AssertBoth((StatementPeriod Standard, StatementPeriod Spain) report,
        string standardLabel, string spainLabel, decimal amount)
    {
        var standard = Row(report.Standard, standardLabel);
        var spain = Row(report.Spain, spainLabel);
        standard.Amount.Should().Be(amount);
        spain.Amount.Should().Be(amount);
        spain.Sources.Should().BeEquivalentTo(standard.Sources);
        return standard.Sources;
    }

    private static StatementRow Row(StatementPeriod report, string label) =>
        report.Rows.Single(row => string.Equals(row.Label, label, StringComparison.Ordinal));

    private static IEnumerable<HoldedLedgerLineInfo> Entry(int number, LocalDate date, string type,
        params (int Account, decimal DebitLessCredit)[] postings) => Entry(number, Madrid.AtStartOfDay(date).ToInstant(), type, postings);

    private static IEnumerable<HoldedLedgerLineInfo> Entry(int number, Instant instant, string type,
        params (int Account, decimal DebitLessCredit)[] postings) => postings.Select((posting, line) =>
        new HoldedLedgerLineInfo(number, line, posting.Account, instant, type, null,
            Math.Max(0m, posting.DebitLessCredit), Math.Max(0m, -posting.DebitLessCredit)));
}
