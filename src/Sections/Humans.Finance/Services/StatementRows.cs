using Humans.Finance.Models;
using static Humans.Finance.Services.StatementLedger;

namespace Humans.Finance.Services;

/// <summary>Both presentations use the same signed postings. The fixed row order also aligns periods
/// where an account was used in only one year. Suppress empty detail rows only after pairing.</summary>
internal static class StatementRows
{
    internal static IReadOnlyList<StatementRow> Build(
        StatementMode mode, StatementReport report, List<StatementSource> opening, List<StatementSource> closing,
        List<StatementSource> movement, List<(CashActivity Activity, StatementSource Source)> flows, bool hasHistory,
        List<StatementIssue> issues)
    {
        var rows = new List<StatementRow>();
        var es = mode == StatementMode.Spain;
        if (report == StatementReport.Balance)
            Balance(rows, closing, es);
        if (report == StatementReport.Income)
            Income(rows, movement, es);
        if (report == StatementReport.NetAssets || (report == StatementReport.Income && es))
            NetAssets(rows, opening, closing, movement, es, hasHistory);
        if (report == StatementReport.Cash)
        {
            if (es) Notes(rows, opening, closing, movement, hasHistory);
            Cash(rows, opening, closing, movement, flows, es, hasHistory, issues);
        }
        return rows;
    }

    private static BalanceLine Line(StatementSource s) => Position(s.Account, s.Amount);
    private static bool Equity(StatementSource s) => Line(s) is >= BalanceLine.Fund and <= BalanceLine.Grants;
    private static decimal Sum(IEnumerable<StatementSource> sources) => sources.Sum(s => s.Amount);
    private static StatementSource Reverse(StatementSource s) => s with { Amount = -s.Amount };

