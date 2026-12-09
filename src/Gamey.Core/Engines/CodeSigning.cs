using Gamey.Core.Bottles;
using Gamey.Core.Storage;
using Gamey.Core.Util;

namespace Gamey.Core.Engines;

/// <summary>
/// The Apple signing identity and provisioning profile an ARM64 Wine is signed with. Native ARM64 Wine (11.23+) needs
/// the restricted entitlement com.apple.developer.cross-architecture-support, which only a real identity plus a profile
/// that grants it can give; ad hoc it crashes at launch. These are the user's own, so they never live in a recipe:
/// GAMEY_CODESIGN_IDENTITY / GAMEY_PROVISIONING_PROFILE, else codesign_identity / provisioning_profile in Gamey's
/// settings.yml. Engine build steps get them as {codesign_identity} and {provisioning_profile}.
/// </summary>
public sealed record CodeSigning(string? Identity, string? ProvisioningProfile)
{
    public const string Entitlement = "com.apple.developer.cross-architecture-support";

    public static CodeSigning Current(Func<string, string?>? env = null, SettingsStore? store = null)
    {
        env ??= Environment.GetEnvironmentVariable;
        GameySettings? settings = null;
        try { settings = (store ?? new SettingsStore()).Load(); } catch (BottleException) { }
        static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
        return new CodeSigning(
            Clean(env("GAMEY_CODESIGN_IDENTITY")) ?? Clean(settings?.CodesignIdentity),
            Clean(env("GAMEY_PROVISIONING_PROFILE")) ?? Clean(settings?.ProvisioningProfile));
    }

    /// <summary>Null when signing can work; otherwise what is missing, in words.</summary>
    public string? Problem(Func<string, string?>? readProfile = null)
    {
        if (Identity is null && ProvisioningProfile is null)
            return "No signing identity and provisioning profile are set. ARM64 Wine needs both (an Apple developer account).";
        if (Identity is null || Identity == "-") return "No signing identity is set (ad hoc signing crashes ARM64 Wine at launch).";
        if (ProvisioningProfile is null) return "No provisioning profile is set.";
        if (!File.Exists(ProvisioningProfile)) return $"The provisioning profile {ProvisioningProfile} doesn't exist.";
        var text = (readProfile ?? DecodeProfile)(ProvisioningProfile);
        if (text is not null && !text.Contains(Entitlement, StringComparison.Ordinal))
            return $"The provisioning profile doesn't grant {Entitlement}.";
        return null;
    }

    /// <summary>The profile's plist as text (profiles are CMS-signed), or null if it can't be read.</summary>
    private static string? DecodeProfile(string path)
    {
        var r = Proc.Run("/usr/bin/security", ["cms", "-D", "-i", path]);
        return r.Ok ? r.Stdout : null;
    }

    public const string Hint =
        "Create a macOS provisioning profile with the 'Cross-Architecture Support' capability in your Apple developer account, then set\n" +
        "  codesign_identity: \"Apple Development: …\"   (see: security find-identity -v -p codesigning)\n" +
        "  provisioning_profile: /path/to/profile.provisionprofile\n" +
        "in Gamey's settings.yml, or GAMEY_CODESIGN_IDENTITY / GAMEY_PROVISIONING_PROFILE.";
}
