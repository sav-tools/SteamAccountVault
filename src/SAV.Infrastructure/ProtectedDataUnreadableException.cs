namespace SAV.Infrastructure;

/// <summary>
/// Thrown when something tries to save a record whose protected fields could
/// not be decrypted.
///
/// <para>This is a refusal that protects data, not an error in the usual
/// sense. The record on disk still holds the user's real alias, group and
/// notes, encrypted under a key this Windows user does not have. What is in
/// memory is a placeholder the interface was given so it had something to
/// show. Writing that back would destroy the only copy.</para>
///
/// <para>Its message names no value, for the same reason
/// <see cref="DuplicateAliasException"/>'s does not.</para>
/// </summary>
public sealed class ProtectedDataUnreadableException : Exception
{
    public ProtectedDataUnreadableException()
        // Neutral about the cause. This is thrown both when the database
        // belongs to another Windows account and when one stored value is
        // damaged, and asserting the wrong cause sends the user looking for
        // a Windows account that has nothing to do with it.
        : base("These private details cannot be decrypted by this Windows account, "
               + "so they cannot be changed here.") { }

    public ProtectedDataUnreadableException(string message) : base(message) { }

    public ProtectedDataUnreadableException(string message, Exception innerException)
        : base(message, innerException) { }
}
