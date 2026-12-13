using AwesomeAssertions;
using Humans.Finance.Domain;
using Humans.Finance.Models;
using Humans.Finance.Services;
using Humans.Holded.Contracts;
using NodaTime;
using Xunit;

namespace Humans.Finance.Tests;

public class SupplierReconTests
{
    private static HoldedPurchaseDocInfo Doc(
        string id, string contact, decimal total, LocalDate date, string? contactId = null, string? number = null,
        string? description = null, string? notes = null, decimal? pending = null, bool approved = true) =>
        new(id, number ?? id, contact, contactId, description, date, total, approved, notes, [], null,
            $"https://app.holded.com/purchases/{id}", pending);

    private static List<SupplierDocVm> Docs(params HoldedPurchaseDocInfo[] docs) =>
        SupplierRecon.SupplierDocs(docs, new HashSet<string>(StringComparer.Ordinal));

    private static HoldedBankMovementDto Line(string id, LocalDate date, decimal amount, string status = "pending",
        string? text = null) =>
        new() { Id = id, Date = date, Amount = amount, Status = status, Description = text };

    private static readonly LocalDate June = new(2026, 6, 10);

    [HumansTheory]
    [InlineData("Cruz Roja", "Cruz Roja Española", true)]
    [InlineData("Módulos Orly, S.L.", "MODULOS ORLY", true)]
    [InlineData("TOI TOI", "Toi Toi & Dixi Sanitärsysteme", true)]
    [InlineData("Talleres Fandos", "Talleres García", false)]
    [InlineData("Cruz Roja", "", false)]
    public void NamesRelated_WordPrefix_IgnoresAccentsCaseLegalForm(string a, string b, bool related) =>
        SupplierRecon.NamesRelated(a, b).Should().Be(related);

    [HumansTheory]
    [InlineData("Presupuesto 2026-14", true)]
    [InlineData("FACTURA PROFORMA", true)]
    [InlineData("Pro-forma invoice", true)]
    [InlineData("Oferta alquiler", true)]
    [InlineData("Quote #3", true)]
    [InlineData("Estimate for fencing", true)]
    [InlineData("Offers", true)]
    [InlineData("Office supplies", false)]
    [InlineData("Factura F-2026-001", false)]
    public void IsProforma_QuoteWords_Matched(string text, bool expected) =>
        SupplierRecon.IsProforma(text).Should().Be(expected);

    [HumansFact]
    public void SupplierDocs_MemberOrPipelineDocs_LeftOut()
    {
        var bindings = new List<HoldedCreditorContact>
        {
            new() { HoldedContactId = "c-member", SupplierAccountNum = 41000001 },
        };
        var contacts = new List<HoldedContactDto>
        {
            new() { Id = "c-twin", Name = "Ana", SupplierAccountNum = 41000001 },
            new() { Id = "c-vendor", Name = "Vendor", SupplierAccountNum = 40000009 },
        };
        var members = SupplierRecon.MemberContactIds(bindings, contacts);

        var docs = SupplierRecon.SupplierDocs([
            Doc("bound", "Ana", 10m, June, "c-member"),
            Doc("twin", "Ana", 10m, June, "c-twin"),
            Doc("er", "Someone", 10m, June, "c-other", description: ExpenseRecon.DescriptionMarker + "Taxi"),
            Doc("pleo", "Merchant", 10m, June, number: PleoBooking.NumberPrefix + "abc"),
            Doc("vendor", "Vendor", 10m, June, "c-vendor"),
        ], members);

        docs.Select(d => d.Id).Should().Equal("vendor");
    }

    [HumansFact]
    public void Duplicates_ExactAmountFuzzyName_Grouped()
    {
        var docs = Docs(
            Doc("a", "Cruz Roja", 41_568.30m, June, "c1"),
            Doc("b", "Cruz Roja Española", 41_568.30m, June.PlusDays(20), "c2"),
            Doc("c", "Cruz Roja", 41_568.31m, June, "c1"),
            Doc("d", "Talleres Fandos", 41_568.30m, June, "c3"));

        var group = SupplierRecon.Duplicates(docs, 2026).Should().ContainSingle().Subject;

        group.Amount.Should().Be(41_568.30m);
        group.Docs.Select(d => d.Id).Should().BeEquivalentTo(["a", "b"]);
        group.NamesDiffer.Should().BeTrue();
        group.PaidVsPending.Should().BeFalse();
    }

