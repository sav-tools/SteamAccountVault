using System.Windows.Threading;
using SAV.Core;
using SAV.Desktop.ViewModels;
using SAV.Infrastructure;
using SAV.Steam;

namespace SAV.DesktopTests;

/// <summary>
/// Runs a body of test code against a real <see cref="ShellViewModel"/> on a
/// real STA thread with a real SQLite store.
///
/// <para>Why this exists: until it did, the view model had no automated
/// coverage at all, and this project's own rules say logic with no coverage is
/// logic nothing can catch. An independent review then found five defects in
/// it -- two of them data-loss shaped -- by building this harness by hand,
/// throwing it away, and reporting the scenarios. Keeping it means the fixes
/// for those five are pinned rather than described.</para>
///
/// <para>The dispatcher is never pumped. <c>ShellViewModel</c> starts a
/// five-second poll timer in its constructor; with no message loop that timer
/// cannot fire, so a test's own call to <c>RefreshActiveOnly</c> is the only
/// thing that happens and the results are deterministic.</para>
/// </summary>
internal static class ShellHarness
{
    internal sealed class Context
    {
        public required ShellViewModel Shell { get; init; }
        public required MockSteamAdapter Steam { get; init; }
        public required AccountStore Store { get; init; }

        /// <summary>
        /// The real file on disk. A test needs it to reach the database
        /// with a second connection -- for instance to stamp a schema
        /// version the running build does not understand.
        /// </summary>
        public required string DatabasePath { get; init; }
    }

    /// <param name="arrange">
    /// Runs before the view model is constructed, so a test can seed Steam
    /// sessions and stored records that the first <c>Refresh()</c> will see.
    /// </param>
    public static void Run(
        Action<MockSteamAdapter, AccountStore> arrange,
        Action<Context> body,
        IDataProtector? protector = null,
        Action<AccountStore>? seedUnder = null,
        IDataProtector? seedProtector = null,
        Action<string>? tamperWith = null)
    {
        ArgumentNullException.ThrowIfNull(arrange);
        ArgumentNullException.ThrowIfNull(body);

        Exception? escaped = null;
        var folder = Path.Combine(
            Path.GetTempPath(), "sav-shell-" + Guid.NewGuid().ToString("N"));

        var thread = new Thread(() =>
        {
            AccountStore? store = null;
            try
            {
                Directory.CreateDirectory(folder);
                var path = Path.Combine(folder, "accounts.db");

                // Lets a test write records under one protector and then open
                // the same file under another -- the "database moved to a
                // different Windows account" case, which cannot be reached by
                // arranging state through a single store.
                if (seedUnder is not null)
                {
                    using (var first = new AccountStore(path, seedProtector)) seedUnder(first);
                    Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
                }

                // Writes the file DIRECTLY, between the seed and the open
                // the test is about. Some damage cannot be arranged through
                // the store at all: a row written by a build older than the
                // store's own rules is exactly that shape.
                if (tamperWith is not null)
                {
                    tamperWith(path);
                    Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
                }

                store = new AccountStore(path, protector);

                var steam = new MockSteamAdapter { SteamRunning = true };
                steam.LivePids.Add(4242);
                arrange(steam, store);

                var shell = new ShellViewModel(
                    steam,
                    new SwitchCoordinator(steam),
                    store,
                    Dispatcher.CurrentDispatcher,
                    databasePath: "");

                body(new Context { Shell = shell, Steam = steam, Store = store, DatabasePath = path });
            }
            catch (Exception ex)
            {
                escaped = ex;
            }
            finally
            {
                store?.Dispose();

                // The dispatcher holds the timer and the collection view; shut
                // it down so the thread can exit rather than being abandoned
                // once per test.
                Dispatcher.CurrentDispatcher.InvokeShutdown();
                try { Directory.Delete(folder, recursive: true); } catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();

        if (!thread.Join(TimeSpan.FromSeconds(60)))
            throw new TimeoutException("The STA test thread did not finish.");

        if (escaped is not null)
            throw new InvalidOperationException("The test body threw on the STA thread.", escaped);
    }

    /// <summary>A stored record for an account Steam also remembers.</summary>
    public static AccountRecord Record(
        uint accountId, string accountName, string alias,
        string? group = null, string? color = null, string? notes = null,
        bool favorite = false, bool archived = false) => new()
        {
            Id = Guid.NewGuid(),
            Alias = alias,
            Identity = accountId == 0 ? null : SteamIdentity.FromAccountId(accountId),
            AccountName = accountName,
            Group = group,
            Color = color,
            Notes = notes,
            Favorite = favorite,
            Archived = archived,
        };

    /// <summary>
    /// A remembered Steam session with a persona name of the caller's
    /// choosing, which <c>MockSteamAdapter.Account</c> derives from the id and
    /// so cannot share between two accounts. Persona names are NOT unique in
    /// Steam, and that is the premise of a whole class of defect here.
    /// </summary>
    public static SteamAccountInfo Session(uint accountId, string accountName, string persona) => new()
    {
        Identity = SteamIdentity.FromAccountId(accountId),
        AccountName = accountName,
        PersonaName = persona,
        AutoLogin = false,
        RememberPassword = true,
        WantsOfflineMode = false,
        LastSeen = DateTimeOffset.UnixEpoch.AddSeconds(accountId),
    };
}
