namespace SAV.Updates;

/// <summary>
/// Why a release, a manifest or a package was refused. Every one of these
/// fails closed: nothing is downloaded or run past the point it is raised.
/// </summary>
public enum RejectionReason
{
    SignatureMissing,
    SignatureMalformed,
    UnknownKey,
    SignatureInvalid,
    ManifestTooLarge,
    ManifestMalformed,
    WrongProduct,
    WrongChannel,
    WrongArchitecture,
    VersionInvalid,
    ReleaseMismatch,
    StaleRelease,
    UnsafeFileName,
    PackageMissing,
    PackageTooLarge,
    HashMalformed,
    LengthMismatch,
    HashMismatch,
    UnsafeRedirect,
    TooManyRedirects,
    ResponseTooLarge,
    StagingUnsafe,
    UnexpectedPackage,
    /// <summary>The record of the newest release accepted so far could not be
    /// read or written, so SAV cannot tell a new release from a replayed one.</summary>
    HistoryUnavailable,
}

/// <summary>Thrown when a release fails a check. Its message never quotes
/// response content, so nothing a server sends reaches a log.</summary>
public sealed class UpdateRejectedException(RejectionReason reason)
    : Exception("Update refused: " + reason)
{
    public RejectionReason Reason { get; } = reason;
}
