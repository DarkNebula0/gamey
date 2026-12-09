using Gamey.Core.Engines;
using Gamey.Core.Storage;
using Xunit;

namespace Gamey.Core.Tests.Engines;

public class CodeSigningTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("gamey-signing").FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    [Fact]
    public void The_environment_wins_over_settings_yml()
    {
        var store = new SettingsStore(_dir);
        store.Save(new GameySettings { CodesignIdentity = "Apple Development: from settings", ProvisioningProfile = "/s.provisionprofile" });

        var fromSettings = CodeSigning.Current(_ => null, store);
        Assert.Equal("Apple Development: from settings", fromSettings.Identity);
        Assert.Equal("/s.provisionprofile", fromSettings.ProvisioningProfile);

        var env = new Dictionary<string, string> { ["GAMEY_CODESIGN_IDENTITY"] = "ABC123", ["GAMEY_PROVISIONING_PROFILE"] = "  " };
        var both = CodeSigning.Current(env.GetValueOrDefault, store);
        Assert.Equal("ABC123", both.Identity);
        Assert.Equal("/s.provisionprofile", both.ProvisioningProfile);   // blank means unset
    }

    [Fact]
    public void A_profile_without_the_entitlement_is_refused()
    {
        var profile = Path.Combine(_dir, "p.provisionprofile");
        File.WriteAllText(profile, "x");
        var s = new CodeSigning("ABC123", profile);

        Assert.Contains("doesn't grant", s.Problem(_ => "<plist><key>com.apple.developer.team-identifier</key></plist>"));
        Assert.Null(s.Problem(_ => $"<plist><key>{CodeSigning.Entitlement}</key><true/></plist>"));
        Assert.Contains("doesn't exist", new CodeSigning("ABC123", Path.Combine(_dir, "nope")).Problem(_ => ""));
        Assert.Contains("No provisioning profile", new CodeSigning("ABC123", null).Problem());
    }
}
