namespace SAV.Updates;

/// <summary>
/// The trust configuration this build ships with.
///
/// <para>Approved by the user on 2026-12-20: the repository below, and two
/// release-signing keys they generated themselves (see
/// docs/RELEASE_SIGNING.md). Key 1 signs releases. Key 2 is the offline
/// backup: it signs only the release that replaces a lost or leaked key 1.
/// Only the PUBLIC halves are here; they are not secret.</para>
///
/// <para>Adding a key here is the ONLY way SAV comes to trust one. A key
/// that arrives in a response, a manifest or a file is never used.</para>
/// </summary>
public static class ShippedTrust
{
#if SAV_TEST_IDENTITY
    // Isolated end-to-end test builds only: a throwaway key generated outside
    // the repository and compiled in from a file the test script writes.
    public static UpdateTrust Current => TestIdentityTrust.Trust;
#else
    public static UpdateTrust Current { get; } = new()
    {
        Owner = "sav-tools",
        Repository = "SteamAccountVault",
        Keys =
        [
            // Key 1: everyday release key.
            new PinnedKey("08ea01b6ca098fca6ed502b754d901ba", Convert.FromBase64String(
                "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEoIbTL4e/lQm8Xkvc4ktjCoZlt6x4Hur8UIscT93XN2mVcXnGFDZhJGWeG0w63CgoLQfKN5J+vXQuhs0x8oa6EQ==")),
            // Key 2: offline backup key.
            new PinnedKey("32c4c41d592db29d2e4eba8610a86bbf", Convert.FromBase64String(
                "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAE8zGovI8bmL4rk9LpwXDhozZKJTDwP+ukZep4w/+3FhQzvRxaZ5kCbkQNDrtnx3ikgRicdvUv8vuJVmKmQW6w4Q==")),
        ],
    };
#endif
}
