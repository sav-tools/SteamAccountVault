using System.Diagnostics;
using SAV.Core;
using SAV.Infrastructure;
using Xunit;
using Xunit.Abstractions;

namespace SAV.UnitTests;

public sealed class AccountStoreTests(ITestOutputHelper output) : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "sav-store-" + Guid.NewGuid().ToString("N"));
    private AccountStore? _store;

    private AccountStore Store()
    {
        Directory.CreateDirectory(_dir);
        return _store ??= new AccountStore(Path.Combine(_dir, "accounts.db"));
    }

    private static AccountRecord Record(string alias, uint accountId = 0, string? group = null,
        bool favorite = false, bool archived = false) => new()
    {
        Id = Guid.NewGuid(),
        Alias = alias,
        Group = group,
        Favorite = favorite,
        Archived = archived,
        Identity = accountId == 0 ? null : SteamIdentity.FromAccountId(accountId),
        AccountName = accountId == 0 ? null : $"login{accountId}",
    };

    public void Dispose()
    {
        _store?.Dispose();
        try { if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true); }
        catch (IOException) { /* best effort */ }
    }

    // ------------------------------------------------------------ round trips

    [Fact]
    public void Saves_and_reads_a_record_with_every_field()
    {
        var record = new AccountRecord
        {
            Id = Guid.NewGuid(),
            Identity = SteamIdentity.FromAccountId(4242),
            AccountName = "login4242",
            Alias = "Main",
            Group = "Personal",
            Favorite = true,
            Archived = false,
            Color = "#3B82F6",
            Notes = "notes here",
            LastVerifiedLogin = DateTimeOffset.UtcNow,
        };

        Store().Save(record);
        var loaded = Store().Get(record.Id);

        Assert.NotNull(loaded);
        Assert.Equal("Main", loaded!.Alias);
        Assert.Equal("Personal", loaded.Group);
        Assert.True(loaded.Favorite);
        Assert.Equal("#3B82F6", loaded.Color);
        Assert.Equal("notes here", loaded.Notes);
        Assert.Equal(4242u, loaded.Identity!.Value.AccountId);
        Assert.NotNull(loaded.LastVerifiedLogin);
    }

    [Fact]
    public void Updates_an_existing_record_rather_than_duplicating_it()
    {
        var record = Record("Original");
        Store().Save(record);
        Store().Save(record with { Alias = "Renamed", Favorite = true });

        Assert.Equal(1, Store().Count());
        Assert.Equal("Renamed", Store().Get(record.Id)!.Alias);
        Assert.True(Store().Get(record.Id)!.Favorite);
    }

    [Fact]
    public void Delete_removes_only_the_named_record()
    {
        var a = Record("A");
        var b = Record("B");
        Store().Save(a);
        Store().Save(b);

        Assert.True(Store().Delete(a.Id));
        Assert.False(Store().Delete(a.Id));          // already gone
        Assert.Null(Store().Get(a.Id));
        Assert.NotNull(Store().Get(b.Id));
    }

    [Fact]
    public void List_can_exclude_archived_records()
    {
        Store().Save(Record("Live"));
        Store().Save(Record("Old", archived: true));

        Assert.Equal(2, Store().List().Count);
        Assert.Single(Store().List(includeArchived: false));
    }

    [Fact]
    public void List_puts_favorites_first_then_sorts_by_alias()
    {
        Store().Save(Record("zeta"));
        Store().Save(Record("alpha"));
        Store().Save(Record("starred", favorite: true));

        var aliases = Store().List().Select(r => r.Alias).ToList();

        Assert.Equal("starred", aliases[0]);
        Assert.Equal(["starred", "alpha", "zeta"], aliases);
    }

    // ---------------------------------------------------------- duplicates

    [Fact]
    public void Rejects_a_duplicate_alias_from_a_different_record()
    {
        Store().Save(Record("Shared"));

        var clash = Record("Shared");
        var ex = Assert.Throws<DuplicateAliasException>(() => Store().Save(clash));
        Assert.Contains("already in use", ex.Message, StringComparison.Ordinal);
        Assert.Equal(1, Store().Count());
    }

    [Fact]
    public void Duplicate_detection_ignores_case_and_unicode_form()
    {
        Store().Save(Record("Café"));

        // Same text, decomposed form plus different case.
        var decomposed = Record("CAFE\u0301");
        Assert.Throws<DuplicateAliasException>(() => Store().Save(decomposed));
    }

    [Fact]
    public void Rejects_duplicate_aliases_inside_one_batch()
    {
        var ex = Assert.Throws<InvalidDataException>(() =>
            Store().SaveMany([Record("Same"), Record("same")]));

        Assert.Contains("Duplicate alias", ex.Message, StringComparison.Ordinal);
        Assert.Equal(0, Store().Count());   // all-or-nothing
    }

    [Fact]
    public void A_failed_batch_writes_nothing()
    {
        Store().Save(Record("Existing"));

        Assert.Throws<DuplicateAliasException>(() =>
            Store().SaveMany([Record("New One"), Record("Existing")]));

        // The valid record in the batch must not have been written.
        Assert.Equal(1, Store().Count());
        Assert.DoesNotContain("New One", Store().List().Select(r => r.Alias));
    }

    // ---------------------------------------------------------- validation

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Rejects_an_empty_alias(string alias)
    {
        Assert.Throws<InvalidDataException>(() => Store().Save(Record(alias)));
    }

    [Fact]
    public void Rejects_control_and_bidi_override_characters_in_an_alias()
    {
        // A right-to-left override can make one alias render as another, which
        // matters in a list the user picks an account from.
        Assert.Throws<InvalidDataException>(() => Store().Save(Record("evil\u202etxt")));
        Assert.Throws<InvalidDataException>(() => Store().Save(Record("tab\there")));
    }

    [Fact]
    public void Rejects_an_over_long_alias_and_notes()
    {
        Assert.Throws<InvalidDataException>(() => Store().Save(Record(new string('a', 101))));
        Assert.Throws<InvalidDataException>(() =>
            Store().Save(Record("ok") with { Notes = new string('n', 4001) }));
    }

    [Fact]
    public void Rejects_a_malformed_color()
    {
        Assert.Throws<InvalidDataException>(() => Store().Save(Record("x") with { Color = "blue" }));
        Assert.Throws<InvalidDataException>(() => Store().Save(Record("y") with { Color = "#GGGGGG" }));
    }

    [Fact]
    public void Accepts_both_short_and_long_hex_colors()
    {
        Store().Save(Record("short") with { Color = "#abc" });
        Store().Save(Record("long") with { Color = "#AABBCC" });

        Assert.Equal(2, Store().Count());
    }

    [Fact]
    public void Trims_surrounding_whitespace_on_alias_and_group()
    {
        var record = Record("  Spaced  ", group: "  Grouped  ");
        Store().Save(record);

        var loaded = Store().Get(record.Id)!;
        Assert.Equal("Spaced", loaded.Alias);
        Assert.Equal("Grouped", loaded.Group);
    }

    [Fact]
    public void Rejects_a_network_path_for_the_database()
    {
        Assert.Throws<InvalidDataException>(() => new AccountStore(@"\\server\share\accounts.db"));
    }

    // ------------------------------------------------------------- history

    [Fact]
    public void Records_switch_history_including_unverified_outcomes()
    {
        var record = Record("Main");
        Store().Save(record);

        Store().RecordSwitch(record.Id, SwitchOutcome.Completed, verified: true);
        Store().RecordSwitch(record.Id, SwitchOutcome.SwitchedNotSignedIn, verified: false);

        var history = Store().History();

        Assert.Equal(2, history.Count);
        Assert.Equal(nameof(SwitchOutcome.SwitchedNotSignedIn), history[0].Outcome);
        Assert.False(history[0].Verified);
        Assert.True(history[1].Verified);
    }

    [Fact]
    public void Deleting_an_account_keeps_its_history_but_detaches_it()
    {
        var record = Record("Main");
        Store().Save(record);
        Store().RecordSwitch(record.Id, SwitchOutcome.Completed, verified: true);

        Store().Delete(record.Id);

        Assert.Single(Store().History());
    }

    [Fact]
    public void Health_check_reports_ok_with_a_record_count()
    {
        Store().Save(Record("Main"));

        Assert.StartsWith("ok", Store().CheckHealth(), StringComparison.Ordinal);
        Assert.Contains("1 records", Store().CheckHealth(), StringComparison.Ordinal);
    }

    [Fact]
    public void Survives_being_closed_and_reopened()
    {
        var path = Path.Combine(_dir, "persist.db");
        Directory.CreateDirectory(_dir);
        var record = Record("Persisted");

        using (var first = new AccountStore(path)) first.Save(record);
        using var second = new AccountStore(path);

        Assert.Equal("Persisted", second.Get(record.Id)!.Alias);
    }

    // ------------------------------------------------------------- capacity

    [Theory]
    [InlineData(100)]
    [InlineData(1_000)]
    [InlineData(10_000)]
    public void Handles_the_required_record_counts(int count)
    {
        // The brief requires at least 10,000 records without significant
        // degradation. Measured, not estimated.
        var records = Enumerable.Range(0, count)
            .Select(i => Record($"account {i:D6}", accountId: (uint)(100_000 + i), group: $"group {i % 20}"))
            .ToList();

        var insert = Stopwatch.StartNew();
        var written = Store().SaveMany(records);
        insert.Stop();

        var read = Stopwatch.StartNew();
        var all = Store().List();
        read.Stop();

        var filter = Stopwatch.StartNew();
        var favorites = Store().List(includeArchived: false);
        filter.Stop();

        output.WriteLine($"{count,6} records: insert {insert.ElapsedMilliseconds,6} ms   "
                         + $"list {read.ElapsedMilliseconds,5} ms   "
                         + $"list-no-archived {filter.ElapsedMilliseconds,5} ms");

        Assert.Equal(count, written);
        Assert.Equal(count, all.Count);
        Assert.Equal(count, favorites.Count);
        Assert.Equal(count, Store().Count());
    }

    [Fact]
    public void A_record_survives_Steam_forgetting_the_account_it_belongs_to()
    {
        // Steam drops a remembered session on its own: a token is rejected or
        // revoked and cleared, sometimes with no warning. The user's label,
        // group and favourite for that account must not go with it. They are
        // the user's data, not Steam's, and SAV must still hold them when the
        // account is signed into again.
        //
        // The store has no idea Steam exists, which is exactly the property
        // being pinned: nothing here is keyed on a live session, so there is
        // no path by which losing one can remove a row.
        var kept = Record("labelled", accountId: 500_001, group: "work", favorite: true);
        var archived = Record("put away", accountId: 500_002, archived: true);
        Store().SaveMany([kept, archived]);

        // Whatever Steam does happens entirely outside this boundary; the
        // store is reopened as a new launch would reopen it.
        _store?.Dispose();
        _store = null;

        var all = Store().List();

        Assert.True(all.Count == 2, "both records must still be there after a reopen");
        Assert.True(
            all.Any(r => r.Alias == "labelled" && r.Group == "work" && r.Favorite),
            "the label, group and favourite must survive intact");
        Assert.True(
            all.Any(r => r.Alias == "put away" && r.Archived),
            "an archived record must survive too, and still be returned by the default List");
    }

    [Fact]
    public void A_single_lookup_stays_fast_in_a_large_collection()
    {
        var records = Enumerable.Range(0, 10_000)
            .Select(i => Record($"acct {i:D6}", accountId: (uint)(200_000 + i)))
            .ToList();
        Store().SaveMany(records);

        var target = records[7777].Id;
        var sw = Stopwatch.StartNew();
        var found = Store().Get(target);
        sw.Stop();

        output.WriteLine($"indexed lookup in 10,000 records: {sw.Elapsed.TotalMilliseconds:F2} ms");
        Assert.NotNull(found);
        Assert.True(sw.ElapsedMilliseconds < 200, $"lookup took {sw.ElapsedMilliseconds} ms");
    }

    [Fact]
    public void Reading_the_whole_list_stays_fast_enough_for_the_window_to_refresh()
    {
        // A_single_lookup_stays_fast_in_a_large_collection covers Get, which
        // the UI almost never calls. List is the one the window actually
        // depends on: ShellViewModel.Refresh calls it through SafeRecords on
        // every start, after every switch and after the add-account wizard
        // closes, and rebuilds the account list from the result. An indexed
        // lookup staying fast says nothing about reading every row.
        var records = Enumerable.Range(0, 10_000)
            .Select(i => Record($"acct {i:D6}", accountId: (uint)(400_000 + i)))
            .ToList();
        Store().SaveMany(records);

        var sw = Stopwatch.StartNew();
        var all = Store().List();
        sw.Stop();

        output.WriteLine($"full list of 10,000 records: {sw.Elapsed.TotalMilliseconds:F2} ms");
        Assert.Equal(10_000, all.Count);

        // Generous on purpose. This is a floor against a reading of the list
        // that degrades into per-row queries, not a performance target: a
        // machine under load must not turn the gate red.
        Assert.True(
            sw.ElapsedMilliseconds < 2000,
            $"reading 10,000 records took {sw.ElapsedMilliseconds} ms, which would stall the window");
    }

    [Fact]
    public void The_embedded_sqlite_engine_has_the_published_security_fixes()
    {
        // GHSA-2m69-gcr7-jv3q / CVE-2025-6965 (high, numeric truncation leading
        // to memory corruption) affects SQLitePCLRaw.lib.e_sqlite3 <= 2.1.11.
        // The advisory lists NO patched package version; the actual fix is the
        // SQLite ENGINE at 3.50.2 or later. A package version number is
        // therefore not evidence, so this asserts the engine the code really
        // loads. Microsoft.Data.Sqlite 9.0.0 pulled a vulnerable 2.1.10 and the
        // build refused it, which is how this was caught.
        //
        // Raised to 3.54.0 for 1.0.4: that release fixed ten more CVEs, and
        // no NuGet advisory names a package for any of them, so the package
        // audit stayed green over the affected 3.53.4.
        var version = Store().SqliteEngineVersion();
        output.WriteLine($"embedded SQLite engine: {version}");

        var parts = version.Split('.').Select(int.Parse).ToArray();
        var actual = (parts[0], parts[1], parts.Length > 2 ? parts[2] : 0);
        Assert.True(actual.CompareTo((3, 54, 0)) >= 0,
            $"SQLite {version} is older than 3.54.0 and lacks published security fixes.");
    }

    [Fact]
    public void Store_has_no_column_that_could_hold_a_credential()
    {
        // Structural assertion of the security contract: if someone adds a
        // password or token column, this fails.
        Store().Save(Record("Main"));

        var record = Store().List()[0];
        var properties = record.GetType().GetProperties().Select(p => p.Name.ToLowerInvariant()).ToList();

        foreach (var forbidden in new[] { "password", "token", "secret", "cookie", "credential", "guard", "totp" })
            Assert.DoesNotContain(properties, p => p.Contains(forbidden, StringComparison.Ordinal));
    }

    // ------------------------------------------------- notes the user types

    [Fact]
    public void A_note_written_over_several_lines_is_saved_and_read_back_whole()
    {
        // The notes box accepts Enter, so this is the ordinary case and not
        // an edge one. Validated() rejects control characters and '\n' is a
        // control character, so every multi-line note a user wrote came back
        // refused -- "Notes contains a control or text-direction character"
        // for text they had simply typed.
        var note = "first line\r\nsecond line\tindented\nthird";

        Store().Save(new AccountRecord
        {
            Id = Guid.NewGuid(),
            Alias = "multi-line note",
            AccountName = "login500051",
            Notes = note,
        });

        // Reopened as a new launch would reopen it, so this covers the
        // storage round trip and not just the validator.
        _store?.Dispose();
        _store = null;

        var loaded = Assert.Single(Store().List());
        Assert.Equal(note, loaded.Notes);
    }

    [Fact]
    public void A_note_containing_a_text_direction_override_is_still_refused()
    {
        // Allowing line breaks must not have opened the door to characters
        // that reorder the surrounding interface. SAV renders right-to-left
        // in Arabic, so this matters more here than it would elsewhere.
        Assert.Throws<InvalidDataException>(() => Store().Save(new AccountRecord
        {
            Id = Guid.NewGuid(),
            Alias = "override attempt",
            AccountName = "login500052",
            Notes = "harmless\u202Ereversed",
        }));
    }

    [Fact]
    public void A_note_containing_a_null_character_is_still_refused()
    {
        // The exception is for line breaks and tabs, not for control
        // characters in general.
        Assert.Throws<InvalidDataException>(() => Store().Save(new AccountRecord
        {
            Id = Guid.NewGuid(),
            Alias = "null attempt",
            AccountName = "login500055",
            Notes = "before\0after",
        }));
    }

    [Fact]
    public void A_line_break_is_still_refused_in_an_alias_and_in_a_group()
    {
        // Both render on one line in a card, and the alias feeds a unique
        // index. The notes exception is for notes alone.
        Assert.Throws<InvalidDataException>(() => Store().Save(new AccountRecord
        {
            Id = Guid.NewGuid(),
            Alias = "two\nlines",
            AccountName = "login500053",
        }));

        Assert.Throws<InvalidDataException>(() => Store().Save(new AccountRecord
        {
            Id = Guid.NewGuid(),
            Alias = "fine",
            AccountName = "login500054",
            Group = "two\nlines",
        }));
    }

    [Fact]
    public void The_duplicate_alias_refusal_never_quotes_the_alias()
    {
        // The privacy property, not a formatting preference. errors.log and
        // the crash note withhold the message of InvalidDataException because
        // SAV's validation messages quote the user's own labels. This type
        // cannot inherit that -- InvalidDataException is sealed -- so instead
        // its message names no value at all, and the colliding alias travels
        // on a property that nothing logs.
        Store().Save(Record("My Private Label"));

        var ex = Assert.Throws<DuplicateAliasException>(() => Store().Save(Record("My Private Label")));

        Assert.DoesNotContain("My Private Label", ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("My Private Label", ex.ToString(), StringComparison.Ordinal);
        Assert.Equal("My Private Label", ex.Alias);   // still available to the dialog
    }
}
