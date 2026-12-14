using System;
using System.IO;
using System.Text.Json;
using Klyro.Core.Authentication;
using Xunit;

namespace Klyro.UnitTests;

public sealed class ChromeProfileMetadataReaderTests : IDisposable
{
    private readonly string _tempRoot;

    public ChromeProfileMetadataReaderTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"klyro_chrome_meta_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempRoot))
            {
                Directory.Delete(_tempRoot, recursive: true);
            }
        }
        catch
        {
            // Best-effort cleanup of temp test directory.
        }
    }

    [Fact]
    public void DetectPrimaryGoogleProfile_PrefersLastUsedAndEnrichesPreferencesWithLocalState()
    {
        string profile1Dir = Path.Combine(_tempRoot, "Profile 1");
        string defaultDir = Path.Combine(_tempRoot, "Default");
        Directory.CreateDirectory(profile1Dir);
        Directory.CreateDirectory(defaultDir);

        string localPicPath = Path.Combine(profile1Dir, "Google Profile Picture.png");
        File.WriteAllBytes(localPicPath, [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);

        // Write Local State with explicit "Profile 1" key inside info_cache
        string localStateJson = """
        {
          "profile": {
            "last_used": "Profile 1",
            "last_active_profiles": ["Profile 1", "Default"],
            "info_cache": {
              "Default": {
                "user_name": "older.user@gmail.com",
                "gaia_name": "Older User"
              },
              "Profile 1": {
                "user_name": "student@university.edu",
                "gaia_name": "P. Venkata Sai",
                "gaia_given_name": "Venkata",
                "gaia_id": "10987654321",
                "hosted_domain": "university.edu",
                "gaia_picture_file_name": "Google Profile Picture.png",
                "last_downloaded_gaia_picture_url_with_size": "https://lh3.googleusercontent.com/a/test-photo=s96-c"
              }
            }
          }
        }
        """;
        File.WriteAllText(Path.Combine(_tempRoot, "Local State"), localStateJson);

        string prefsJson = """
        {
          "account_info": [
            {
              "email": "student@university.edu",
              "full_name": "P. Venkata Sai",
              "given_name": "Venkata",
              "gaia": "10987654321",
              "hd": "university.edu",
              "picture_url": "https://lh3.googleusercontent.com/a/test-photo=s64-c"
            }
          ]
        }
        """;
        File.WriteAllText(Path.Combine(profile1Dir, "Preferences"), prefsJson);

        var primary = ChromeProfileMetadataReader.DetectPrimaryGoogleProfile(_tempRoot);

        Assert.NotNull(primary);
        Assert.Equal("Profile 1", primary.ProfileId);
        Assert.Equal("student@university.edu", primary.Email);
        Assert.Equal("P. Venkata Sai", primary.DisplayName);
        Assert.Equal("Venkata", primary.GivenName);
        Assert.Equal("10987654321", primary.GoogleSub);
        Assert.Equal("university.edu", primary.HostedDomain);
        Assert.Equal("https://lh3.googleusercontent.com/a/test-photo=s192-c", primary.PhotoUrl);
        Assert.Equal(localPicPath, primary.LocalPictureFilePath);
    }

    [Fact]
    public void FindMetadataByEmail_FindsSecondaryProfileAndNormalizesNoHostedDomain()
    {
        string defaultDir = Path.Combine(_tempRoot, "Default");
        string workDir = Path.Combine(_tempRoot, "Profile 2");
        Directory.CreateDirectory(defaultDir);
        Directory.CreateDirectory(workDir);

        File.WriteAllText(Path.Combine(_tempRoot, "Local State"), """
        {
          "profile": {
            "last_used": "Default",
            "info_cache": {
              "Default": {
                "user_name": "primary@gmail.com",
                "gaia_name": "Primary User",
                "hosted_domain": "NO_HOSTED_DOMAIN"
              },
              "Profile 2": {
                "user_name": "secondary@gmail.com",
                "gaia_name": "Secondary User",
                "hosted_domain": "NO_HOSTED_DOMAIN"
              }
            }
          }
        }
        """);

        File.WriteAllText(Path.Combine(workDir, "Preferences"), """
        {
          "account_info": [
            {
              "email": "secondary@gmail.com",
              "full_name": "Secondary User",
              "given_name": "Secondary",
              "gaia": "sub-222",
              "hd": "NO_HOSTED_DOMAIN",
              "picture_url": "https://lh3.googleusercontent.com/a/secondary=s48-c"
            }
          ]
        }
        """);

        var match = ChromeProfileMetadataReader.FindMetadataByEmail("SECONDARY@gmail.com", _tempRoot);

        Assert.NotNull(match);
        Assert.Equal("Profile 2", match.ProfileId);
        Assert.Equal("secondary@gmail.com", match.Email);
        Assert.Equal("Secondary User", match.DisplayName);
        Assert.Null(match.HostedDomain);
        Assert.Equal("https://lh3.googleusercontent.com/a/secondary=s192-c", match.PhotoUrl);
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData(".", false)]
    [InlineData("..", false)]
    [InlineData("../Default", false)]
    [InlineData(@"Default\..\Profile 1", false)]
    [InlineData("C:Default", false)]
    [InlineData("Default", true)]
    [InlineData("Profile 1", true)]
    public void IsValidProfileId_RejectsTraversalAndAcceptsValidNames(string? profileId, bool expected)
    {
        Assert.Equal(expected, ChromeProfileMetadataReader.IsValidProfileId(profileId));
    }

    [Fact]
    public void ReadSignedInProfiles_RejectsTraversalPictureFilenameAndCorruptJson()
    {
        string defaultDir = Path.Combine(_tempRoot, "Default");
        Directory.CreateDirectory(defaultDir);

        File.WriteAllText(Path.Combine(_tempRoot, "Local State"), """
        {
          "profile": {
            "last_used": "..",
            "info_cache": {
              "../escape": { "user_name": "evil@gmail.com" },
              "Default": {
                "user_name": "safe@gmail.com",
                "gaia_name": "Safe User",
                "gaia_picture_file_name": "..\\secret.dat"
              }
            }
          }
        }
        """);

        File.WriteAllText(Path.Combine(defaultDir, "Preferences"), "{ not valid json !!!");

        var profiles = ChromeProfileMetadataReader.ReadSignedInProfiles(_tempRoot);

        Assert.Single(profiles);
        Assert.Equal("safe@gmail.com", profiles[0].Email);
        Assert.Null(profiles[0].LocalPictureFilePath);
    }

    [Fact]
    public void ReadSignedInProfiles_NeverReadsCookiesFileAndHandlesMissingRoot()
    {
        string missingDir = Path.Combine(_tempRoot, "DoesNotExist");
        Assert.Empty(ChromeProfileMetadataReader.ReadSignedInProfiles(missingDir));

        string source = File.ReadAllText(Path.Combine(
            AppContext.BaseDirectory,
            "..", "..", "..", "..", "..",
            "src", "Klyro.Core", "Authentication", "ChromeProfileMetadataReader.cs"));

        Assert.DoesNotContain("Cookies", source, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Login Data", source, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("CryptUnprotectData", source, StringComparison.OrdinalIgnoreCase);
    }
}
