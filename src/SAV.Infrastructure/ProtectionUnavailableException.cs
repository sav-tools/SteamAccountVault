namespace SAV.Infrastructure;

/// <summary>
/// Thrown when a database that IS protected cannot protect a new value here,
/// so the only way to save it would be to write it in the clear.
///
/// <para>This exists because the alternative was silent. <c>Hide</c> used to
/// fall back to the plaintext value whenever the key was unusable, which is
/// right for a version-1 database that was never protected and badly wrong
/// for a version-2 one: starring an account, or adding a new one, wrote the
/// alias, group and notes into a protected file in the clear -- alongside an
/// <c>alias_key</c> that was once again the uppercased alias -- while the
/// footer went on saying the data was encrypted. Nothing ever cleaned it up,
/// and the re-key path made it permanent by stamping the file as migrated.
/// </para>
///
/// <para>Refusing is the honest outcome: the records already on disk are
/// intact and encrypted, and the user is offered a way back rather than
/// having new text quietly written beside them without protection.</para>
///
/// <para>Its message names no value, for the same reason the other two
/// refusals' messages do not.</para>
/// </summary>
public sealed class ProtectionUnavailableException : Exception
{
    public ProtectionUnavailableException()
        : base("This database is encrypted, but its key cannot be opened by this "
               + "Windows account, so new details cannot be saved here.") { }

    public ProtectionUnavailableException(string message) : base(message) { }

    public ProtectionUnavailableException(string message, Exception innerException)
        : base(message, innerException) { }
}
