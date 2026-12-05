using AwesomeAssertions;
using Humans.Users.Helpers;

namespace Humans.Users.Tests.Helpers;

public class ErasedAddressFingerprintTests
{
    [HumansTheory]
    [Xunit.InlineData(" Jane.Doe+news@GMAIL.com ")]
    [Xunit.InlineData("janedoe@googlemail.com")]
    [Xunit.InlineData("j.a.n.e.d.o.e@gmail.com")]
    public void Compute_GmailVariants_MatchOneFingerprint(string variant) =>
        ErasedAddressFingerprint.Compute(variant).Should().Equal(ErasedAddressFingerprint.Compute("janedoe@gmail.com"));

    [HumansFact]
    public void Compute_OtherDomainTag_IsADifferentMailbox() =>
        ErasedAddressFingerprint.Compute("jane+club@example.org")
            .Should().NotEqual(ErasedAddressFingerprint.Compute("jane@example.org"));

    [HumansTheory]
    [Xunit.InlineData("jane@nobodies.team", false)]
    [Xunit.InlineData("deleted-abc@deleted.local", false)]
    [Xunit.InlineData("", false)]
    [Xunit.InlineData("jane@example.org", true)]
    public void IsRecordable_ReissuedOrFakeAddress_IsSkipped(string email, bool recordable) =>
        ErasedAddressFingerprint.IsRecordable(email).Should().Be(recordable);
}
