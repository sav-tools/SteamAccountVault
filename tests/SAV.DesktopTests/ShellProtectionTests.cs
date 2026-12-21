using System.Security.Cryptography;
using SAV.Desktop.ViewModels;
using SAV.Core;
using SAV.Infrastructure;
using SAV.Localization;
using Xunit;

namespace SAV.DesktopTests;

/// <summary>
/// What the interface says and does when metadata protection is not in its
/// ordinary state. The footer used to read a single bool here and was wrong
/// in two directions at once, so each state is pinned separately.
/// </summary>
[Collection("language")]
public sealed class ShellProtectionTests
{
    /// <summary>DPAPI CurrentUser, modelled: blobs are stamped with a user.</summary>
    private sealed class UserScopedProtector : IDataProtector
    {
        public byte Who { get; init; } = 1;

        public byte[] Protect(byte[] plaintext)
        {
            var copy = new byte[plaintext.Length + 1];
            copy[0] = Who;
            for (var i = 0; i < plaintext.Length; i++) copy[i + 1] = (byte)(plaintext[i] ^ 0x5A);
            return copy;
        }

        public byte[] Unprotect(byte[] ciphertext)
        {
            if (ciphertext.Length == 0 || ciphertext[0] != Who)
                throw new CryptographicException("protected by a different user");
            var copy = new byte[ciphertext.Length - 1];
            for (var i = 0; i < copy.Length; i++) copy[i] = (byte)(ciphertext[i + 1] ^ 0x5A);
            return copy;
        }
    }

    /// <summary>Opens the key it made, and no stored field. Damage, not another user.</summary>
    private sealed class ProtectsButNeverOpens : IDataProtector
    {
        private readonly Dictionary<string, byte[]> _roundTrip = [];
        private bool _keyDone;

        public byte[] Protect(byte[] plaintext)
        {
            var copy = new byte[plaintext.Length];
            for (var i = 0; i < plaintext.Length; i++) copy[i] = (byte)(plaintext[i] ^ 0x5A);
            if (!_keyDone) { _roundTrip[Convert.ToBase64String(copy)] = plaintext; _keyDone = true; }
            return copy;
        }

        public byte[] Unprotect(byte[] ciphertext) =>
            _roundTrip.TryGetValue(Convert.ToBase64String(ciphertext), out var plain)
                ? plain
                : throw new CryptographicException("this value does not open here");
    }

    private sealed class NoProtection : IDataProtector
    {
        public byte[] Protect(byte[] plaintext) => throw new CryptographicException("none");
        public byte[] Unprotect(byte[] ciphertext) => throw new CryptographicException("none");
    }

