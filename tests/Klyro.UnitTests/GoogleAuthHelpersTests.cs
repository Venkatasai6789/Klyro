using Klyro.Core.Authentication;
using Xunit;

namespace Klyro.UnitTests;

public class GoogleAuthHelpersTests
{
    [Theory]
    [InlineData("https://lh3.googleusercontent.com/a/ACg8ocTestToken=s96-c", 192, "https://lh3.googleusercontent.com/a/ACg8ocTestToken=s192-c")]
    [InlineData("https://lh3.googleusercontent.com/a/ACg8ocTestToken=s64", 192, "https://lh3.googleusercontent.com/a/ACg8ocTestToken=s192-c")]
    [InlineData("https://example.com/avatar=s96-c", 192, "https://example.com/avatar=s96-c")]
    [InlineData("https://lh3.googleusercontent.com/a/plain-url-no-size", 192, "https://lh3.googleusercontent.com/a/plain-url-no-size")]
    [InlineData(null, 192, null)]
    [InlineData("   ", 192, null)]
    public void UpgradeGoogleAvatarUrl_UpgradesOnlyGoogleUserContentUrls(string? input, int size, string? expected)
    {
        Assert.Equal(expected, GoogleAuthHelpers.UpgradeGoogleAvatarUrl(input, size));
    }

    [Fact]
    public void ComputeAvatarCacheFileName_IsDeterministicAndChangesPerUrl()
    {
        string f1 = GoogleAuthHelpers.ComputeAvatarCacheFileName("https://lh3.googleusercontent.com/a/photoA=s96-c");
        string f2 = GoogleAuthHelpers.ComputeAvatarCacheFileName("https://lh3.googleusercontent.com/a/photoA=s96-c");
        string f3 = GoogleAuthHelpers.ComputeAvatarCacheFileName("https://lh3.googleusercontent.com/a/photoB=s96-c");

        Assert.Equal(f1, f2);
        Assert.NotEqual(f1, f3);
        Assert.StartsWith("avatar_", f1);
        Assert.EndsWith(".img", f1);
    }

    [Theory]
    [InlineData("https://accounts.google.com/o/oauth2/v2/auth?client_id=abc", true)]
    [InlineData("https://accounts.google.com/o/oauth2/auth?client_id=abc", true)]
    [InlineData("https://accounts.google.com/ServiceLogin?continue=https://docs.google.com", true)]
    [InlineData("https://accounts.google.com/AccountChooser?continue=https://www.codechef.com", true)]
    [InlineData("https://accounts.google.com/o/oauth2/v2/auth?client_id=abc&login_hint=user@gmail.com", false)]
    [InlineData("https://accounts.google.com/v3/signin/challenge/pwd?TL=123", false)]
    [InlineData("https://accounts.google.com/signin/oauth/consent?authuser=0", false)]
    [InlineData("https://accounts.google.com/CheckCookie?continue=https://myaccount.google.com", false)]
    [InlineData("https://www.codechef.com/login", false)]
    [InlineData(null, false)]
    public void ShouldInjectLoginHint_TargetsOnlyInitialGoogleEntryUrls(string? uri, bool expected)
    {
        Assert.Equal(expected, GoogleAuthHelpers.ShouldInjectLoginHint(uri));
    }

    [Theory]
    [InlineData("https://accounts.google.com/o/oauth2/v2/auth?client_id=123", true)]
    [InlineData("https://accounts.google.com/gsi/select?client_id=123", true)]
    [InlineData("https://accounts.google.com/signin/oauth/id?authuser=0", true)]
    [InlineData("https://www.codechef.com/oauth/google", true)]
    [InlineData("https://www.codechef.com/problems/TEST", false)]
    [InlineData("https://evil.example.com/o/oauth2/v2/auth", false)]
    [InlineData("http://accounts.google.com/o/oauth2/v2/auth", false)]
    public void IsGoogleOAuthPopupUri_MatchesOnlyAllowlistedOAuthPopups(string? uri, bool expected)
    {
        Assert.Equal(expected, GoogleAuthHelpers.IsGoogleOAuthPopupUri(uri));
    }
}