    private static void Balance(List<StatementRow> rows, List<StatementSource> closing, bool es)
    {
        var group = es ? "Activo" : "Assets";
        var balances = closing.ToLookup(Line);
        decimal Add(BalanceLine key, string standard, string spain)
        {
            var amounts = balances[key].Select(s => key <= BalanceLine.Cash ? Reverse(s) : s).ToList();
            var value = Sum(amounts);
            rows.Add(new(group, es ? spain : standard, value, amounts));
            return value;
        }
        void Total(string standard, string spain, decimal value) => rows.Add(new(group, es ? spain : standard, value, [], true));

        var fixedAssets = Add(BalanceLine.Intangible, "Intangible assets", "A.I · Inmovilizado intangible")
            + Add(BalanceLine.Tangible, "Property and equipment", "A.III · Inmovilizado material")
            + Add(BalanceLine.Property, "Investment property", "A.IV · Inversiones inmobiliarias")
            + Add(BalanceLine.LongInvestment, "Other long-term assets", "A.II, V–VI · Patrimonio histórico e inversiones")
            + Add(BalanceLine.DeferredTaxAsset, "Deferred tax assets", "A.VII · Activos por impuesto diferido");
        Total("Non-current assets", "A · Activo no corriente", fixedAssets);
        var current = Add(BalanceLine.HeldForSale, "Assets held for sale", "B.I · Activos para la venta")
            + Add(BalanceLine.Stock, "Inventory and supplier advances", "B.II · Existencias y anticipos")
            + Add(BalanceLine.Users, "Receivables from activities", "B.III · Usuarios y otros deudores de la actividad propia")
            + Add(BalanceLine.Debtors, "Receivables including Stripe", "B.IV · Deudores comerciales y otros, incluido Stripe")
            + Add(BalanceLine.TaxAsset, "Tax receivables and input VAT", "B.IV · Créditos fiscales e IVA soportado")
            + Add(BalanceLine.ShortInvestment, "Short-term investments", "B.V–VI · Inversiones financieras a corto plazo")
            + Add(BalanceLine.Prepayments, "Prepayments", "B.VII · Periodificaciones")
            + Add(BalanceLine.Cash, "Cash and cash equivalents", "B.VIII · Efectivo y equivalentes");
        Total("Current assets", "B · Activo corriente", current);
        Total("Total assets", "Total activo", fixedAssets + current);

        group = es ? "Patrimonio neto" : "Net assets";
        var funds = Add(BalanceLine.Fund, "Association fund", "A-1.I · Fondo social")
            + Add(BalanceLine.Reserves, "Reserves", "A-1.II · Reservas")
            + Add(BalanceLine.Contributions, "Other contributions", "A-1 · Otras aportaciones")
            + Add(BalanceLine.Retained, "Accumulated surplus or deficit", "A-1.III · Excedentes anteriores")
            + Add(BalanceLine.Result, "Unallocated result including open income accounts", "A-1.IV · Excedente pendiente, incluidas cuentas abiertas");
        if (es) Total("Own funds", "A-1 · Fondos propios", funds);
        var equity = funds + Add(BalanceLine.Adjustments, "Valuation and direct adjustments", "A-2 · Ajustes de valor e imputaciones pendientes")
            + Add(BalanceLine.Grants, "Capital grants and donations", "A-3 · Subvenciones, donaciones y legados");
        Total("Net assets", "A · Patrimonio neto", equity);

        group = es ? "Pasivo" : "Liabilities";
        var longTerm = Add(BalanceLine.LongProvisions, "Long-term provisions", "B.I · Provisiones a largo plazo")
            + Add(BalanceLine.LongDebt, "Long-term debt", "B.II–III · Deudas a largo plazo")
            + Add(BalanceLine.DeferredTaxLiability, "Deferred tax liabilities", "B.IV · Pasivos por impuesto diferido")
            + Add(BalanceLine.LongDeferrals, "Long-term deferrals", "B.V · Periodificaciones a largo plazo");
        Total("Non-current liabilities", "B · Pasivo no corriente", longTerm);
        var shortTerm = Add(BalanceLine.ShortProvisions, "Short-term provisions", "C.II · Provisiones a corto plazo")
            + Add(BalanceLine.ShortDebt, "Short-term debt", "C.I, III–IV · Deudas a corto plazo y pasivos vinculados")
            + Add(BalanceLine.Beneficiaries, "Amounts due to beneficiaries", "C.V · Beneficiarios acreedores")
            + Add(BalanceLine.Payables, "Supplier and other payables", "C.VI · Acreedores comerciales y otros")
            + Add(BalanceLine.TaxLiability, "Taxes due and output VAT", "C.VI · Deudas fiscales e IVA repercutido")
            + Add(BalanceLine.Deferrals, "Deferred income", "C.VII · Periodificaciones a corto plazo");
        Total("Current liabilities", "C · Pasivo corriente", shortTerm);
        Total("Total liabilities", "Total pasivo", longTerm + shortTerm);
        Total("Liabilities and net assets", "Total patrimonio neto y pasivo", longTerm + shortTerm + equity);
        group = es ? "Comprobación" : "Reconciliation";
        Total("Assets less liabilities and net assets", "Activo menos pasivo y patrimonio neto", fixedAssets + current - longTerm - shortTerm - equity);
    }

