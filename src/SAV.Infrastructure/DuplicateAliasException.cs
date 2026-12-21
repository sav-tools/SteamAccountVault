namespace SAV.Infrastructure;

/// <summary>
/// Thrown when a save would give two accounts the same alias, which the
/// store's unique index forbids.
///
/// <para>A distinct type because the interface has to say this one in the
/// user's language. It used to be a bare <see cref="InvalidDataException"/>
/// whose English message was written for a developer and passed straight
/// through to the dialog -- so an Arabic window showed "The alias 'X' is
/// already in use." in English, while the translated string for exactly that
/// sentence sat in the table with nothing reading it.</para>
///
/// <para><b>The message names no alias.</b> That is deliberate and it is why
/// this type does not need the crash-note writer's withholding rule, which it
/// could not inherit anyway -- <see cref="InvalidDataException"/> is sealed.
/// The colliding alias is on <see cref="Alias"/> for the one caller that puts
/// it on screen; it is not in the message, so no log, crash note or
/// diagnostic report can pick it up by accident.</para>
///
/// <para>It derives straight from <see cref="Exception"/> rather than from
/// <see cref="IOException"/> so that no existing <c>catch</c> around a save
/// quietly starts treating a name collision as a disk problem.</para>
/// </summary>
public sealed class DuplicateAliasException : Exception
{
    public DuplicateAliasException(string alias)
        : base("That alias is already in use by another account.") => Alias = alias;

    public DuplicateAliasException() : base("That alias is already in use by another account.")
        => Alias = "";

    public DuplicateAliasException(string message, Exception innerException)
        : base(message, innerException) => Alias = "";

    /// <summary>
    /// The alias that collided, for the dialog. Never logged: see the note on
    /// this type.
    /// </summary>
    public string Alias { get; }
}
