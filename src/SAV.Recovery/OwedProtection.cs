namespace SAV.Recovery;

/// <summary>
/// A durable note that SAV owes a file protection it could not carry out, so a
/// later startup finishes the job instead of forgetting it.
///
/// <para>This exists for one state, and it took a re-verification to see it.
/// When a restore SUCCEEDS, the generation behind the live backup becomes the
/// only copy of anything the live backup does not itself hold, and this startup
/// is about to age it out -- so the policy moves it out of the rotation's way
/// first. If that move fails, because something else has the file open, the
/// policy used to withhold this startup's refresh and carry on. Its own comment
/// said the protection "will be offered again on a later start once whatever
/// holds the file has let go". That was false. The restore made the primary
/// healthy, so every later start takes the healthy path, which never looks at
/// the rotated generation at all and allows the refresh immediately. The user
/// was told nothing, and the records died on the next launch.</para>
///
/// <para>The obvious alternative was to make the rotation itself refuse to age
/// out a generation holding records the incoming backup lacks. That is wrong,
/// and the reason is worth keeping: the post-restore state is byte-for-byte the
/// state a user leaves behind by deleting a record and restarting. A rule that
/// reads the files cannot tell those apart, so it either freezes the backup
/// after every ordinary deletion or ages the records out anyway. What
/// distinguishes them is not on disk at all -- it is that SAV already decided
/// this file needed protecting and could not do it. So that decision is what
/// gets written down.</para>
///
/// <para>The marker carries no account data, by design. Its existence is the
/// whole message; the text inside is for a user who finds the file and wonders
/// what it is. Nothing parses it, so there is no malformed-marker case to get
/// wrong.</para>
/// </summary>
public static class OwedProtection
{
    /// <summary>
    /// Deliberately derived from the DATABASE path, not the backup path.
    /// <see cref="KeptCopies.Beside"/> enumerates <c>accounts.db.bak*</c> and
    /// treats what it finds as copies of the user's records; a marker named
    /// <c>accounts.db.bak.1.owed</c> would be picked up as one, offered to the
    /// user as a kept copy, and moved aside under a <c>.kept-</c> name.
    /// </summary>
    private const string Suffix = ".owed";

    public static string PathFor(string databasePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        return Path.GetFullPath(databasePath) + Suffix;
    }