    private static void Income(List<StatementRow> rows, List<StatementSource> movement, bool es)
    {
        var nominal = movement.Where(s => IsResult(s.Account)).ToList();
        if (!es)
        {
            var income = nominal.Where(s => s.Account >= 70000000).ToList();
            var costs = nominal.Where(s => s.Account < 70000000).ToList();
            rows.Add(new("Period result", "Income", Sum(income), income, true));
            rows.Add(new("Period result", "Expenses", Sum(costs), costs, true));
        }
        var groups = nominal.ToLookup(s => Result(s.Account));
        var group = es ? "A · Actividad" : "Operating breakdown";
        void Add(IncomeLine key, string standard, string spain)
        {
            var sources = groups[key].ToList();
            rows.Add(new(group, es ? spain : standard, Sum(sources), sources));
        }
        void Total(string standard, string spain, decimal value) => rows.Add(new(group, es ? spain : standard, value, [], true));

        Add(IncomeLine.Dues, "Dues", "1a · Cuotas");
        Add(IncomeLine.Users, "User contributions", "1b · Aportaciones de usuarios");
        Add(IncomeLine.Sponsors, "Fundraising and sponsorship", "1c · Promociones, patrocinio y colaboraciones");
        Add(IncomeLine.Grants, "Operating grants and donations", "1d–e · Subvenciones, donaciones y reintegros");
        Add(IncomeLine.Sales, "Sales and services", "2 · Ventas e ingresos mercantiles");
        Add(IncomeLine.Aid, "Aid and collaboration", "3 · Ayudas y otros gastos");
        Add(IncomeLine.Stock, "Change in inventories", "4 · Variación de existencias");
        Add(IncomeLine.OwnWork, "Capitalised work", "5 · Trabajos para el activo");
        Add(IncomeLine.Purchases, "Supplies", "6 · Aprovisionamientos");
        Add(IncomeLine.OtherIncome, "Other operating income", "7 · Otros ingresos");
        Add(IncomeLine.Staff, "Staff", "8 · Personal");
        Add(IncomeLine.Services, "External services", "9a · Servicios exteriores");
        Add(IncomeLine.OtherCosts, "Other operating costs", "9b–d · Tributos y otros gastos");
        Add(IncomeLine.Depreciation, "Depreciation and amortisation", "10 · Amortización");
        Add(IncomeLine.Releases, "Capital grants released", "11 · Traspasos de subvenciones y donaciones");
        Add(IncomeLine.Provisions, "Provisions released", "12 · Exceso de provisiones");
        Add(IncomeLine.Disposals, "Fixed asset impairments and disposals", "13 · Deterioro y enajenaciones de inmovilizado");
        Add(IncomeLine.Other, "Result pending classification", "Pendiente de clasificación");
        var finance = Sum(nominal.Where(s => Result(s.Account) is >= IncomeLine.FinanceIncome and <= IncomeLine.Instruments));
        var beforeTax = Sum(nominal) - Sum(groups[IncomeLine.Tax]);
        Total("Operating result", "A.1 · Excedente de la actividad", beforeTax - finance);
        group = es ? "Resultado financiero e impuestos" : "Finance and tax";
        Add(IncomeLine.FinanceIncome, "Financial income", "14 · Ingresos financieros");
        Add(IncomeLine.FinanceCost, "Finance costs", "15 · Gastos financieros");
        Add(IncomeLine.FairValue, "Fair value changes", "16 · Valor razonable");
        Add(IncomeLine.Exchange, "Exchange differences", "17 · Diferencias de cambio");
        Add(IncomeLine.Instruments, "Financial instruments", "18 · Deterioro y enajenaciones financieras");
        Total("Financial result", "A.2 · Excedente financiero", finance);
        Total("Result before tax", "A.3 · Excedente antes de impuestos", beforeTax);
        Add(IncomeLine.Tax, "Income tax", "19 · Impuestos sobre beneficios");
        if (es)
        {
            rows.Add(new(group, "A.4 · Operaciones continuadas por separar", null, []));
            rows.Add(new(group, "B.20 · Operaciones interrumpidas por revisar", null, []));
        }
        Total("Surplus or deficit", "A.5 · Excedente del ejercicio", Sum(nominal));
    }

