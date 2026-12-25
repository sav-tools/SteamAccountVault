using SAV.Core;
using SAV.Infrastructure;
using SAV.Recovery;

namespace SavSecurityTest;

/// <summary>
/// Makes SAV's own store and recovery code leave every kind of file they can
/// leave beside a database: interrupted backups, copies set aside, a damaged
/// original, the note about owed work. None of the names is written here except
/// where a killed process would have left that very file.
///
/// <para>Shared on purpose. The unit tests run it against the source and compare
/// the result with the uninstaller's list; the installer test runs it in Windows
/// Sandbox against the shipped files and then uninstalls.</para>
/// </summary>
internal static class RecoveryArtifacts
{
    public static void Make(string folder, string name, uint firstId)
    {
        Directory.CreateDirectory(folder);
        var db = Path.Combine(folder, name + ".db");
        var bak = db + ".bak";

        using (var store = new AccountStore(db))
        {
            store.Save(Record(name + " one", firstId));
            store.Save(Record(name + " two", firstId + 1));

            // Two ordinary starts: the backup, and the one before it.
            Backup(store, bak);
            Backup(store, bak);

            // A process killed between writing a backup and giving it its name
            // leaves a complete database under each working name. The next
            // backup sets them aside.
            File.Copy(bak, bak + ".new");
            Backup(store, bak);
            File.Copy(bak, bak + ".tmp");
            store.BackupTo(bak);
            File.Copy(bak, bak + ".new.tmp");
            Backup(store, bak);
            File.Copy(bak, bak + ".1.tmp");
            KeptCopies.MoveAside(bak + ".1.tmp");

            // The user said no to a restore: every copy is set aside.
            KeptCopies.SetAside(bak);
            KeptCopies.MoveAside(bak + ".1");
            Backup(store, bak);
            Backup(store, bak);

            store.BackupTo(AccountStore.BeforeRekeyPath(db, DateTimeOffset.Now));
            new UserPreferences().Save(db);
        }

        // The database is damaged with its log still beside it; restoring moves
        // both aside.
        File.WriteAllText(db, "this is not a database");
        File.WriteAllText(db + "-wal", "nor is this its log");
        var restored = new RecoveryEngine(db, bak, AccountStore.IsIntactDatabase).Restore();
        if (!restored.Restored) throw new InvalidOperationException("the restore did not happen: " + restored.Explanation);

        if (!OwedProtection.Record(db, bak + ".1")) throw new InvalidOperationException("the note was not written");

        // And what the next kill would leave again.
        File.Copy(bak, bak + ".new");
        File.Copy(bak, bak + ".tmp");
    }

    private static void Backup(AccountStore store, string path)
    {
        if (!store.BackupToIfSafe(path, out var why)) throw new InvalidOperationException("no backup: " + why);
    }

    private static AccountRecord Record(string alias, uint id) => new()
    {
        Id = Guid.NewGuid(),
        Alias = alias,
        Group = "made up",
        Notes = "made up",
        AccountName = "artifact" + id,
        Identity = SteamIdentity.FromAccountId(id),
    };
}
