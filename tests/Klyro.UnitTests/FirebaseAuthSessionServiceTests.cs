using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Klyro.Core.Authentication;
using Klyro.Core.Browser;
using Klyro.Core.Configuration;
using Klyro.Core.Security;
using Xunit;

namespace Klyro.UnitTests;

public class FirebaseAuthSessionServiceTests
{
    [Theory]
    [InlineData("Sneha@KLU.AC.IN ", "sneha@klu.ac.in", "sneha@klu,ac,in")]
    [InlineData("p.venkatasai25@gmail.com", "p.venkatasai25@gmail.com", "p,venkatasai25@gmail,com")]
    [InlineData("  Student.One@Uni.Edu  ", "student.one@uni.edu", "student,one@uni,edu")]
    public void EmailKeyHelper_MatchesAdminRtdbKeyEncoding(string input, string expectedNorm, string expectedKey)
    {
        Assert.Equal(expectedNorm, FirebaseEmailKeyHelper.NormalizeEmail(input));
        Assert.Equal(expectedKey, FirebaseEmailKeyHelper.ToEmailKey(input));
    }

    [Fact]
    public void GenerateBase32TotpSecret_ProducesValidRfc4648Secret()
    {
        const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
        string s1 = FirebaseEmailKeyHelper.GenerateBase32TotpSecret();
        string s2 = FirebaseEmailKeyHelper.GenerateBase32TotpSecret();

        Assert.Equal(32, s1.Length);
        Assert.All(s1, c => Assert.Contains(c, alphabet));
        Assert.NotEqual(s1, s2);
    }