    private static void NetAssets(List<StatementRow> rows, List<StatementSource> opening, List<StatementSource> closing,
        List<StatementSource> movement, bool es, bool hasHistory)
    {
        var group = es ? "Variación del patrimonio neto" : "Changes in net assets";
        var start = opening.Where(Equity).ToList();
        var end = closing.Where(Equity).ToList();
        var changes = movement.Where(Equity).ToList();
        void Add(string standard, string spain, Func<StatementSource, bool> include)
        {
            var sources = changes.Where(include).ToList();
            rows.Add(new(group, es ? spain : standard, Sum(sources), sources));
        }

        rows.Add(new(group, es ? "Patrimonio inicial" : "Opening net assets", hasHistory ? Sum(start) : null, start, true));
        if (!es) Add("Surplus or deficit", "", s => IsResult(s.Account));
        Add("Recognised directly in net assets", "C · Imputación directa", s => Direct(s) && !Reclassified(s));
        Add("Reclassified to surplus", "D · Reclasificaciones al excedente", Reclassified);
        if (es)
        {
            rows.Add(new(group, "E · Imputación neta", Sum(changes.Where(Direct)), [], true));
            rows.Add(new(group, "F · Cambios de criterio por revisar", null, []));
            rows.Add(new(group, "G · Errores por revisar", null, []));
        }
        Add("Association fund movements", "H · Variación del fondo social", s => Line(s) == BalanceLine.Fund);
        Add("Reserve movements", "I · Movimientos de reservas", s => Line(s) == BalanceLine.Reserves);
        Add("Allocation of prior results", "I · Aplicación de excedentes", s => Line(s) == BalanceLine.Retained || s.Account / 100000 == 129);
        Add("Other contributions", "I · Otras aportaciones", s => Line(s) == BalanceLine.Contributions);
        Add("Grants and valuation movements", "I · Variación directa en cuentas 13", s => Line(s) is BalanceLine.Adjustments or BalanceLine.Grants && !Direct(s));
        rows.Add(new(group, es ? "J · Variación total" : "Change in net assets", Sum(changes), [], true));
        rows.Add(new(group, es ? "Patrimonio final" : "Closing net assets", Sum(end), end, true));
        rows.Add(new(group, es ? "Diferencia sin conciliar" : "Unreconciled difference", hasHistory ? Sum(end) - Sum(start) - Sum(changes) : null, [], true));

        static bool Direct(StatementSource s) => s.Account is >= 80000000 and < 100000000;
        static bool Reclassified(StatementSource s) => s.Account / 100000 is 802 or 812 or 836 or 837 or 840 or 841 or 842 or 902 or 912 or 993 or 994;
    }

    private static void Notes(List<StatementRow> rows, List<StatementSource> opening, List<StatementSource> closing,
        List<StatementSource> movement, bool hasHistory)
    {
        const string group = "Memoria · Importes contables para revisión";
        void Add(string label, IEnumerable<StatementSource> sources, bool known = true)
        {
            var detail = sources.ToList();
            rows.Add(new(group, label, known ? Sum(detail) : null, detail));
        }
        static bool OwnFunds(StatementSource s) => Line(s) is >= BalanceLine.Fund and <= BalanceLine.Result;
        Add("3 · Excedente pendiente de aplicación", movement.Where(s => IsResult(s.Account)));
        Add("11 · Saldo de usuarios y otros deudores", closing.Where(s => Line(s) == BalanceLine.Users).Select(Reverse));
        Add("12 · Saldo de beneficiarios acreedores", closing.Where(s => Line(s) == BalanceLine.Beneficiaries));
        Add("13 · Fondos propios al inicio", opening.Where(OwnFunds), hasHistory);
        Add("13 · Movimiento de reservas", movement.Where(s => Line(s) == BalanceLine.Reserves));
        Add("13 · Fondos propios al cierre", closing.Where(OwnFunds));
        Add("16 · IVA soportado pendiente", closing.Where(s => s.Account / 100000 == 472).Select(Reverse));
        Add("16 · IVA repercutido pendiente", closing.Where(s => s.Account / 100000 == 477));
    }

