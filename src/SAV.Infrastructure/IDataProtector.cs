namespace SAV.Infrastructure;

/// <summary>
/// The raw protect/unprotect primitive, behind an interface so that failure
/// can be tested.
///
/// <para>Windows DPAPI cannot be made to fail on demand: a test cannot become
/// another Windows user, and it certainly cannot move the database to another
/// machine. Failure is the whole interesting half of this feature -- what
/// happens to someone's aliases and notes when the key will not open -- so it
/// has to be reachable from a test, which means the primitive has to be
/// replaceable.</para>
///
/// <para>Implementations must throw on failure rather than returning null or
/// empty. A silent empty result here would travel all the way to the database
/// as a blank alias.</para>
/// </summary>
public interface IDataProtector
{
    /// <summary>Protects bytes. Throws if protection is unavailable.</summary>
    byte[] Protect(byte[] plaintext);

    /// <summary>
    /// Unprotects bytes. Throws when the data was protected by a different
    /// Windows user, on a different machine, or has been tampered with.
    /// </summary>
    byte[] Unprotect(byte[] ciphertext);
}