    [Fact]
    public void BuildDesktopAuthUrl_IncludesRunNonceAndSwitchOrLoginHint()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "KlyroTests_" + Guid.NewGuid().ToString("N"));
        try
        {
            using var svc = new FirebaseAuthSessionService(tempDir);
            svc.Configure(new FirebaseOptions
            {
                DesktopAuthUrl = "https://klyro-exam-admin.firebaseapp.com/desktop-auth.html"
            });

            string switchUrl = svc.BuildDesktopAuthUrl(forceAccountSwitch: true, loginHint: "ignored@example.com");
            Assert.StartsWith("https://klyro-exam-admin.firebaseapp.com/desktop-auth.html?", switchUrl);
            Assert.Contains("run=", switchUrl);
            Assert.Contains("switch=1", switchUrl);
            Assert.DoesNotContain("login_hint=", switchUrl);

            string hintUrl = svc.BuildDesktopAuthUrl(forceAccountSwitch: false, loginHint: "sneha@klu.ac.in");
            Assert.Contains("run=", hintUrl);
            Assert.Contains("login_hint=sneha%40klu.ac.in", hintUrl);
            Assert.DoesNotContain("switch=1", hintUrl);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task TokenRefreshCeiling_EnforcesThreeHourHardStopAndImmediateShutdown()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "KlyroTests_" + Guid.NewGuid().ToString("N"));
        try
        {
            using var svc = new FirebaseAuthSessionService(tempDir);
            svc.Configure(new FirebaseOptions
            {
                Enabled = true,
                MaxSessionDurationMinutes = 180,
                TokenRefreshIntervalMinutes = 50,
                // Use an invalid localhost port so RTDB PUT fails fast without touching production RTDB
                DatabaseUrl = "http://127.0.0.1:1"
            });

            var session = new FirebaseAuthSession
            {
                Uid = "uid-test-1",
                Email = "sneha@klu.ac.in",
                DisplayName = "Sneha",
                IdToken = "fake-valid-id-token",
                RefreshToken = "fake-refresh-token-secret-xyz",
                ExpiresAtUtc = DateTime.UtcNow.AddMinutes(55),
                AssignedFacultyEmail = "p.venkatasai25@gmail.com",
                AssignedFacultyName = "Raja Subramanian"
            };

            await svc.ActivateAuthorizedSessionAsync(session);

            // 1. DPAPI encrypted file should exist and NOT leak plaintext tokens on disk
            string datPath = Path.Combine(tempDir, "auth_session.dat");
            Assert.True(File.Exists(datPath));
            string rawDiskText = File.ReadAllText(datPath);
            Assert.DoesNotContain("fake-refresh-token-secret-xyz", rawDiskText);
            Assert.DoesNotContain("sneha@klu.ac.in", rawDiskText);

            // 2. Active session within 3-hour window returns valid token
            string? token = await svc.GetValidIdTokenAsync();
            Assert.Equal("fake-valid-id-token", token);

            // 3. Past 3-hour (180m) limit -> immediately halts token usage
            svc.CurrentSession!.SessionStartedAtUtc = DateTime.UtcNow.AddMinutes(-181);
            string? expiredToken = await svc.GetValidIdTokenAsync();
            Assert.Null(expiredToken);

            // 4. ShutdownAndEndSessionSync clears active session immediately
            svc.ShutdownAndEndSessionSync(TimeSpan.FromMilliseconds(300));
            Assert.Null(svc.CurrentSession);

            // 5. ClearPersistedSession removes DPAPI file cleanly
            svc.ClearPersistedSession();
            Assert.False(File.Exists(datPath));
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task OfflineBypassMode_DisablesCloudTokenUsage()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "KlyroTests_" + Guid.NewGuid().ToString("N"));
        try
        {
            using var svc = new FirebaseAuthSessionService(tempDir);
            svc.EnterOfflineBypassMode();

            Assert.NotNull(svc.CurrentSession);
            Assert.True(svc.CurrentSession!.IsOfflineBypass);
            Assert.Null(await svc.GetValidIdTokenAsync());
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Theory]
    [InlineData("JBSWY3DPEHPK3PXPJBSWY3DPEHPK3PXP", 1735689600000L, "311152")]
    [InlineData("GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ", 59000L, "287082")]
    [InlineData("KLYROSECRET77777KLYROSECRET77777", 1797275000000L, "178364")]
    public void TotpExitPinService_MatchesKlyroAdminTotpJsBitForBit(string secret, long unixMs, string expectedPin)
    {
        var ts = DateTimeOffset.FromUnixTimeMilliseconds(unixMs);
        string actual = TotpExitPinService.GeneratePin(secret, ts);
        Assert.Equal(expectedPin, actual);

        // Verify both raw ("311152") and spaced ("311 152") formats pass
        Assert.True(TotpExitPinService.VerifyPin(secret, expectedPin, ts));
        Assert.True(TotpExitPinService.VerifyPin(secret, $"{expectedPin[..3]} {expectedPin[3..]}", ts));

        // Verify ±1 step boundary tolerance passes
        Assert.True(TotpExitPinService.VerifyPin(secret, expectedPin, ts.AddSeconds(29)));
        Assert.True(TotpExitPinService.VerifyPin(secret, expectedPin, ts.AddSeconds(-29)));

        // Verify expired (>2 steps away) and static legacy PINs are rejected
        Assert.False(TotpExitPinService.VerifyPin(secret, expectedPin, ts.AddSeconds(95)));
        Assert.False(TotpExitPinService.VerifyPin(secret, "270905", ts));
        Assert.False(TotpExitPinService.VerifyPin(secret, "123456", ts));
    }

    [Fact]
    public void AllowedOriginCatalog_HasThreeDefaultsWithoutGoogleFormsAndExpandsSafely()
    {
        Assert.Equal(3, AllowedOriginCatalog.DefaultGlobalOriginUrls.Count);
        Assert.Contains("https://leetcode.com", AllowedOriginCatalog.DefaultGlobalOriginUrls);
        Assert.Contains("https://www.codechef.com", AllowedOriginCatalog.DefaultGlobalOriginUrls);
        Assert.Contains("https://www.hackerrank.com", AllowedOriginCatalog.DefaultGlobalOriginUrls);
        Assert.DoesNotContain(AllowedOriginCatalog.DefaultGlobalOriginUrls, u => u.Contains("docs.google.com", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(AllowedOriginCatalog.DefaultGlobalOriginUrls, u => u.Contains("forms.gle", StringComparison.OrdinalIgnoreCase));

        var expanded = AllowedOriginCatalog.ExpandOriginsForNavigation(
            new[] { "https://leetcode.com", "https://www.codechef.com", "https://unstop.com", "https://codeshare.io" });

        Assert.Contains("https://www.leetcode.com", expanded);
        Assert.Contains("https://cdn.codechef.com", expanded);
        Assert.Contains("https://www.unstop.com", expanded);
        Assert.Contains("https://www.codeshare.io", expanded);
        Assert.DoesNotContain("https://discuss.codechef.com", expanded);
        Assert.DoesNotContain("https://www.google.com", expanded);

        // Insecure http:// and dangerous schemes rejected
        Assert.Null(AllowedOriginCatalog.NormalizeOrigin("http://example.com"));
        Assert.Null(AllowedOriginCatalog.NormalizeOrigin("javascript:alert(1)"));
        Assert.Equal("https://unstop.com", AllowedOriginCatalog.NormalizeOrigin("unstop.com/hackathons"));
    }

    [Fact]
    public void AllowlistManager_HotSwapsOriginsLiveMidExam()
    {
        var cfg = new KlyroConfiguration();
        var mgr = new AllowlistManager(cfg);

        // Start with LeetCode + CodeChef only
        mgr.UpdateExamAllowedOrigins(AllowedOriginCatalog.ExpandOriginsForNavigation(
            new[] { "https://leetcode.com", "https://www.codechef.com" }));

        Assert.True(mgr.IsExamNavigationAllowed("https://leetcode.com/problems/two-sum").IsAllowed);
        Assert.True(mgr.IsExamNavigationAllowed("https://www.leetcode.com/").IsAllowed);
        Assert.False(mgr.IsExamNavigationAllowed("https://unstop.com/").IsAllowed);
        Assert.False(mgr.IsExamNavigationAllowed("https://docs.google.com/forms/d/123").IsAllowed);
        Assert.False(mgr.IsExamNavigationAllowed("https://discuss.codechef.com/").IsAllowed);
        Assert.False(mgr.IsExamNavigationAllowed("https://evil-leetcode.com/").IsAllowed);

        // Mid-exam Super Admin adds Unstop and turns OFF LeetCode
        mgr.UpdateExamAllowedOrigins(AllowedOriginCatalog.ExpandOriginsForNavigation(
            new[] { "https://www.codechef.com", "https://unstop.com" }));

        Assert.True(mgr.IsExamNavigationAllowed("https://unstop.com/competitions").IsAllowed);
        Assert.True(mgr.IsExamNavigationAllowed("https://www.unstop.com/").IsAllowed);
        Assert.False(mgr.IsExamNavigationAllowed("https://leetcode.com/problems/two-sum").IsAllowed);
    }

    [Fact]
    public async Task ResolveSessionAllowedOriginsAsync_NeverTerminatesWhenFirebaseSlowOrOffline()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "KlyroTests_" + Guid.NewGuid().ToString("N"));
        try
        {
            using var svc = new FirebaseAuthSessionService(tempDir);
            svc.Configure(new FirebaseOptions
            {
                Enabled = true,
                DatabaseUrl = "http://127.0.0.1:1" // Unreachable endpoint simulates slow/offline Firebase
            });

            var session = new FirebaseAuthSession
            {
                Uid = "uid-offline-resilience",
                Email = "student@klu.ac.in",
                DisplayName = "Student",
                IdToken = "fake-valid-token",
                RefreshToken = "fake-refresh-token",
                ExpiresAtUtc = DateTime.UtcNow.AddMinutes(50),
                AssignedFacultyEmail = "faculty@klu.ac.in"
            };

            await svc.ActivateAuthorizedSessionAsync(session);

            // Tier 3 fallback returns 3 built-in defaults cleanly without throwing
            var policy = await svc.ResolveSessionAllowedOriginsAsync();
            Assert.True(policy.UsedFallback);
            Assert.Equal("BuiltInDefaults", policy.Source);
            Assert.Equal(3, policy.EffectiveOrigins.Count);
            Assert.Contains("https://leetcode.com", policy.EffectiveOrigins);
            Assert.Contains("https://www.codechef.com", policy.EffectiveOrigins);
            Assert.Contains("https://www.hackerrank.com", policy.EffectiveOrigins);

            // Shutdown wipes in-memory session cleanly
            svc.ShutdownAndEndSessionSync(TimeSpan.FromMilliseconds(200));
            Assert.Null(svc.CurrentSession);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void DefaultConfig_EnablesStrictFirebaseThreeHourSessionPolicy()
    {
        var configPath = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "config", "default.json"));
        Assert.True(File.Exists(configPath), $"Expected default config at {configPath}");

        var cfg = ConfigurationLoader.LoadFromFile(configPath);
        Assert.True(cfg.Firebase.Enabled);
        Assert.True(cfg.Firebase.RequireStrictPreEnrollment);
        Assert.Equal(180, cfg.Firebase.MaxSessionDurationMinutes);
        Assert.Equal(50, cfg.Firebase.TokenRefreshIntervalMinutes);
        Assert.Equal("https://klyro-exam-admin.firebaseapp.com/desktop-auth.html", cfg.Firebase.DesktopAuthUrl);
        Assert.Equal("klyro-exam-admin", cfg.Firebase.ProjectId);
    }
}
