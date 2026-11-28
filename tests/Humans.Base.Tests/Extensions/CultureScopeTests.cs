using System.Globalization;
using AwesomeAssertions;
using Humans.Base.Extensions;
using Xunit;

namespace Humans.Base.Tests.Extensions;

public class CultureScopeTests
{
    [HumansFact]
    public void CultureScope_Disposed_RestoresCultures()
    {
        var before = CultureInfo.CurrentCulture;
        var beforeUi = CultureInfo.CurrentUICulture;

        using (new CultureScope("de"))
        {
            CultureInfo.CurrentCulture.Name.Should().Be("de");
            CultureInfo.CurrentUICulture.Name.Should().Be("de");
        }

        CultureInfo.CurrentCulture.Should().BeSameAs(before);
        CultureInfo.CurrentUICulture.Should().BeSameAs(beforeUi);
    }

    [HumansTheory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("!!invalid!!")]
    public void CultureScope_BlankOrUnknown_KeepsAmbientCulture(string? culture)
    {
        var before = CultureInfo.CurrentCulture;

        using (new CultureScope(culture))
        {
            CultureInfo.CurrentCulture.Should().BeSameAs(before);
        }

        CultureInfo.CurrentCulture.Should().BeSameAs(before);
    }
}
