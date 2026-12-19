using Humans.Governance.Contracts;
using Xunit;
using System.Net;
using Humans.Base.Extensions;
using System.Reflection;
using AwesomeAssertions;
using Humans.Email.Contracts;
using Humans.Governance.Domain;
using Humans.Governance.Services;
using Humans.Governance.Tests.Infrastructure;
using NodaTime;

namespace Humans.Governance.Tests.Services;

/// <summary>
/// Includes the gallery-coverage gate: every template <see cref="GovernanceEmails"/> can build has a sample in <see cref="GovernanceEmailPreviews"/>, so a new template cannot ship invisible.
/// </summary>
public sealed class GovernanceEmailsTests
{
    private static readonly LocalDateTime ClosesAt = new(2026, 4, 1, 18, 0);

    private static GovernanceEmails Create() => TestGovernanceEmails.Create();

    [HumansTheory]
    [MemberData(nameof(SupportedCultures.All), MemberType = typeof(SupportedCultures))]
    public void ApplicationDecisions_StampGovernanceCategory(string culture)
    {
        var emails = Create();

        var approved = emails.ApplicationApproved(Guid.NewGuid(), "a@x.com", "Alice", MembershipTier.Colaborador, culture);
        approved.Culture.Should().Be(culture);
        approved.RecipientEmail.Should().Be("a@x.com");
        approved.RecipientName.Should().Be("Alice");
        approved.TemplateName.Should().Be("application_approved");
        approved.Category.Should().Be(MessageCategory.Governance);
        approved.ReplyTo.Should().BeNull();

        var rejected = emails.ApplicationRejected(Guid.NewGuid(), "a@x.com", "Alice", MembershipTier.Asociado, "No", culture);
        rejected.Culture.Should().Be(culture);
        rejected.TemplateName.Should().Be("application_rejected");
        rejected.Category.Should().Be(MessageCategory.Governance);
    }

    [HumansTheory]
    [MemberData(nameof(SupportedCultures.All), MemberType = typeof(SupportedCultures))]
    public void TermRenewalReminder_FormatsExpiryInTheRecipientCulture(string culture)
    {
        using var callerCulture = new CultureScope("en");
        var expiry = new LocalDate(2026, 4, 1);
        string expectedDate;
        using (new CultureScope(culture))
            expectedDate = WebUtility.HtmlEncode(expiry.ToDate());

        var msg = Create().TermRenewalReminder(Guid.NewGuid(), "a@x.com", "Alice", "Colaborador", expiry, culture);

        msg.TemplateName.Should().Be("term_renewal_reminder");
        msg.Category.Should().Be(MessageCategory.Governance);
        msg.Culture.Should().Be(culture);
        msg.HtmlBody.Should().Contain(expectedDate);
    }

    [HumansFact]
    public void AssemblyVoteMail_IsAlwaysSend_SystemCategory()
    {
        var emails = Create();

        var opened = emails.AssemblyVoteOpened(Guid.NewGuid(), "a@x.com", "Alice", "Budget", ClosesAt, true, "/Governance/Votes/1", "en");
        opened.TemplateName.Should().Be("assembly_vote_opened");
        opened.Category.Should().Be(MessageCategory.System);

        var reminder = emails.AssemblyVoteReminder(Guid.NewGuid(), "a@x.com", "Alice", "Budget", ClosesAt, false, "/Governance/Votes/1", "en");
        reminder.TemplateName.Should().Be("assembly_vote_reminder");
        reminder.Category.Should().Be(MessageCategory.System);

        var cancelled = emails.AssemblyVoteCancelled(Guid.NewGuid(), "a@x.com", "Alice", "Budget", "Withdrawn", "en");
        cancelled.TemplateName.Should().Be("assembly_vote_cancelled");
        cancelled.Category.Should().Be(MessageCategory.System);
    }

    [HumansFact]
    public void AssemblyVoteOpened_BuildsAnAbsoluteVoteLink()
    {
        var msg = Create().AssemblyVoteOpened(Guid.NewGuid(), "a@x.com", "Alice", "Budget", ClosesAt, true, "/Governance/Votes/1", "en");

        msg.HtmlBody.Should().Contain("https://humans.example/Governance/Votes/1");
    }

    [HumansFact]
    public void EveryTemplateHasAPreviewSample()
    {
        var emails = Create();
        var templates = TemplateNames(emails);
        templates.Should().NotBeEmpty();

        var sampled = new GovernanceEmailPreviews(emails)
            .Samples(new EmailPreviewPersona("en", "Sally Smith", "sally@example.com"))
            .Select(s => s.Message.TemplateName);

        sampled.Should().BeEquivalentTo(templates,
            "every Governance template needs a row in /Email/EmailPreview");
    }

    [HumansFact]
    public void PreviewSampleIdsAreUnique()
    {
        var samples = new GovernanceEmailPreviews(Create())
            .Samples(new EmailPreviewPersona("en", "Sally Smith", "sally@example.com"));

        samples.Select(s => s.Id).Should().OnlyHaveUniqueItems();
    }

    /// <summary>
    /// Every template the builder can produce, found by reflection rather than listed, so a
    /// template added without a gallery sample fails <see cref="EveryTemplateHasAPreviewSample"/>.
    /// </summary>
    private static IReadOnlyList<string> TemplateNames(GovernanceEmails emails) =>
    [
        .. typeof(GovernanceEmails)
            .GetMethods(BindingFlags.Public | BindingFlags.Instance)
            .Where(m => m.ReturnType == typeof(EmailMessage))
            .Select(m => ((EmailMessage)m.Invoke(emails, [.. m.GetParameters().Select(SampleArgument)])!).TemplateName),
    ];

    private static object SampleArgument(ParameterInfo parameter)
    {
        var type = parameter.ParameterType;
        if (type == typeof(Guid)) return Guid.NewGuid();
        if (type == typeof(string)) return string.Equals(parameter.Name, "culture", StringComparison.Ordinal) ? "en" : "sample";
        if (type == typeof(bool)) return true;
        if (type == typeof(MembershipTier)) return MembershipTier.Colaborador;
        if (type == typeof(LocalDateTime)) return ClosesAt;
        if (type == typeof(LocalDate)) return ClosesAt.Date;
        if (type == typeof(IReadOnlyList<(string Title, AssemblyVoteKind Kind, RequiredMajority Majority)>))
            return new List<(string, AssemblyVoteKind, RequiredMajority)> { ("sample", AssemblyVoteKind.YesNo, RequiredMajority.Simple) };
        if (type == typeof(IReadOnlyList<(string Title, IReadOnlyList<string> Candidates)>))
            return new List<(string, IReadOnlyList<string>)> { ("sample", ["ana"]) };
        if (type == typeof(IReadOnlyList<string>)) return new List<string> { "sample" };
        throw new NotSupportedException(
            $"GovernanceEmails.{parameter.Member.Name} takes a {type.Name}; teach this test how to sample one.");
    }

    [HumansTheory]
    [InlineData("https://meet.example/ga", "<a href=\"https://meet.example/ga\">https://meet.example/ga</a>")]
    [InlineData("Espacio <Nobodies>", "Espacio &lt;Nobodies&gt;")]
    [InlineData("javascript:alert(1)", "javascript:alert(1)")]
    public void GeneralAssemblyAnnounced_Place_LinksOnlyHttpUrls(string place, string expected)
    {
        var message = Create().GeneralAssemblyAnnounced(
            Guid.NewGuid(), "a@x.com", "Alice", ClosesAt, place, "", [], "/Governance/Assembly/x", "en");

        message.HtmlBody.Should().Contain($" at {expected}</p>");
    }
}
