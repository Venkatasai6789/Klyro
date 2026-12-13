using Klyro.Core.Authentication;
using Xunit;

namespace Klyro.UnitTests;

public class GoogleIdentityValidatorTests
{
    [Theory]
    [InlineData("john doe", "john@example.com", "John Doe")]
    [InlineData("JANE DOE", "jane@example.com", "Jane Doe")]
    [InlineData("Dr. Alice Smith", "alice@example.com", "Dr. Alice Smith")]
    [InlineData("", "alex.morgan@univ.edu", "Alex Morgan")]
    [InlineData(null, "p.venkatsai333@gmail.com", "P Venkatsai")]
    public void FormatCleanDisplayName_HandlesVariousInputs(string? raw, string email, string expected)
    {
        var result = GoogleIdentityValidator.FormatCleanDisplayName(raw, email);
        Assert.Equal(expected, result);
    }

    [Theory]
    [InlineData("p.venkatasai07@gmail.com", true)]
    [InlineData("venkatasai@gmail.com", true)]
    [InlineData("alex.morgan@univ.edu", true)]
    [InlineData("user.name+tag@sub.domain.co.uk", true)]
    [InlineData("student123@campus.edu", true)]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("   ", false)]
    [InlineData("not-an-email", false)]
    [InlineData("@gmail.com", false)]
    [InlineData("user@", false)]
    [InlineData("user@domain", false)]
    [InlineData("user@domain.c", false)]
    [InlineData("user with spaces@gmail.com", false)]
    [InlineData("user%name@gmail.com", false)]
    [InlineData("null@example.com", false)]
    [InlineData("user@gstatic.com", false)]
    [InlineData("user@googleapis.com", false)]
    [InlineData("https://www.gstatic.com/test", false)]
    [InlineData("javascript:alert(1)@test.com", false)]
    [InlineData("%.@.null,null,null,\"https://www.gstatic.com/_/mss/boq-identity/_/js/test\"]", false)]
    public void IsValidGoogleEmail_ValidatesStrictly(string? candidate, bool expected)
    {
        bool isValid = GoogleIdentityValidator.IsValidGoogleEmail(candidate);
        Assert.Equal(expected, isValid);
    }

    [Fact]
    public void FormatCleanDisplayName_RejectsGarbledRawNamesAndDerivesCleanly()
    {
        string garbled1 = "%";
        string garbled2 = "%.@.null";
        string garbled3 = "https://www.gstatic.com/something";

        Assert.Equal("P Venkatasai", GoogleIdentityValidator.FormatCleanDisplayName(garbled1, "p.venkatasai07@gmail.com"));
        Assert.Equal("P Venkatasai", GoogleIdentityValidator.FormatCleanDisplayName(garbled2, "p.venkatasai07@gmail.com"));
        Assert.Equal("P Venkatasai", GoogleIdentityValidator.FormatCleanDisplayName(garbled3, "p.venkatasai07@gmail.com"));

        var user = new AuthenticatedUser
        {
            Email = "p.venkatasai07@gmail.com",
            DisplayName = GoogleIdentityValidator.FormatCleanDisplayName(null, "p.venkatasai07@gmail.com")
        };
        Assert.Equal("P Venkatasai", user.DisplayName);
        Assert.Equal("PV", user.GetInitials());

        var userWithFullName = new AuthenticatedUser
        {
            Email = "p.venkatasai07@gmail.com",
            DisplayName = "Venkata Sai"
        };
        Assert.Equal("VS", userWithFullName.GetInitials());
    }
}
