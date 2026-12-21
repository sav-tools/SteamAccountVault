namespace SAV.Infrastructure;

/// <summary>Why the store refused to link, merge or delete a record.</summary>
public enum RecordLinkRefusal
{
    /// <summary>A record named in the request is not in the database any more.</summary>
    NotFound,

    /// <summary>The record being linked, merged in or deleted already names a Steam account.</summary>
    AlreadyLinked,

    /// <summary>The surviving record of a merge does not name the Steam account it was planned against.</summary>
    SurvivorChanged,

    /// <summary>
    /// Another record already names this Steam account. Linking would leave
    /// two records for one account; the answer is a merge, not a link.
    /// </summary>
    AccountAlreadyHasRecord,
}

/// <summary>
/// Thrown when a link, merge or delete is refused because the database no
/// longer matches what the user was shown. The checks run inside the same
/// transaction as the write, so a refusal means nothing was changed.
///
/// <para>The message names no alias and no account: it may reach
/// <c>errors.log</c>, and the reason travels on <see cref="Reason"/>.</para>
/// </summary>
public sealed class RecordLinkRefusedException : Exception
{
    public RecordLinkRefusedException(RecordLinkRefusal reason)
        : base($"The record change was refused: {reason}.") => Reason = reason;

    public RecordLinkRefusedException() : base("The record change was refused.") => Reason = RecordLinkRefusal.NotFound;

    public RecordLinkRefusedException(string message, Exception innerException)
        : base(message, innerException) => Reason = RecordLinkRefusal.NotFound;

    public RecordLinkRefusal Reason { get; }
}