    private static void Cash(List<StatementRow> rows, List<StatementSource> opening, List<StatementSource> closing,
        List<StatementSource> movement, List<(CashActivity Activity, StatementSource Source)> flows, bool es, bool hasHistory,
        List<StatementIssue> issues)
    {
        var start = opening.Where(s => StatementCash.IsCash(s.Account)).Select(Reverse).ToList();
        var end = closing.Where(s => StatementCash.IsCash(s.Account)).Select(Reverse).ToList();
        var group = es ? "30.A · Actividad de explotación" : "Operating activities";
        void Add(string label, List<StatementSource> sources) => rows.Add(new(group, label, Sum(sources), sources));
        void Flow(string standard, string spain, CashActivity kind, int sign = 0) =>
            Add(es ? spain : standard, flows.Where(f => f.Activity == kind && (sign == 0 || Math.Sign(f.Source.Amount) == sign))
                .Select(f => f.Source).ToList());

        var operating = flows.Where(f => f.Activity == CashActivity.Operating).Sum(f => f.Source.Amount);
        if (es)
        {
            var profit = movement.Where(s => IsResult(s.Account) && Result(s.Account) != IncomeLine.Tax).ToList();
            var adjustments = profit.Where(s => Result(s.Account) is IncomeLine.Depreciation or IncomeLine.Disposals
                or IncomeLine.Releases or IncomeLine.Provisions or IncomeLine.FinanceIncome or IncomeLine.FinanceCost
                or IncomeLine.Exchange or IncomeLine.Instruments or IncomeLine.FairValue).Select(Reverse).ToList();
            // Income tax is shown on its own cash line. Including the tax creditor here would count it twice.
            var working = movement.Where(s => s.Account / 100000 != 473 && s.Account / 10000 is not (4709 or 4752))
                .Where(s => Line(s) is BalanceLine.Stock or BalanceLine.Users or BalanceLine.Debtors
                or BalanceLine.TaxAsset or BalanceLine.Prepayments or BalanceLine.Beneficiaries or BalanceLine.Payables
                or BalanceLine.TaxLiability or BalanceLine.Deferrals).ToList();
            Add("1 · Excedente antes de impuestos", profit);
            Add("2 · Ajustes del resultado identificados", adjustments);
            Add("3 · Cambios en el capital corriente", working);
            var difference = operating - Sum(profit) - Sum(adjustments) - Sum(working);
            rows.Add(new(group, "Diferencia con los cobros y pagos por explicar", difference, [], true));
            if (difference != 0m)
                issues.Add(new("Note 30 indirect calculation differs from operating cash. Review working capital, taxes and non-cash entries.", Difference: difference));
        }
        else
        {
            Flow("Operating receipts", "", CashActivity.Operating, 1);
            Flow("Operating payments", "", CashActivity.Operating, -1);
        }
        Flow("Interest paid", "4a · Pagos de intereses", CashActivity.InterestPaid);
        Flow("Dividends received", "4b · Cobros de dividendos", CashActivity.Dividends);
        Flow("Interest received", "4c · Cobros de intereses", CashActivity.InterestReceived);
        Flow("Income tax paid or refunded", "4d · Impuesto sobre beneficios", CashActivity.IncomeTax);
        var operatingSources = flows.Where(f => f.Activity is CashActivity.Operating or CashActivity.InterestPaid
            or CashActivity.InterestReceived or CashActivity.Dividends or CashActivity.IncomeTax).Select(f => f.Source).ToList();
        rows.Add(new(group, es ? "5 · Flujo de explotación observado" : "Net operating cash flow", Sum(operatingSources), operatingSources, true));
        group = es ? "30.B–C · Inversión y financiación" : "Investing and financing";
        Flow("Investment purchases", "6 · Pagos por inversiones", CashActivity.Investing, -1);
        Flow("Investment receipts", "7 · Cobros por desinversiones", CashActivity.Investing, 1);
        rows.Add(new(group, es ? "8 · Flujo de inversión" : "Net investing cash flow", flows.Where(f => f.Activity == CashActivity.Investing).Sum(f => f.Source.Amount), [], true));
        Flow("Financing receipts", "Cobros de financiación", CashActivity.Financing, 1);
        Flow("Financing payments", "Pagos de financiación", CashActivity.Financing, -1);
        rows.Add(new(group, es ? "Flujo de financiación" : "Net financing cash flow", flows.Where(f => f.Activity == CashActivity.Financing).Sum(f => f.Source.Amount), [], true));
        group = es ? "30.D–E · Conciliación de efectivo" : "Cash reconciliation";
        Flow("Exchange effect", "D · Efecto del tipo de cambio", CashActivity.Exchange);
        Flow("Unclassified cash", "Pendiente de clasificación", CashActivity.Unclassified);
        var change = flows.Sum(f => f.Source.Amount);
        rows.Add(new(group, es ? "Efectivo inicial" : "Opening cash", hasHistory ? Sum(start) : null, start, true));
        rows.Add(new(group, es ? "E · Variación neta" : "Net cash change", change, [], true));
        rows.Add(new(group, es ? "Efectivo final" : "Closing cash", Sum(end), end, true));
        rows.Add(new(group, es ? "Diferencia sin conciliar" : "Unreconciled difference", hasHistory ? Sum(end) - Sum(start) - change : null, [], true));
    }
}