    [HumansFact]
    public void Duplicates_PaidQuoteBesidePendingInvoice_FlaggedAcrossAnyGap()
    {
        var docs = Docs(
            Doc("offer", "TOI TOI", 69_398.34m, new LocalDate(2026, 2, 1), "t", number: "OF-1", pending: 0m),
            Doc("invoice", "TOI TOI", 69_398.34m, new LocalDate(2026, 9, 1), "t", number: "F-88", pending: 69_398.34m,
                description: "Alquiler cabinas"));
        docs[0].Should().Match<SupplierDocVm>(d => !d.IsProforma);

        var quoteDocs = Docs(
            Doc("offer", "TOI TOI", 69_398.34m, new LocalDate(2026, 2, 1), "t", notes: "Proforma cabinas", pending: 0m),
            Doc("invoice", "TOI TOI", 69_398.34m, new LocalDate(2026, 9, 1), "t", pending: 69_398.34m));

        SupplierRecon.Duplicates(docs, 2026).Should().BeEmpty("plain documents seven months apart are not one cost");
        var group = SupplierRecon.Duplicates(quoteDocs, 2026).Should().ContainSingle().Subject;
        group.HasProforma.Should().BeTrue();
        group.PaidVsPending.Should().BeTrue();
        group.Docs.Single(d => string.Equals(d.Id, "offer", StringComparison.Ordinal)).Payment.Should().Be(SupplierDocPayment.Paid);
        group.Docs.Single(d => string.Equals(d.Id, "invoice", StringComparison.Ordinal)).Payment.Should().Be(SupplierDocPayment.Unpaid);
    }

    [HumansFact]
    public void Duplicates_OnlyAnotherYear_Hidden()
    {
        var docs = Docs(
            Doc("a", "Alerta y Control", 17_961.47m, new LocalDate(2025, 6, 1)),
            Doc("b", "Alerta y Control", 17_961.47m, new LocalDate(2025, 7, 1)));

        SupplierRecon.Duplicates(docs, 2026).Should().BeEmpty();
        SupplierRecon.Duplicates(docs, 2025).Should().ContainSingle();
    }

    [HumansFact]
    public void BankLines_SepaOrTopUp_PairedElsewhere()
    {
        var feed = new[]
        {
            Line("sepa-id", June, -50m),
            Line("sepa-text", June, -40m, text: "TRANSFER 41000001 - NCA - Ana"),
            Line("topup", June.PlusDays(2), -500m),
            Line("topup-2", June.PlusDays(2), -500m),
            Line("topup-far", June.PlusDays(20), -700m),
        };

        var lines = SupplierRecon.BankLines(feed, new HashSet<string>(StringComparer.Ordinal) { "sepa-id" },
            [(June, 500m), (June.PlusDays(10), 700m)], []);

        lines.ToDictionary(l => l.MovementId, l => l.Kind, StringComparer.Ordinal).Should().BeEquivalentTo(
            new Dictionary<string, SupplierBankLineKind>(StringComparer.Ordinal)
            {
                ["sepa-id"] = SupplierBankLineKind.SepaPayout,
                ["sepa-text"] = SupplierBankLineKind.SepaPayout,
                ["topup"] = SupplierBankLineKind.PleoTopUp,
                ["topup-2"] = SupplierBankLineKind.Outgoing,
                ["topup-far"] = SupplierBankLineKind.Outgoing,
            }, "one load pays one line, and only within the Pleo match window");
    }

    [HumansFact]
    public void BankLines_ReconciledTopUp_KeepsItsLoad()
    {
        var feed = new[] { Line("done", June, -500m, "reconciled"), Line("open", June.PlusDays(1), -500m) };

        var lines = SupplierRecon.BankLines(feed, new HashSet<string>(StringComparer.Ordinal), [(June, 500m)], []);

        lines.Should().ContainSingle().Which.Should().Match<SupplierBankLine>(l =>
            string.Equals(l.MovementId, "open", StringComparison.Ordinal) && l.Kind == SupplierBankLineKind.Outgoing);
    }

    [HumansFact]
    public void BankLines_Outgoing_ListsOpenDocsOwingExactAmount()
    {
        var docs = Docs(
            Doc("open", "Agua SL", 743m, June, pending: 743m),
            Doc("other", "Agua SL", 743m, June, pending: 743m),
            Doc("paid", "Agua SL", 743m, June, pending: 0m),
            Doc("draft", "Agua SL", 743m, June, pending: 743m, approved: false),
            Doc("partial", "Agua SL", 1000m, June, pending: 120m));
        var feed = new[]
        {
            Line("water", June, -743m),
            Line("rest", June, -120m),
            Line("missing", June, -99.99m),
            Line("in", June, 250m),
        };

        var lines = SupplierRecon.BankLines(feed, new HashSet<string>(StringComparer.Ordinal), [], docs)
            .ToDictionary(l => l.MovementId, StringComparer.Ordinal);

        lines["water"].Candidates.Select(d => d.Id).Should().BeEquivalentTo(["open", "other"]);
        lines["rest"].Candidates.Select(d => d.Id).Should().Equal("partial");
        lines["missing"].Candidates.Should().BeEmpty();
        lines["in"].Should().Match<SupplierBankLine>(l => l.Kind == SupplierBankLineKind.Incoming && l.Candidates.Count == 0);

        var vm = new SupplierReconVm(2026, null, null, null, null, [], [], lines.Values.ToList());
        vm.MissingInvoices.Should().Be(1);
        vm.ToReview.Should().HaveCount(4);
    }
}
