using AwesomeAssertions;
using Humans.Base.Extensions;
using Humans.Email.Contracts;
using Humans.Email.Services;
using NSubstitute;

namespace Humans.Email.Tests.Services;

/// <summary>The gallery is built entirely from the registered <see cref="IEmailPreviewContributor"/>s.</summary>
public sealed class EmailPreviewGalleryTests
{
    private sealed class StubContributor(params string[] ids) : IEmailPreviewContributor
    {
        public List<EmailPreviewPersona> Asked { get; } = [];

        public IReadOnlyList<EmailPreviewSample> Samples(EmailPreviewPersona persona)
        {
            Asked.Add(persona);
            return [.. ids.Select(id => new EmailPreviewSample(id, $"Sample {id}",
                new EmailMessage(persona.Email, persona.Name, Guid.Empty, $"Subject {id}", "<p>Contributed</p>", id)))];
        }
    }

    private static Dictionary<string, List<EmailPreviewSample>> Render(params IEmailPreviewContributor[] contributors)
    {
        var composer = Substitute.For<IEmailBodyComposer>();
        composer.Compose(Arg.Any<string>(), Arg.Any<string?>())
            .Returns(call => ($"[wrapped]{call.ArgAt<string>(0)}", "plain"));

        return new EmailPreviewService(composer, contributors).RenderGallery();
    }

    [HumansFact]
    public void ContributedSamples_EveryCulture_Render()
    {
        var contributor = new StubContributor("assembly-vote-opened");

        var model = Render(contributor);

        contributor.Asked.Select(p => p.Culture).Should().BeEquivalentTo(CultureCatalog.SupportedCultureCodes);
        model.Keys.Should().BeEquivalentTo(CultureCatalog.SupportedCultureCodes);
        contributor.Asked.Should().AllSatisfy(p => p.Email.Should().NotBeNullOrWhiteSpace());
        foreach (var (culture, items) in model)
        {
            var sample = items.Should().ContainSingle(i => i.Id == "assembly-vote-opened").Subject;
            sample.Name.Should().Be("Sample assembly-vote-opened");
            sample.Message.Subject.Should().Be("Subject assembly-vote-opened");
            sample.Message.HtmlBody.Should().Be("[wrapped]<p>Contributed</p>", $"the gallery wraps contributed bodies too ({culture})");
        }
    }

    [HumansFact]
    public void EverySectionsSamples_ShareOneOrdinallySortedList()
    {
        var model = Render(new StubContributor("zeta-notice"), new StubContributor("alpha-notice"));

        model["en"].Select(i => i.Id).Should().Equal("alpha-notice", "zeta-notice");
    }
}
