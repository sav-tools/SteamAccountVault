namespace SAV.Infrastructure;

/// <summary>
/// What is actually true about this database's metadata protection.
///
/// <para>This exists because a single <c>bool</c> cannot answer it. An
/// earlier version of the footer read one, and was wrong in two different
/// directions at once: a database carried over from another Windows user said
/// "stored as plain text" when the text was in fact encrypted and merely
/// unreadable here, and a database whose free pages could not be rewritten
/// said "encrypted" while the old plaintext was still sitting in the file.
/// That is the "one value answering two questions" trap in CLAUDE.md, which
/// the status filter had already paid for once.</para>
/// </summary>
public enum MetadataProtectionState
{
    /// <summary>Encrypted here, readable here. The ordinary case.</summary>
    Protected,

    /// <summary>
    /// Encrypted, but the file's free space could not be rewritten after the
    /// upgrade, so older copies of the text may still be inside it. The new
    /// values are protected; the file is not clean.
    /// </summary>
    ProtectedButOldTextMayRemain,

    /// <summary>
    /// The key is there and is valid, but belongs to a different Windows
    /// account or a different computer. <b>The data is encrypted, not lost
    /// and not plaintext</b> -- it simply cannot be opened here. Saying
    /// "unavailable" in this state tells the user the opposite of the truth.
    /// </summary>
    KeyBelongsToAnotherUser,

    /// <summary>
    /// Windows protection does not work on this machine at all, so the alias,
    /// group and notes are stored as plain text. SAV still runs; it says so
    /// rather than claiming a protection it is not providing.
    /// </summary>
    Unavailable,

    /// <summary>
    /// The data IS encrypted, the key will not open here, and Windows
    /// protection does not work on this machine at all.
    ///
    /// <para><b>Distinct from both of its neighbours, and the distinction
    /// is the whole reason this enum is not a bool.</b> It is not
    /// <see cref="Unavailable"/>, because that state's text says the names
    /// and notes are "stored as plain text" -- here they are ciphertext in
    /// a version-2 file, and saying plaintext is the exact wrong-direction
    /// claim this type exists to stop. It is not
    /// <see cref="KeyBelongsToAnotherUser"/> either, because the remedy
    /// differs: re-keying needs working protection, so offering it here
    /// puts a button on screen that can only fail.</para>
    ///
    /// <para>Reached by a reset Windows profile or a lost DPAPI master key,
    /// and by any failure that leaves the store with no usable key over a
    /// file that has already been migrated.</para>
    /// </summary>
    EncryptedButProtectionBrokenHere,

    /// <summary>
    /// The key opens, but some individual rows do not: damaged ciphertext,
    /// or values that came from somewhere else.
    ///
    /// <para><b>Distinct from <see cref="KeyBelongsToAnotherUser"/> on
    /// purpose, and the distinction is load-bearing.</b> An earlier version
    /// mapped this onto that one, which put the "Start again on this machine"
    /// card on screen in a state where the store refuses to re-key at all --
    /// the key opens, so <c>StartAgainOnThisMachine</c> throws before doing
    /// anything, and the button could only ever report failure. It also let a
    /// single tampered row tell the user their whole database belonged to
    /// another Windows account.</para>
    ///
    /// <para>Re-keying is the wrong remedy here anyway: with a working key it
    /// would rewrite the protected fields of every row, including all the
    /// ones that are perfectly readable.</para>
    /// </summary>
    SomeRecordsUnreadable,

    /// <summary>
    /// The file is encrypted, the key works, the rows that ARE encrypted read
    /// back -- and at least one record is still sitting in the file as plain
    /// text that SAV could not repair.
    ///
    /// <para>This is not the same as <see cref="ProtectedButOldTextMayRemain"/>,
    /// which is about discarded copies in free pages. This is the live value.
    /// It is reached when an older build, from before metadata protection
    /// existed, wrote a record into a database that had already been
    /// encrypted: the version guard stops new code opening an old file, and
    /// nothing stops old code opening a new one. SAV repairs such rows on
    /// open; this state means a repair was attempted and did not finish --
    /// typically because the recomputed alias key collided with a row that
    /// was already encrypted, since the old build checked uniqueness against
    /// plaintext keys and could create a duplicate the new scheme refuses.
    /// </para>
    ///
    /// <para>The footer must not claim protection while this holds. One
    /// readable row in the clear is exactly the condition the badge exists to
    /// report.</para>
    /// </summary>
    SomeRecordsStillPlainText,
}
