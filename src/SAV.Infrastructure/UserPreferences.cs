using System.Text.Json;

namespace SAV.Infrastructure;

/// <summary>
/// The handful of choices SAV remembers between launches: language, theme,
/// whether the window is locked behind Windows Hello, and which view the
/// account list opens in.
///
/// <para>None of these were remembered at all. SAV had no settings store, so
/// an Arabic-speaking user re-selected Arabic on every launch, and the
/// Windows Hello lock -- a security feature -- silently turned itself off
/// every time the app restarted. A toggle that forgets is not an optional
/// feature; it is a control that does not work.</para>
///
/// <para>This lives in <c>SAV.Infrastructure</c> rather than in the WPF
/// project on purpose. Logic written in <c>SAV.Desktop</c> has no automated
/// coverage, and this repository has already shipped a user-visible defect
/// that way. Everything here is plain .NET and is pinned by
/// <c>UserPreferencesTests</c>; the desktop layer only wires it up.</para>
///
/// <para>Holds no account data and no secret -- four preferences, nothing
/// else. It must never grow to hold either: the file is written in the clear
/// beside the database, and the backup rotation does not protect it.</para>
/// </summary>
public sealed class UserPreferences
{
    /// <summary>"en" or "ar". Anything else loads as "en".</summary>
    public string Language { get; set; } = "en";

    /// <summary>"dark" or "light". Anything else loads as "dark".</summary>
    public string Theme { get; set; } = "dark";

    /// <summary>Lock the window behind Windows Hello on start.</summary>
    public bool UseWindowsHello { get; set; }

    /// <summary>0 cards, 1 compact list, 2 table. Out of range loads as 0.</summary>
    public int ViewMode { get; set; }

    /// <summary>
    /// Check for a new release once a day in the background. OFF unless the
    /// user turns it on; a file written by 1.0.2, which has no such field,
    /// loads as off. A check never downloads or installs anything.
    /// </summary>
    public bool CheckForUpdatesDaily { get; set; }

    /// <summary>
    /// Beside the database and named after it, not inside it.
    ///
    /// <para>Named after it because the demo database and the real one live in
    /// the SAME folder, separated only by filename. A single shared
    /// settings.json would have let a <c>--mock</c> screenshot run rewrite the
    /// real app's preferences, so capturing documentation screenshots would
    /// silently change the user's language, theme and lock.</para>
    ///
    /// <para>The name deliberately does not begin with the database's full
    /// filename: <c>RecoveryEngine</c> and <c>KeptCopies</c> enumerate that
    /// folder for <c>accounts.db.bak*</c> and <c>accounts.db.kept-*</c>, and a
    /// preferences file caught by either would be counted as a backup
    /// generation.</para>
    /// </summary>
    public static string PathFor(string databasePath)
    {
        var full = Path.GetFullPath(databasePath);
        return Path.Combine(
            Path.GetDirectoryName(full) ?? ".",
            Path.GetFileNameWithoutExtension(full) + ".settings.json");
    }

    /// <summary>
    /// Reads the preferences, or returns the defaults. NEVER throws and never
    /// reports failure, because there is no failure worth reporting: a
    /// preferences file SAV cannot read is one the user can recreate by
    /// clicking two toggles, and refusing to start over it would be absurd.
    /// Contrast <see cref="Save"/>, which does report.
    /// </summary>
    public static UserPreferences Load(string databasePath)
    {
        try
        {
            var path = PathFor(databasePath);
            var info = new FileInfo(path);

            // Capped before reading, for the same reason OwedProtection caps
            // its note: an enormous file here would otherwise be read whole
            // into memory during startup. Real ones are a couple of hundred
            // bytes.
            if (!info.Exists || info.Length > 64 * 1024) return new UserPreferences();

            var loaded = JsonSerializer.Deserialize<UserPreferences>(File.ReadAllText(path));
            return loaded is null ? new UserPreferences() : loaded.Sanitised();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
        {
            return new UserPreferences();
        }
    }

    /// <summary>
    /// Writes the preferences. Returns false if they were not stored, so the
    /// caller can decide what to do rather than assume it worked -- ignoring
    /// what a write returns is a mistake this project has already paid for
    /// once, in the backup rotation.
    ///
    /// <para>Written to a temporary file and moved into place, so an
    /// interrupted write leaves the previous preferences intact rather than a
    /// half-written file that loads as defaults.</para>
    /// </summary>
    public bool Save(string databasePath)
    {
        var path = PathFor(databasePath);
        var temporary = path + ".tmp";
        var created = false;

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            // A link or a leftover under this name is removed, and the file is
            // then created or not written at all: something that took the name
            // in between is never opened. As the updater does.
            File.Delete(temporary);
            using (var file = CreateNew(temporary))
            {
                created = true;
                JsonSerializer.Serialize(
                    file, Sanitised(), new JsonSerializerOptions { WriteIndented = true });
                // The contents before the name, or a power cut could leave the
                // real name on an empty file.
                file.Flush(flushToDisk: true);
            }
            File.Move(temporary, path, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
        {
            // Leave nothing half-finished behind on the way out.
            // Only what this call made: a name somebody else took is not SAV's.
            try { if (created) File.Delete(temporary); }
            catch (Exception inner)
                when (inner is IOException or UnauthorizedAccessException) { }

            return false;
        }
    }

    /// <summary>Fails when the name exists, whatever it is.</summary>
    internal static FileStream CreateNew(string path) =>
        new(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);

    /// <summary>
    /// Replaces anything unrecognised with the default. A hand-edited or
    /// truncated file should leave SAV in a state the user can see and
    /// change, never in one the UI cannot represent -- a ViewMode of 7 would
    /// show an account list with every view hidden, which reads as SAV having
    /// lost the accounts.
    /// </summary>
    private UserPreferences Sanitised() => new()
    {
        Language = Language == "ar" ? "ar" : "en",
        Theme = Theme == "light" ? "light" : "dark",
        UseWindowsHello = UseWindowsHello,
        ViewMode = ViewMode is 0 or 1 or 2 ? ViewMode : 0,
        CheckForUpdatesDaily = CheckForUpdatesDaily,
    };
}