    /// <summary>
    /// True when a protection is owed. Any failure to look is reported as
    /// owed: the cost of retrying a move that has already been done is one
    /// redundant file comparison, and the cost of skipping one is the user's
    /// records.
    /// </summary>
    public static bool Exists(string databasePath)
    {
        try
        {
            var path = PathFor(databasePath);

            // Directory.Exists as well as File.Exists, because an audit found
            // the gap and it inverted the doc paragraph above. A DIRECTORY at
            // the note's path made File.Exists answer false, which reads as
            // "nothing is owed" -- so the refresh went ahead and aged out the
            // very generation the note existed to protect, while Record could
            // never succeed. Anything at all sitting at this path means SAV
            // cannot keep its own note there, which is the one state where the
            // obligation must be assumed rather than denied.
            return File.Exists(path) || Directory.Exists(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return true;
        }
    }

    /// <summary>
    /// True when something other than SAV's own note is sitting at the note's
    /// path, so the obligation can neither be recorded nor discharged. The
    /// caller names this path to the user: an audit found SAV reporting that it
    /// could not protect <c>accounts.db.bak.1</c> without ever mentioning the
    /// thing actually blocking it.
    /// </summary>
    public static bool IsBlocked(string databasePath)
    {
        try
        {
            var path = PathFor(databasePath);

            // File.Exists as well as Directory.Exists. A fourth audit caught
            // this testing directories alone, which made the fix half a fix:
            // a READ-ONLY note is the state the read-back check in Record
            // exists for, and it is a file. Record would correctly refuse it
            // and then IsBlocked would say nothing was in the way, so the
            // message named accounts.db.bak.1 and never mentioned the note --
            // verbatim the defect this method was added to close, surviving
            // for the commoner of the two causes. This is only ever called
            // after Record has already failed, so anything at all sitting
            // here is what is blocking it.
            return File.Exists(path) || Directory.Exists(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return true;
        }
    }

    /// <summary>
    /// Writes the note. Returns false if it is not on disk afterwards -- which
    /// is the one case where the policy has nothing durable to hold the
    /// obligation and must refuse to start rather than carry on quietly.
    /// </summary>
    public static bool Record(string databasePath, string target)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(target);

        string path;
        try
        {
            path = PathFor(databasePath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }

        // A reparse point here is the same hazard RecoveryEngine.IsUnsafePath
        // exists for, and an audit pointed out the rule was applied to
        // accounts.db and accounts.db.bak and not to this file. SAV refuses to
        // write through a link it has not verified, whatever the file is for.
        if (RecoveryEngine.IsUnsafePath(path)) return false;

        try
        {
            File.WriteAllText(
                path,
                "Steam Account Vault left this note for itself.\r\n"
                + "\r\n"
                + "It needs to move a backup file out of the way of its own backup\r\n"
                + "rotation, and could not, because something else had the file open:\r\n"
                + "\r\n"
                + "    " + target + "\r\n"
                + "\r\n"
                + "Until that is done SAV will not refresh its backups, so the copies\r\n"
                + "it already has are safe. Accounts you add meanwhile are NOT backed\r\n"
                + "up, though, so it is worth sorting this out. SAV will try again\r\n"
                + "every time it starts.\r\n"
                + "\r\n"
                + "You can also sort it out yourself: COPY that file somewhere safe\r\n"
                + "first, and only then delete it. Deleting it without copying it\r\n"
                + "throws away the records it holds, and SAV will resume its backups\r\n"
                + "as soon as the file is gone. This note can go with it.\r\n"
                + "\r\n"
                + "There is no account data in this file.\r\n");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Fall through to the check below rather than reporting failure
            // outright: a write that threw partway still leaves a note, and a
            // note is all this is.
        }

        // Read it BACK, and check it names this obligation. Existence alone was
        // not enough, and an audit found why: over a read-only note left by an
        // earlier obligation, the write throws, the file is still there, and
        // Record reported success over text naming the PREVIOUS file -- the one
        // thing the note exists to tell anyone.
        try
        {
            // Length-capped before reading. The note SAV writes is a few
            // hundred bytes; anything larger is not SAV's note, so there is
            // nothing to learn by reading it. Without the cap, a huge
            // UNWRITABLE file at this path makes the write above throw (so the
            // truncation never happens) and ReadAllText then throws
            // OutOfMemoryException -- which every catch filter in NeverThrows,
            // Decide and the global handler deliberately excludes, so it would
            // escape startup. Contrived, and a cheap thing to close.
            var info = new FileInfo(path);
            if (!info.Exists || info.Length > 64 * 1024) return false;

            return File.ReadAllText(path).Contains(target, StringComparison.Ordinal);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// Discharges the obligation. Returns false if the note is still there.
    ///
    /// <para>Callers must act on that <c>false</c>. It used to say the cost was
    /// "a redundant retry on the next start and nothing else", which stopped
    /// being true when <c>Discharge</c> began pausing the backup rotation and
    /// telling the user: a <c>false</c> now stops SAV taking any new backup
    /// until the note is gone. The sentence survived the change because it
    /// lives on the callee while the design moved at the call site — the same
    /// way a superseded comment outlived its code twice before in this
    /// component.</para>
    /// </summary>
    public static bool Clear(string databasePath)
    {
        string path;
        try
        {
            path = PathFor(databasePath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }

        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Same as above: ask the file system rather than the exception.
        }

        try
        {
            // Directory.Exists too, matching Exists above. It reported success
            // over a directory it had not touched and could not touch, so the
            // caller believed the obligation discharged.
            return !File.Exists(path) && !Directory.Exists(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
