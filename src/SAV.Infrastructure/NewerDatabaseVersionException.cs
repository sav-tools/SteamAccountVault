namespace SAV.Infrastructure;

/// <summary>
/// This database was written by a NEWER build of SAV than the one running.
///
/// <para>There was no check for this at all. A future version's file would
/// have been treated as the current version -- the upgrade step is skipped
/// for anything already at or above the current version -- and then written
/// to with this version's assumptions, silently discarding whatever the
/// newer build had added. Reading is still allowed, because showing the user
/// their accounts is the point; writing is refused.</para>
///
/// <para>Like the other refusals here, the message names no alias, note or
/// Steam identifier, so it is safe in a log.</para>
/// </summary>
public sealed class NewerDatabaseVersionException : Exception
{
    public NewerDatabaseVersionException(int found, int supported)
        : base("This database was created by a newer version of Steam Account Vault, "
               + "so it cannot be changed here. Your accounts are safe. Use the newer "
               + "version, or restore a backup made by this one.")
    {
        FoundVersion = found;
        SupportedVersion = supported;
    }

    public NewerDatabaseVersionException() : this(0, 0) { }

    public NewerDatabaseVersionException(string message) : base(message) { }

    public NewerDatabaseVersionException(string message, Exception inner) : base(message, inner) { }

    /// <summary>The version found in the file.</summary>
    public int FoundVersion { get; }

    /// <summary>The newest version this build understands.</summary>
    public int SupportedVersion { get; }
}
