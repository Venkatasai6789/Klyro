using System;
using System.IO;
using System.Text;
using Klyro.Core.Authentication;
using Klyro.Core.Persistence;
using Xunit;

namespace Klyro.UnitTests;

public class OAuthSessionStoreTests : IDisposable
{
    private readonly string _tempDir;

    private sealed class XorMockTokenProtector : ITokenProtector
    {
        public byte[] Protect(byte[] plaintext)
        {
            byte[] output = new byte[plaintext.Length];
            for (int i = 0; i < plaintext.Length; i++)
            {
                output[i] = (byte)(plaintext[i] ^ 0x5A);
            }
            return output;
        }

        public byte[] Unprotect(byte[] ciphertext) => Protect(ciphertext);
    }

    public OAuthSessionStoreTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "Klyro_OAuthSessionStoreTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, true);
            }
        }
        catch { }
    }

    [Fact]
    public void SaveAndLoadSession_WithMockProtector_EncryptsAtRestAndRestoresAllFields()
    {
        var store = new OAuthSessionStore(_tempDir, new XorMockTokenProtector());
        var tokenResult = new GoogleOAuthTokenResult
        {
            User = new AuthenticatedUser
            {
                Id = "sub-123",
                GoogleSub = "sub-123",
                Email = "candidate@university.edu",
                DisplayName = "Candidate User"
            },
            AccessToken = "ya29.super-secret-access-token",
            RefreshToken = "1//super-secret-refresh-token",
            IdToken = "eyJ.mock.jwt",
            AccessTokenExpiresAtUtc = DateTimeOffset.UtcNow.AddHours(1),
            Scope = "openid email profile"
        };

        store.SaveSession(tokenResult);

        Assert.True(File.Exists(store.StoragePath));

        // Raw file bytes on disk must NEVER contain plaintext secrets
        string rawDiskText = Encoding.UTF8.GetString(File.ReadAllBytes(store.StoragePath));
        Assert.DoesNotContain("ya29.super-secret-access-token", rawDiskText);
        Assert.DoesNotContain("1//super-secret-refresh-token", rawDiskText);

        var loaded = store.LoadSession();
        Assert.NotNull(loaded);
        Assert.Equal("sub-123", loaded.GoogleSub);
        Assert.Equal("candidate@university.edu", loaded.Email);
        Assert.Equal("ya29.super-secret-access-token", loaded.AccessToken);
        Assert.Equal("1//super-secret-refresh-token", loaded.RefreshToken);
        Assert.Equal("eyJ.mock.jwt", loaded.IdToken);
    }

    [Fact]
    public void UpdateTokens_And_Clear_LifecycleWorksCleanly()
    {
        var store = new OAuthSessionStore(_tempDir, new XorMockTokenProtector());
        store.SaveSession(new GoogleOAuthTokenResult
        {
            User = new AuthenticatedUser { GoogleSub = "sub-1", Email = "a@university.edu", DisplayName = "A" },
            AccessToken = "old-access",
            RefreshToken = "keep-refresh",
            AccessTokenExpiresAtUtc = DateTimeOffset.UtcNow.AddMinutes(5)
        });

        var newExpiry = DateTimeOffset.UtcNow.AddHours(2);
        store.UpdateTokens("new-access", null, "new-id", newExpiry);

        var updated = store.LoadSession();
        Assert.NotNull(updated);
        Assert.Equal("new-access", updated.AccessToken);
        Assert.Equal("keep-refresh", updated.RefreshToken);
        Assert.Equal("new-id", updated.IdToken);

        store.Clear();
        Assert.Null(store.LoadSession());
        Assert.False(File.Exists(store.StoragePath));
    }

    [Fact]
    public void LoadSession_WhenCorruptedBytes_ReturnsNullSafely()
    {
        var store = new OAuthSessionStore(_tempDir, new XorMockTokenProtector());
        File.WriteAllBytes(store.StoragePath, new byte[] { 0x01, 0x02, 0x03, 0xFF });

        Assert.Null(store.LoadSession());
    }

    [Fact]
    public void WindowsDpapiTokenProtector_RoundTripsAndHidesPlaintextOnWindows()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var dpapiDir = Path.Combine(_tempDir, "dpapi");
        Directory.CreateDirectory(dpapiDir);
        var store = new OAuthSessionStore(dpapiDir, new WindowsDpapiTokenProtector());

        store.SaveSession(new GoogleOAuthTokenResult
        {
            User = new AuthenticatedUser { GoogleSub = "sub-dpapi", Email = "dpapi.user@gmail.com", DisplayName = "DPAPI User" },
            AccessToken = "ya29.real-dpapi-access",
            RefreshToken = "1//real-dpapi-refresh",
            AccessTokenExpiresAtUtc = DateTimeOffset.UtcNow.AddHours(1)
        });

        byte[] onDisk = File.ReadAllBytes(store.StoragePath);
        string rawString = Encoding.UTF8.GetString(onDisk);
        Assert.DoesNotContain("1//real-dpapi-refresh", rawString);
        Assert.DoesNotContain("dpapi.user@gmail.com", rawString);

        var loaded = store.LoadSession();
        Assert.NotNull(loaded);
        Assert.Equal("dpapi.user@gmail.com", loaded.Email);
        Assert.Equal("1//real-dpapi-refresh", loaded.RefreshToken);
        Assert.Equal("ya29.real-dpapi-access", loaded.AccessToken);
    }
}
