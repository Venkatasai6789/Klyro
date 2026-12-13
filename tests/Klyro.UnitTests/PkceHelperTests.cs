using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Klyro.Core.Authentication;
using Xunit;

namespace Klyro.UnitTests;

public class PkceHelperTests
{
    private sealed class StubHttpMessageHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _handler;

        public StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> handler)
        {
            _handler = handler;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            return Task.FromResult(_handler(request));
        }
    }

    private static string CreateMockJwt(string payloadJson)
    {
        string headerJson = """{"alg":"RS256","kid":"mock_key"}""";
        string headerB64 = PkceHelper.Base64UrlEncode(Encoding.UTF8.GetBytes(headerJson));
        string payloadB64 = PkceHelper.Base64UrlEncode(Encoding.UTF8.GetBytes(payloadJson));
        string sigB64 = PkceHelper.Base64UrlEncode(new byte[] { 1, 2, 3, 4 });
        return $"{headerB64}.{payloadB64}.{sigB64}";
    }

    [Fact]
    public void GenerateCodeVerifier_ReturnsUrlSafeHighEntropyString()
    {
        string verifier = PkceHelper.GenerateCodeVerifier();

        Assert.NotNull(verifier);
        Assert.InRange(verifier.Length, 43, 128);

        foreach (char c in verifier)
        {
            bool isAllowed = char.IsLetterOrDigit(c) || c == '-' || c == '_' || c == '.' || c == '~';
            Assert.True(isAllowed, $"Character '{c}' is not RFC 7636 URL-safe.");
        }
    }

    [Fact]
    public void GenerateState_ReturnsHighEntropyUniqueUrlSafeValues()
    {
        string s1 = PkceHelper.GenerateState();
        string s2 = PkceHelper.GenerateState();

        Assert.NotEqual(s1, s2);
        Assert.InRange(s1.Length, 22, 128);
        Assert.DoesNotContain("+", s1);
        Assert.DoesNotContain("/", s1);
        Assert.DoesNotContain("=", s1);
    }

    [Fact]
    public void GenerateCodeChallenge_ProducesDeterministicSha256Base64Url()
    {
        // RFC 7636 Appendix B test vector
        string testVerifier = "dBjftJeZ4CVP-mB92K27uhbUJU1p1r_wW1gFWFOEjXk";
        string expectedChallenge = "E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM";

        string challenge = PkceHelper.GenerateCodeChallenge(testVerifier);

        Assert.Equal(expectedChallenge, challenge);
    }

    [Fact]
    public void Base64Url_RoundTrip_PreservesArbitraryBytes()
    {
        byte[] original = new byte[] { 0, 1, 255, 128, 64, 32, 16, 8, 4, 2, 1 };
        string encoded = PkceHelper.Base64UrlEncode(original);

        Assert.DoesNotContain("+", encoded);
        Assert.DoesNotContain("/", encoded);
        Assert.DoesNotContain("=", encoded);

        byte[] decoded = PkceHelper.Base64UrlDecode(encoded);
        Assert.Equal(original, decoded);
    }

    [Fact]
    public void ParseGoogleIdToken_WithValidJwtClaimsAndMatchingAudience_ExtractsAuthenticCandidateProfile()
    {
        string clientId = "test-client-id.apps.googleusercontent.com";
        string payloadJson = $$"""
        {
            "iss": "https://accounts.google.com",
            "aud": "{{clientId}}",
            "sub": "109876543210987654321",
            "email": "exam.candidate@university.edu",
            "email_verified": true,
            "name": "Jane Candidate",
            "given_name": "Jane",
            "family_name": "Candidate",
            "picture": "https://lh3.googleusercontent.com/a/mock-photo",
            "hd": "university.edu"
        }
        """;

        string mockJwt = CreateMockJwt(payloadJson);
        var user = PkceHelper.ParseGoogleIdToken(mockJwt, clientId);

        Assert.NotNull(user);
        Assert.Equal("exam.candidate@university.edu", user.Email);
        Assert.Equal("Jane Candidate", user.DisplayName);
        Assert.Equal("109876543210987654321", user.Id);
        Assert.Equal("109876543210987654321", user.GoogleSub);
        Assert.Equal("https://lh3.googleusercontent.com/a/mock-photo", user.PhotoUrl);
        Assert.Equal("JC", user.GetInitials());
        Assert.True(user.VerifiedEmail);
    }

    [Fact]
    public void ParseGoogleIdToken_WithInvalidIssuerOrMismatchedAudience_Throws()
    {
        string badIssuerJwt = CreateMockJwt("""{"iss":"https://evil.example.com","aud":"abc.apps.googleusercontent.com","sub":"1","email":"a@b.com"}""");
        Assert.Throws<InvalidOperationException>(() => PkceHelper.ParseGoogleIdToken(badIssuerJwt, "abc.apps.googleusercontent.com"));

        string badAudJwt = CreateMockJwt("""{"iss":"https://accounts.google.com","aud":"other.apps.googleusercontent.com","sub":"1","email":"a@b.com"}""");
        Assert.Throws<InvalidOperationException>(() => PkceHelper.ParseGoogleIdToken(badAudJwt, "expected.apps.googleusercontent.com"));
    }

    [Fact]
    public void GoogleOAuthConfiguration_BuildsValidAuthorizationUrlWithEphemeralLoopbackAndAccountChooser()
    {
        var config = new GoogleOAuthConfiguration
        {
            ClientId = "test-client-id.apps.googleusercontent.com",
            Scopes = "openid email profile"
        };

        string redirectUri = "http://127.0.0.1:49215/auth/callback";
        string challenge = "test_challenge_hash";
        string state = "random_csrf_token";

        string url = config.BuildAuthorizationUrl(redirectUri, challenge, state);

        Assert.StartsWith("https://accounts.google.com/o/oauth2/v2/auth", url);
        Assert.Contains("client_id=test-client-id.apps.googleusercontent.com", url);
        Assert.Contains("redirect_uri=" + Uri.EscapeDataString(redirectUri), url);
        Assert.Contains("response_type=code", url);
        Assert.Contains("code_challenge=" + challenge, url);
        Assert.Contains("code_challenge_method=S256", url);
        Assert.Contains("state=" + state, url);
        Assert.Contains("access_type=offline", url);
        Assert.Contains("prompt=" + Uri.EscapeDataString("select_account consent"), url);
    }

    [Theory]
    [InlineData("", false)]
    [InlineData("   ", false)]
    [InlineData("406964657835-aq8lmja8j9nmbfbs8s2vmqnoajvd4nv5.apps.googleusercontent.com", false)]
    [InlineData("dummy-client-id.apps.googleusercontent.com", false)]
    [InlineData("placeholder-id.apps.googleusercontent.com", false)]
    [InlineData("YOUR_CLIENT_ID.apps.googleusercontent.com", false)]
    [InlineData("not-a-google-client-id", false)]
    [InlineData("my-real-client-12345.apps.googleusercontent.com", true)]
    public void GoogleOAuthConfiguration_HasValidClientId_ValidatesProperly(string clientId, bool expectedValid)
    {
        var config = new GoogleOAuthConfiguration { ClientId = clientId };
        Assert.Equal(expectedValid, config.HasValidClientId);
    }

    [Theory]
    [InlineData("http://127.0.0.1:49215/auth/callback", true)]
    [InlineData("http://localhost:51234/auth/callback", true)]
    [InlineData("http://127.0.0.1:80/auth/callback", false)]
    [InlineData("http://127.0.0.1:1023/auth/callback", false)]
    [InlineData("http://127.0.0.1:70000/auth/callback", false)]
    [InlineData("https://example.com:49215/auth/callback", false)]
    [InlineData("http://127.0.0.1:49215/wrong-path", false)]
    public void GoogleOAuthConfiguration_IsValidLoopbackRedirectUri_EnforcesStrictRfc8252Loopback(string uri, bool expected)
    {
        Assert.Equal(expected, GoogleOAuthConfiguration.IsValidLoopbackRedirectUri(uri));
    }

    [Fact]
    public void GoogleOAuthConfiguration_WithoutValidClientId_ThrowsInvalidOperationException()
    {
        var config = new GoogleOAuthConfiguration();
        string redirectUri = "http://127.0.0.1:49215/auth/callback";

        Assert.Throws<InvalidOperationException>(() =>
            config.BuildAuthorizationUrl(redirectUri, "test_challenge", "test_state"));
    }

    [Fact]
    public void GoogleOAuthConfiguration_LoadsCredentialsFromLocalConfigFile()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "Klyro_OAuthConfigTest_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        string cfgPath = Path.Combine(tempDir, "oauth.local.json");

        try
        {
            File.WriteAllText(cfgPath, """
            {
              "authentication": {
                "googleClientId": "999999999-test.apps.googleusercontent.com",
                "googleClientSecret": "GOCSPX-testsecret",
                "scopes": "openid email profile"
              }
            }
            """);

            // Ensure env vars do not shadow file test
            string? oldId = Environment.GetEnvironmentVariable("KLYRO_GOOGLE_CLIENT_ID");
            string? oldSecret = Environment.GetEnvironmentVariable("KLYRO_GOOGLE_CLIENT_SECRET");
            try
            {
                Environment.SetEnvironmentVariable("KLYRO_GOOGLE_CLIENT_ID", null);
                Environment.SetEnvironmentVariable("KLYRO_GOOGLE_CLIENT_SECRET", null);

                var loaded = GoogleOAuthConfiguration.LoadFromEnvironmentOrConfig(cfgPath);
                Assert.True(loaded.HasValidClientId);
                Assert.Equal("999999999-test.apps.googleusercontent.com", loaded.ClientId);
                Assert.Equal("GOCSPX-testsecret", loaded.ClientSecret);
            }
            finally
            {
                Environment.SetEnvironmentVariable("KLYRO_GOOGLE_CLIENT_ID", oldId);
                Environment.SetEnvironmentVariable("KLYRO_GOOGLE_CLIENT_SECRET", oldSecret);
            }
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { }
        }
    }

    [Fact]
    public async Task ExchangeCodeForSessionAsync_ReturnsVerifiedSessionAndRefreshToken()
    {
        string clientId = "123456-desktop.apps.googleusercontent.com";
        string idToken = CreateMockJwt($$"""
        {
            "iss": "https://accounts.google.com",
            "aud": "{{clientId}}",
            "sub": "sub-999",
            "email": "student@university.edu",
            "email_verified": true,
            "name": "Student One",
            "picture": "https://lh3.googleusercontent.com/a/avatar"
        }
        """);

        string tokenResponseJson = $$"""
        {
            "access_token": "ya29.mock-access-token",
            "refresh_token": "1//mock-refresh-token",
            "id_token": "{{idToken}}",
            "expires_in": 3600,
            "scope": "openid email profile",
            "token_type": "Bearer"
        }
        """;

        using var http = new HttpClient(new StubHttpMessageHandler(_ =>
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(tokenResponseJson, Encoding.UTF8, "application/json")
            }));

        var config = new GoogleOAuthConfiguration
        {
            ClientId = clientId,
            ClientSecret = "mock-secret"
        };

        var result = await PkceHelper.ExchangeCodeForSessionAsync(
            "auth-code-123",
            "verifier-123",
            "http://127.0.0.1:49215/auth/callback",
            config,
            CancellationToken.None,
            http);

        Assert.NotNull(result);
        Assert.Equal("student@university.edu", result.User.Email);
        Assert.Equal("Student One", result.User.DisplayName);
        Assert.Equal("ya29.mock-access-token", result.AccessToken);
        Assert.Equal("1//mock-refresh-token", result.RefreshToken);
        Assert.Equal(idToken, result.IdToken);
    }

    [Fact]
    public async Task RefreshAccessTokenAsync_DistinguishesRefreshedRevokedAndTransientErrors()
    {
        var config = new GoogleOAuthConfiguration
        {
            ClientId = "123456-desktop.apps.googleusercontent.com",
            ClientSecret = "mock-secret"
        };

        using var okHttp = new HttpClient(new StubHttpMessageHandler(_ =>
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"access_token":"ya29.fresh","expires_in":3600}""", Encoding.UTF8, "application/json")
            }));

        var refreshed = await PkceHelper.RefreshAccessTokenAsync("1//valid-refresh", config, CancellationToken.None, okHttp);
        Assert.Equal(OAuthTokenRefreshStatus.Refreshed, refreshed.Status);
        Assert.Equal("ya29.fresh", refreshed.AccessToken);

        using var revokedHttp = new HttpClient(new StubHttpMessageHandler(_ =>
            new HttpResponseMessage(HttpStatusCode.BadRequest)
            {
                Content = new StringContent("""{"error":"invalid_grant","error_description":"Token has been expired or revoked."}""", Encoding.UTF8, "application/json")
            }));

        var revoked = await PkceHelper.RefreshAccessTokenAsync("1//revoked-refresh", config, CancellationToken.None, revokedHttp);
        Assert.Equal(OAuthTokenRefreshStatus.RevokedInvalidGrant, revoked.Status);

        using var transientHttp = new HttpClient(new StubHttpMessageHandler(_ =>
            throw new HttpRequestException("Network unreachable")));

        var offline = await PkceHelper.RefreshAccessTokenAsync("1//valid-refresh", config, CancellationToken.None, transientHttp);
        Assert.Equal(OAuthTokenRefreshStatus.TransientNetworkError, offline.Status);
    }
}