    [Fact]
    public void A_row_left_in_plain_text_is_not_described_as_fully_encrypted()
    {
        // The enum is not the claim the user reads. This project has already
        // shipped a state whose footer said "stored as plain text" about a
        // fully encrypted file, because a new enum value was pointed at a
        // neighbour's strings -- so what is asserted here is the rendered
        // text, in both languages.
        const string Shared = "Main Account";

        ShellHarness.Run(
            (_, store) => store.Save(ShellHarness.Record(521, "login521", "ignored")),
            ctx =>
            {
                Assert.Equal(
                    MetadataProtectionState.SomeRecordsStillPlainText,
                    ctx.Shell.ProtectionState);

                // The footer must not claim protection over a readable row.
                Assert.False(ctx.Shell.MetadataProtected);
                Assert.False(ctx.Shell.KeyBelongsToAnotherUser);

                Assert.Equal(Strings.Get("Security.BadgeStillPlain"), ctx.Shell.ProtectionBadge);
                Assert.Equal(Strings.Get("Security.BadgeSubStillPlain"), ctx.Shell.ProtectionDetail);

                // Its own words, not borrowed from a neighbouring state.
                Assert.NotEqual(Strings.Get("Security.Badge"), ctx.Shell.ProtectionBadge);
                Assert.NotEqual(Strings.Get("Security.BadgeSub"), ctx.Shell.ProtectionDetail);
                Assert.NotEqual(Strings.Get("Security.BadgeSubUnprotected"), ctx.Shell.ProtectionDetail);
                Assert.NotEqual(Strings.Get("Security.BadgeSubUnknown"), ctx.Shell.ProtectionDetail);

                // The reason has to be there as well: ProtectionProblem is
                // what the footer shows as its tooltip, and a state with a
                // null reason behind it draws no tooltip at all.
                Assert.False(string.IsNullOrWhiteSpace(ctx.Shell.ProtectionProblem));

                // And it is translated, not left in English. Read from the
                // table rather than by calling SetLanguage, which is
                // process-global and fires LanguageChanged -- xUnit runs test
                // classes in parallel here, so switching the language would
                // reach into whatever else is mid-assertion on another
                // thread.
                var (badgeEn, badgeAr) = Strings.Both("Security.BadgeStillPlain");
                var (detailEn, detailAr) = Strings.Both("Security.BadgeSubStillPlain");
                Assert.Equal("حماية جزئية", badgeAr);
                Assert.NotEqual(badgeEn, badgeAr);
                Assert.NotEqual(detailEn, detailAr);
                Assert.False(string.IsNullOrWhiteSpace(detailAr));
            },
            seedUnder: store => store.Save(ShellHarness.Record(522, "login522", Shared)),
            tamperWith: path =>
            {
                // A build from before metadata protection: plaintext alias,
                // and an alias_key that is the alias uppercased.
                //
                // TWO rows, deliberately. One collides with the encrypted
                // row above and cannot be repaired; the other repairs
                // cleanly. That mixture is what reaches the footer with a
                // successful scrub AND a leftover row in the same pass --
                // the combination that left this state with no reason
                // behind it, and so no tooltip.
                using var raw = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={path}");
                raw.Open();

                foreach (var alias in new[] { Shared, "Repairs Cleanly" })
                {
                    using var cmd = raw.CreateCommand();
                    cmd.CommandText = """
                        INSERT INTO accounts (id, steam_id64, account_name, alias, alias_key,
                                              created, updated)
                        VALUES ($id, NULL, NULL, $alias, $key, $now, $now)
                        """;
                    cmd.Parameters.AddWithValue("$id", Guid.NewGuid().ToString());
                    cmd.Parameters.AddWithValue("$alias", alias);
                    cmd.Parameters.AddWithValue("$key", alias.ToUpperInvariant());
                    cmd.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToString("o"));
                    cmd.ExecuteNonQuery();
                }
            });
    }

    [Fact]
    public void The_ordinary_state_says_encrypted()
    {
        ShellHarness.Run(
            (_, store) => store.Save(ShellHarness.Record(501, "login501", "Mine")),
            ctx =>
            {
                Assert.Equal(MetadataProtectionState.Protected, ctx.Shell.ProtectionState);
                Assert.True(ctx.Shell.MetadataProtected);
                Assert.False(ctx.Shell.KeyBelongsToAnotherUser);
                Assert.Equal(Strings.Get("Security.BadgeSub"), ctx.Shell.ProtectionDetail);
            });
    }

    [Fact]
    public void A_machine_without_protection_says_plain_text_and_does_not_claim_encryption()
    {
        ShellHarness.Run(
            (_, store) => store.Save(ShellHarness.Record(502, "login502", "Mine")),
            ctx =>
            {
                Assert.Equal(MetadataProtectionState.Unavailable, ctx.Shell.ProtectionState);
                Assert.False(ctx.Shell.MetadataProtected);
                Assert.False(ctx.Shell.KeyBelongsToAnotherUser);
                Assert.Equal(Strings.Get("Security.BadgeSubUnprotected"), ctx.Shell.ProtectionDetail);
            },
            protector: new NoProtection());
    }

    [Fact]
    public void Another_windows_account_is_not_described_as_unprotected()
    {
        // The case the single bool got backwards. The data IS encrypted here.
        // Telling the user it is plain text would be the opposite of the
        // truth, and would invite them to retype records that are intact.
        ShellHarness.Run(
            (_, _) => { },
            ctx =>
            {
                Assert.Equal(MetadataProtectionState.KeyBelongsToAnotherUser, ctx.Shell.ProtectionState);
                Assert.False(ctx.Shell.MetadataProtected);
                Assert.True(ctx.Shell.KeyBelongsToAnotherUser);

                Assert.Equal(Strings.Get("Security.BadgeSubAnotherUser"), ctx.Shell.ProtectionDetail);
                Assert.NotEqual(Strings.Get("Security.BadgeSubUnprotected"), ctx.Shell.ProtectionDetail);

                // And the row says so rather than looking like an ordinary
                // account that has simply lost its name.
                var row = Assert.Single(ctx.Shell.Accounts);
                Assert.True(row.IsLocked);
            },
            protector: new UserScopedProtector { Who = 2 },
            seedUnder: store => store.Save(ShellHarness.Record(503, "login503", "Private name", notes: "private")),
            seedProtector: new UserScopedProtector());
    }

    [Fact]
    public void Editing_a_locked_account_is_refused_in_words_rather_than_crashing()
    {
        // Both refusal types derive from Exception, so before Mutate caught
        // them this escaped into WPF and took the app down.
        //
        // The message is the DATABASE-level one, not the per-record one:
        // when the key itself will not open, nothing can be saved at all,
        // and saying only "this account" would invite the user to try the
        // next row. Edit.Locked is still reached when the key is fine and a
        // single row's ciphertext is damaged.
        ShellHarness.Run(
            (_, _) => { },
            ctx =>
            {
                var row = Assert.Single(ctx.Shell.Accounts);
                ctx.Shell.EditAccount(row, alias: "A new name", group: null, notes: null, color: null);

                Assert.Equal(Strings.Get("Edit.CannotProtect"), ctx.Shell.StorageMessage);
            },
            protector: new UserScopedProtector { Who = 2 },
            seedUnder: store => store.Save(ShellHarness.Record(504, "login504", "Private name")),
            seedProtector: new UserScopedProtector());
    }

    [Fact]
    public void Starting_again_takes_two_presses_and_then_unlocks_the_records()
    {
        ShellHarness.Run(
            (_, _) => { },
            ctx =>
            {
                var shell = ctx.Shell;
                Assert.True(shell.KeyBelongsToAnotherUser);

                // First press explains and changes nothing.
                shell.StartAgainOnThisMachineCommand.Execute(null);
                Assert.True(shell.RekeyArmed);
                Assert.Equal(Strings.Get("Rekey.Confirm"), shell.StorageMessage);
                Assert.True(shell.KeyBelongsToAnotherUser);
                Assert.True(Assert.Single(shell.Accounts).IsLocked);

                // Second press performs it.
                shell.StartAgainOnThisMachineCommand.Execute(null);
                Assert.False(shell.RekeyArmed);
                Assert.False(shell.KeyBelongsToAnotherUser);
                Assert.Equal(MetadataProtectionState.Protected, shell.ProtectionState);

                var row = Assert.Single(shell.Accounts);
                Assert.False(row.IsLocked);
                Assert.Equal("login505", row.AccountName);
            },
            protector: new UserScopedProtector { Who = 2 },
            seedUnder: store => store.Save(ShellHarness.Record(505, "login505", "Private name")),
            seedProtector: new UserScopedProtector());
    }

    [Fact]
    public void A_damaged_row_does_not_offer_the_re_key_card()
    {
        // The card is only shown when KeyBelongsToAnotherUser. Showing it for
        // damage would be a button that cannot work: the store refuses to
        // re-key a database whose key opens, so both presses would end in
        // Rekey.Failed.
        ShellHarness.Run(
            (_, store) => store.Save(ShellHarness.Record(507, "login507", "Mine")),
            ctx =>
            {
                var shell = ctx.Shell;
                Assert.Equal(MetadataProtectionState.SomeRecordsUnreadable, shell.ProtectionState);

                // Neither of the two states the card and the plain-text
                // wording belong to.
                Assert.False(shell.KeyBelongsToAnotherUser);
                Assert.False(shell.MetadataProtected);
                Assert.NotEqual(Strings.Get("Security.BadgeSubUnprotected"), shell.ProtectionDetail);
                Assert.NotEqual(Strings.Get("Security.BadgeSubAnotherUser"), shell.ProtectionDetail);
                Assert.Equal(Strings.Get("Security.BadgeSubDamaged"), shell.ProtectionDetail);

                // The row still says it cannot be read, which is where the
                // user needs the information.
                Assert.True(Assert.Single(shell.Accounts).IsLocked);

                // And pressing the command anyway does nothing at all.
                shell.StartAgainOnThisMachineCommand.Execute(null);
                Assert.False(shell.RekeyArmed);
                Assert.NotEqual(Strings.Get("Rekey.Failed"), shell.StorageMessage);

                // Editing the damaged row reaches Mutate's
                // ProtectedDataUnreadableException arm, and this is the only
                // test that drives it. The arm had one -- the locked-account
                // test -- until that test was repointed at the newer
                // database-level ProtectionUnavailableException refusal and
                // nothing took its place; deleting the whole catch block left
                // all thirty desktop tests green. CLAUDE.md's rule for a new
                // exception type is a catch AND a test that drives the path,
                // and this is the exception type that rule was written for.
                //
                // The state matters: here the KEY opens and a single row's
                // ciphertext is damaged, so the database-level guard returns
                // early and the per-record one throws. Without the arm the
                // user gets "that change could not be saved" instead of being
                // told the row is locked.
                var damaged = Assert.Single(shell.Accounts);
                shell.DismissStorageMessageCommand.Execute(null);

                Assert.False(shell.EditAccount(
                    damaged, alias: "A new name", group: null, notes: null, color: null));
                Assert.Equal(Strings.Get("Edit.Locked"), shell.StorageMessage);
            },
            protector: new ProtectsButNeverOpens());
    }

    [Fact]
    public void Starting_again_does_nothing_when_the_key_already_opens()
    {
        ShellHarness.Run(
            (_, store) => store.Save(ShellHarness.Record(506, "login506", "Mine")),
            ctx =>
            {
                ctx.Shell.StartAgainOnThisMachineCommand.Execute(null);
                Assert.False(ctx.Shell.RekeyArmed);
                Assert.Equal("Mine", Assert.Single(ctx.Shell.Accounts).DisplayName);
            });
    }

    [Fact]
    public void The_rekey_tells_the_user_where_the_backup_is()
    {
        // The re-key backup is outside the .bak rotation and nothing ever
        // deletes it. If the message does not name it, the user has a full
        // copy of their database sitting in the data folder that they do not
        // know about and cannot be expected to find -- a leak of exactly the
        // data the backup exists to preserve.
        ShellHarness.Run(
            (_, _) => { },
            ctx =>
            {
                var shell = ctx.Shell;
                Assert.True(shell.KeyBelongsToAnotherUser);

                shell.StartAgainOnThisMachineCommand.Execute(null);   // arms
                shell.StartAgainOnThisMachineCommand.Execute(null);   // performs

                Assert.NotNull(shell.StorageMessage);
                Assert.Contains(
                    "accounts.before-rekey-", shell.StorageMessage!, StringComparison.Ordinal);
                Assert.Contains(".db", shell.StorageMessage!, StringComparison.Ordinal);
            },
            protector: new UserScopedProtector { Who = 2 },
            seedUnder: store => store.Save(ShellHarness.Record(508, "login508", "Private name")),
            seedProtector: new UserScopedProtector());
    }

    [Fact]
    public void A_database_that_cannot_be_unlocked_is_never_called_plain_text()
    {
        // The footer detail, not just the enum. With Windows protection
        // broken over an already-encrypted file, the state used to collapse
        // to Unavailable, whose text reads "your names and notes are stored
        // as plain text". Every value on disk is ciphertext, so that told
        // the user their private data was exposed when it was not -- and it
        // contradicted the Locked badge on every row beside it.
        ShellHarness.Run(
            (_, _) => { },
            ctx =>
            {
                var shell = ctx.Shell;

                Assert.Equal(MetadataProtectionState.EncryptedButProtectionBrokenHere,
                             shell.ProtectionState);
                Assert.Equal(Strings.Get("Security.BadgeSubBrokenHere"), shell.ProtectionDetail);
                Assert.NotEqual(Strings.Get("Security.BadgeSubUnprotected"), shell.ProtectionDetail);
                Assert.DoesNotContain("plain text", shell.ProtectionDetail!, StringComparison.OrdinalIgnoreCase);

                // And no re-key card: the button could only ever fail here.
                Assert.False(shell.KeyBelongsToAnotherUser);
                Assert.False(shell.MetadataProtected);

                // The rows still say Locked, which is now consistent with it.
                Assert.True(Assert.Single(shell.Accounts).IsLocked);
            },
            protector: new NoProtection(),
            seedUnder: store => store.Save(ShellHarness.Record(509, "login509", "Private name")),
            seedProtector: new UserScopedProtector());
    }

    [Fact]
    public void Editing_a_database_from_a_newer_build_is_refused_in_words()
    {
        // NewerDatabaseVersionException derives from Exception. CLAUDE.md's
        // rule for a new exception type is a catch AND a test that drives
        // the path; without this, an edit against a future database would
        // escape into WPF and take the application down.
        ShellHarness.Run(
            (_, store) => store.Save(ShellHarness.Record(510, "login510", "Mine")),
            ctx =>
            {
                // A second connection, as a newer build would have left it.
                using (var raw = new Microsoft.Data.Sqlite.SqliteConnection(
                           $"Data Source={ctx.DatabasePath}"))
                {
                    raw.Open();
                    using var cmd = raw.CreateCommand();
                    cmd.CommandText = "UPDATE schema_version SET version = 99";
                    cmd.ExecuteNonQuery();
                }

                var row = Assert.Single(ctx.Shell.Accounts);
                ctx.Shell.EditAccount(row, alias: "A new name", group: null, notes: null, color: null);

                Assert.Equal(Strings.Get("Edit.NewerVersion"), ctx.Shell.StorageMessage);
            });
    }

    [Fact]
    public void Searching_matches_an_encrypted_alias_and_an_encrypted_note()
    {
        // Filtering happens in the view model over decrypted values. With
        // the alias stored as base64 ciphertext, a filter that had been
        // left on the SQL side would match nothing at all -- and would look
        // like "no results" rather than like a defect.
        ShellHarness.Run(
            (_, store) =>
            {
                store.Save(ShellHarness.Record(511, "login511", "Needle alias", notes: "haystack"));
                store.Save(ShellHarness.Record(512, "login512", "Other account", notes: "nothing"));
            },
            ctx =>
            {
                var shell = ctx.Shell;
                Assert.Equal(MetadataProtectionState.Protected, shell.ProtectionState);

                List<string> Visible()
                {
                    shell.AccountsView.Refresh();
                    return shell.AccountsView.Cast<AccountItemViewModel>()
                                .Select(a => a.DisplayName).ToList();
                }

                shell.SearchText = "Needle";
                Assert.Equal(["Needle alias"], Visible());

                shell.SearchText = "haystack";
                Assert.Equal(["Needle alias"], Visible());

                shell.SearchText = "";
                Assert.Equal(2, Visible().Count);
            });
    }

    [Fact]
    public void A_record_with_no_steam_identity_at_all_still_renders_and_saves()
    {
        // The shape the one-off catalog.json import produces. The legacy
        // catalogue (versions 0.3.0-0.5.1) stored an alias, a group and two
        // flags against its OWN guid -- no SteamID64 and no account name --
        // so an imported record can match no Steam session, ever. No record
        // written by this build had looked like that, and the first time one
        // was going to be rendered was on the user's real data.
        ShellHarness.Run(
            (_, store) => store.Save(new AccountRecord
            {
                Id = Guid.NewGuid(),
                Alias = "Carried over",
                Group = "Old group",
                Archived = false,
                Identity = null,
                AccountName = null,
            }),
            ctx =>
            {
                var shell = ctx.Shell;

                // It is a row, not a swallowed record.
                var row = Assert.Single(shell.Accounts);
                Assert.Equal("Carried over", row.DisplayName);
                Assert.Equal("Old group", row.Group);

                // Steam does not remember it, so switching must be refused
                // -- and refused in the COMMAND, not only by a disabled
                // button, because the tray menu never consults a button.
                // Steam does not remember it -- it cannot, there is no
                // account name to remember -- so switching must be refused.
                //
                // 1.0.1: this line asserted PreviouslyRemembered, pinning the
                // very wording that made the user believe Steam had evicted
                // two sessions. Nothing shows Steam ever remembered a record
                // with no identity, so it is Unlinked.
                Assert.Equal(AccountDisplayStatus.Unlinked, row.Status);
                Assert.True(row.IsUnlinked);
                Assert.False(row.IsForgottenBySteam);
                Assert.False(row.CanSwitch);

                // Asserted by EXECUTING, not by reading CanExecute. Every
                // surface (both card buttons and the tray menu) gates on
                // CanSwitch, and SwitchTo re-checks it inside the command, so
                // the generated CanExecute is a property nothing consults;
                // pinning it would pin ceremony. What must be true is that a
                // press does nothing: an empty AutoLoginUser would shut the
                // user's Steam down to sign in as nobody.
                shell.SwitchToCommand.Execute(row);

                Assert.NotEqual(Page.Switching, shell.Page);
                Assert.False(row.IsSwitching);
                Assert.False(shell.Switching.IsRunning);
                Assert.Equal(0, ctx.Steam.ShutdownCount);
                Assert.Equal(0, ctx.Steam.StartCount);
                Assert.Null(ctx.Steam.SelectedAccountName);

                // And it is editable: a record the user cannot fix is worse
                // than one that was never imported.
                Assert.True(shell.EditAccount(row, alias: "Renamed", group: null, notes: null, color: null));
                Assert.Equal("Renamed", Assert.Single(ctx.Store.List()).Alias);
            });
    }

    [Fact]
    public void The_footer_tooltip_actually_carries_the_reason()
    {
        // MarkupBindingTests proves ShellWindow.xaml binds ProtectionProblem.
        // It cannot prove the property has a PRODUCER -- and it did not. The
        // store set its own ProtectionProblem in six places; the view model
        // copied it in none, so the declared [ObservableProperty] was null for
        // the whole life of the feature and a null ToolTip in WPF is no
        // tooltip. The binding existed, the greppable test passed, and the one
        // place that says WHICH thing went wrong still reached nobody.
        ShellHarness.Run(
            (_, _) => { },
            ctx =>
            {
                Assert.NotNull(ctx.Store.ProtectionProblem);
                Assert.Equal(ctx.Store.ProtectionProblem, ctx.Shell.ProtectionProblem);
                Assert.Contains("not working on this computer", ctx.Shell.ProtectionProblem!);
            },
            protector: new NoProtection(),
            seedUnder: store => store.Save(ShellHarness.Record(513, "login513", "Private")),
            seedProtector: new UserScopedProtector());
    }

    [Fact]
    public void A_state_that_could_not_be_read_is_not_reported_as_plain_text()
    {
        // The catch arm in RefreshProtectionState mapped ANY failure to read
        // the state onto Unavailable, whose detail line says the names and
        // notes are "stored as plain text". Asking the store is exactly what
        // failed, so what is on disk is the one thing not known -- and over a
        // migrated file it is ciphertext, making that the wrong-direction
        // claim the state enum exists to prevent. The arm is total and
        // ProtectionState executes SQL, so a busy or damaged database reaches
        // it during ordinary use.
        ShellHarness.Run(
            (_, store) => store.Save(ShellHarness.Record(514, "login514", "Mine")),
            ctx =>
            {
                // Disposing the store makes every later read throw, which is
                // what a database that has gone away looks like from here.
                ctx.Store.Dispose();
                ctx.Shell.Refresh();

                Assert.Equal(Strings.Get("Security.BadgeSubUnknown"), ctx.Shell.ProtectionDetail);
                Assert.NotEqual(Strings.Get("Security.BadgeSubUnprotected"), ctx.Shell.ProtectionDetail);
                Assert.DoesNotContain("plain text", ctx.Shell.ProtectionDetail!, StringComparison.OrdinalIgnoreCase);
                Assert.False(ctx.Shell.MetadataProtected);

                // And no stale reason left over from before the failure.
                Assert.Null(ctx.Shell.ProtectionProblem);
            });
    }
}
