using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;
using SAV.Core;
using SAV.Infrastructure;
using Xunit;

namespace SAV.UnitTests;

/// <summary>
/// 1.0.1: records that name no Steam account.
///
/// <para>The incident behind this file: the user saw two accounts labelled
/// "Previously Remembered" and concluded Steam had evicted their sessions
/// when more accounts were added. Steam had lost nothing -- all nine
/// remembered accounts were present with their session keys. The two rows
/// were labels imported from the 0.3-0.5 preview's <c>catalog.json</c>, which
/// never stored an account name or SteamID, so they had never been linked to
/// any Steam account at all. These tests pin the separate status, the
/// link/merge/delete operations the user asked for, and the guards around
/// them.</para>
/// </summary>
public sealed class UnlinkedRecordTests : IDisposable
{
    private readonly string _dir = Path.Combine(
        Path.GetTempPath(), "sav-unlinked-" + Guid.NewGuid().ToString("N"));

    private readonly List<AccountStore> _open = [];

    private string PathOf(string name = "accounts.db") => Path.Combine(_dir, name);

    private AccountStore Open(IDataProtector? protector = null, string name = "accounts.db")
    {
        Directory.CreateDirectory(_dir);
        var store = new AccountStore(PathOf(name), protector);
        _open.Add(store);
        return store;
    }

    public void Dispose()
    {
        foreach (var s in _open) s.Dispose();
        SqliteConnection.ClearAllPools();
        try { if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    /// <summary>The shape the catalog.json import produced: an alias, a group, two flags, no identity.</summary>
    private static AccountRecord Unlinked(
        string alias, string? group = null, string? notes = null, string? color = null,
        bool favorite = false, bool archived = false) => new()
    {
        Id = Guid.NewGuid(),
        Alias = alias,
        Group = group,
        Notes = notes,
        Color = color,
        Favorite = favorite,
        Archived = archived,
        Identity = null,
        AccountName = null,
    };

    private static AccountRecord Linked(
        uint accountId, string login, string alias, string? group = null, string? notes = null,
        string? color = null, bool favorite = false, bool archived = false) => new()
    {
        Id = Guid.NewGuid(),
        Alias = alias,
        Identity = SteamIdentity.FromAccountId(accountId),
        AccountName = login,
        Group = group,
        Notes = notes,
        Color = color,
        Favorite = favorite,
        Archived = archived,
    };

    private static SteamAccountInfo Session(uint accountId, string login, string? persona = null) => new()
    {
        Identity = SteamIdentity.FromAccountId(accountId),
        AccountName = login,
        PersonaName = persona ?? "Persona " + accountId,
        RememberPassword = true,
    };

    private static AccountDisplayStatus StatusOf(bool hasSession, AccountRecord? record, bool archived = false) =>
        AccountStatusRule.Decide(
            isSwitching: false, isActive: false, isArchived: archived,
            hasSteamSession: hasSession, hasRecord: record is not null,
            wantsOfflineMode: false, rememberPassword: true,
            recordIsLinked: record?.IsLinked ?? false);

    // ------------------------------------------------------- classification

    [Fact]
    public void A_record_with_no_identity_is_Unlinked_not_Previously_Remembered()
    {
        Assert.Equal(AccountDisplayStatus.Unlinked, StatusOf(hasSession: false, Unlinked("Old label")));
    }

    [Fact]
    public void A_record_that_names_an_account_Steam_dropped_is_still_Previously_Remembered()
    {
        // The other half: a real eviction must keep its own wording, or the
        // fix would hide exactly the event the user was worried about.
        Assert.Equal(AccountDisplayStatus.PreviouslyRemembered,
            StatusOf(hasSession: false, Linked(1111, "acct-1111", "Main")));
    }

    [Theory]
    [InlineData(true, false)]   // AccountID only
    [InlineData(false, true)]   // login name only, as a record saved before it was matched
    public void Either_half_of_an_identity_counts_as_linked(bool hasId, bool hasName)
    {
        var r = Unlinked("x") with
        {
            Identity = hasId ? SteamIdentity.FromAccountId(2222) : null,
            AccountName = hasName ? "acct-2222" : null,
        };

        Assert.True(r.IsLinked);
        Assert.Equal(AccountDisplayStatus.PreviouslyRemembered, StatusOf(false, r));
    }

    [Fact]
    public void A_zero_AccountID_or_a_blank_name_is_not_an_identity()
    {
        // SteamIdentity defines AccountID 0 as "no account".
        var r = Unlinked("x") with { Identity = default(SteamIdentity), AccountName = "" };
        Assert.False(r.IsLinked);
        Assert.Equal(AccountDisplayStatus.Unlinked, StatusOf(false, r));
    }

    [Fact]
    public void Unlinked_is_never_reported_for_an_account_Steam_lists()
    {
        bool[] bools = [false, true];
        var seen = 0;
        foreach (var switching in bools)
        foreach (var active in bools)
        foreach (var archived in bools)
        foreach (var hasRecord in bools)
        foreach (var offline in bools)
        foreach (var remember in bools)
        foreach (var linked in bools)
        {
            var status = AccountStatusRule.Decide(
                switching, active, archived, hasSteamSession: true, hasRecord,
                offline, remember, linked);
            Assert.NotEqual(AccountDisplayStatus.Unlinked, status);
            Assert.NotEqual(AccountDisplayStatus.PreviouslyRemembered, status);
            seen++;
        }
        Assert.Equal(128, seen);
    }

    [Fact]
    public void An_archived_unlinked_record_shows_Archived_and_is_reached_by_the_Unlinked_filter()
    {
        var r = Unlinked("Filed", archived: true);

        Assert.Equal(AccountDisplayStatus.Archived, StatusOf(false, r, archived: true));

        var unfiled = StatusOf(false, r, archived: false);
        Assert.Equal(AccountDisplayStatus.Unlinked, unfiled);
        Assert.True(AccountStatusRule.Matches(
            "Filed", "", null, null, unfiled, AccountDisplayStatus.Unlinked,
            isArchived: true, showArchived: true, search: null));
        Assert.False(AccountStatusRule.Matches(
            "Filed", "", null, null, unfiled, AccountDisplayStatus.PreviouslyRemembered,
            isArchived: true, showArchived: true, search: null));
    }

    // ---------------------------------------------------------- suggestions

    [Fact]
    public void Suggestions_rank_exact_names_above_overlaps_and_skip_unrelated_accounts()
    {
        var steam = new[]
        {
            Session(1111, "zzzmainzzz", persona: "Someone"),      // overlap with login
            Session(2222, "unrelated", persona: "Main"),          // exact persona
            Session(3333, "main", persona: "Other"),              // exact login
            Session(4444, "nothinglikeit", persona: "Nope"),
        };

        var found = LegacyRecordLink.Suggest(Unlinked("Main"), steam);

        Assert.Equal(
            [3333u, 2222u, 1111u],
            found.Select(f => f.Steam.Identity.AccountId).ToArray());
        Assert.Equal(LegacyRecordLink.MatchReason.AliasIsAccountName, found[0].Reason);
        Assert.Equal(LegacyRecordLink.MatchReason.AliasIsPersonaName, found[1].Reason);
        Assert.Equal(LegacyRecordLink.MatchReason.AliasOverlapsAccountName, found[2].Reason);
    }

    [Fact]
    public void A_two_letter_alias_suggests_nothing_by_containment()
    {
        var found = LegacyRecordLink.Suggest(Unlinked("ab"), [Session(1111, "xxabxx")]);
        Assert.Empty(found);
    }

    [Fact]
    public void Suggesting_writes_nothing()
    {
        // "Never automatically merge based only on similar names": the
        // strongest possible suggestion must still leave the store alone.
        var store = Open();
        var label = Unlinked("acct-1111");
        store.Save(label);
        store.Save(Linked(1111, "acct-1111", "Main"));

        var found = LegacyRecordLink.Suggest(label, [Session(1111, "acct-1111")]);

        Assert.Single(found);
        var after = store.List();
        Assert.Equal(2, after.Count);
        Assert.False(after.Single(r => r.Id == label.Id).IsLinked);
    }

    // ----------------------------------------------------------------- link

    [Fact]
    public void Linking_keeps_every_field_and_adds_only_the_identity()
    {
        var label = Unlinked("Label", group: "G", notes: "n1\nn2", color: "#2F8FF0", favorite: true, archived: true)
            with { LastVerifiedLogin = DateTimeOffset.UnixEpoch.AddDays(3) };

        var linked = LegacyRecordLink.Link(label, Session(1111, "acct-1111"));

        Assert.Equal(label with { Identity = SteamIdentity.FromAccountId(1111), AccountName = "acct-1111" }, linked);
        Assert.True(linked.IsLinked);
    }

    [Fact]
    public void Link_refuses_a_record_that_already_names_an_account()
    {
        Assert.Throws<InvalidOperationException>(() =>
            LegacyRecordLink.Link(Linked(1111, "acct-1111", "A"), Session(2222, "acct-2222")));
    }

    [Fact]
    public void The_store_links_an_unlinked_record_and_it_survives_a_reopen()
    {
        var store = Open();
        var label = Unlinked("Label", group: "G", notes: "kept");
        store.Save(label);

        store.LinkRecord(LegacyRecordLink.Link(label, Session(1111, "acct-1111")));
        store.Dispose();
        SqliteConnection.ClearAllPools();

        var back = Open().Get(label.Id)!;
        Assert.Equal(1111u, back.Identity?.AccountId);
        Assert.Equal("acct-1111", back.AccountName);
        Assert.Equal(("Label", "G", "kept"), (back.Alias, back.Group, back.Notes));
    }

    [Theory]
    [InlineData(false)]  // the other record holds the AccountID
    [InlineData(true)]   // the other record holds only the login name, in another case
    public void Linking_to_an_account_that_already_has_a_record_is_refused(bool byNameOnly)
    {
        // Two records for one account is how a record ends up shown as
        // Previously Remembered beside the live one -- the misreading this
        // release removes, recreated by the fix. It must be a merge.
        var store = Open();
        var label = Unlinked("Label");
        var existing = byNameOnly
            ? Unlinked("Main") with { AccountName = "ACCT-1111" }
            : Linked(1111, "other-login", "Main");
        store.Save(label);
        store.Save(existing);

        var ex = Assert.Throws<RecordLinkRefusedException>(() =>
            store.LinkRecord(LegacyRecordLink.Link(label, Session(1111, "acct-1111"))));

        Assert.Equal(RecordLinkRefusal.AccountAlreadyHasRecord, ex.Reason);
        Assert.False(store.Get(label.Id)!.IsLinked);
    }

    [Fact]
    public void Linking_a_record_that_was_linked_meanwhile_is_refused()
    {
        var store = Open();
        var label = Unlinked("Label");
        store.Save(label);
        store.LinkRecord(LegacyRecordLink.Link(label, Session(1111, "acct-1111")));

        // A second dialog, opened before the first one confirmed.
        var stale = LegacyRecordLink.Link(label, Session(2222, "acct-2222"));
        var ex = Assert.Throws<RecordLinkRefusedException>(() => store.LinkRecord(stale));

        Assert.Equal(RecordLinkRefusal.AlreadyLinked, ex.Reason);
        Assert.Equal(1111u, store.Get(label.Id)!.Identity?.AccountId);
    }

    [Fact]
    public void Linking_a_record_that_was_deleted_meanwhile_is_refused_and_does_not_recreate_it()
    {
        var store = Open();
        var label = Unlinked("Label");
        store.Save(label);
        var planned = LegacyRecordLink.Link(label, Session(1111, "acct-1111"));
        Assert.True(store.DeleteUnlinked(label.Id));

        var ex = Assert.Throws<RecordLinkRefusedException>(() => store.LinkRecord(planned));

        Assert.Equal(RecordLinkRefusal.NotFound, ex.Reason);
        Assert.Equal(0, store.Count());
    }

    // ----------------------------------------------------------- merge plan

    [Fact]
    public void A_value_on_one_side_only_is_kept_and_is_not_a_conflict()
    {
        var linked = Linked(1111, "acct-1111", "Main", group: null, notes: "linked notes", color: null);
        var label = Unlinked("main", group: "Old group", notes: null, color: "#C44D9B");

        var plan = RecordMergePlan.Build(linked, label);
        var merged = plan.Apply(new Dictionary<MergeField, MergeChoice>());

        // "main" and "Main" share an alias key, so the alias is not a conflict either.
        Assert.Empty(plan.Conflicts);
        Assert.Equal("Main", merged.Alias);
        Assert.Equal("Old group", merged.Group);
        Assert.Equal("linked notes", merged.Notes);
        Assert.Equal("#C44D9B", merged.Color);
    }

    [Fact]
    public void Every_field_the_records_disagree_on_is_a_conflict_with_no_default()
    {
        var linked = Linked(1111, "acct-1111", "Main", "G1", "N1", "#2F8FF0", favorite: false, archived: false);
        var label = Unlinked("Label", "G2", "N2", "#C44D9B", favorite: true, archived: true);

        var plan = RecordMergePlan.Build(linked, label);

        Assert.Equal(
            [MergeField.Alias, MergeField.Group, MergeField.Notes, MergeField.Color, MergeField.Favorite, MergeField.Archived],
            plan.Conflicts.ToArray());

        var ex = Assert.Throws<MergeChoiceMissingException>(() =>
            plan.Apply(new Dictionary<MergeField, MergeChoice> { [MergeField.Alias] = MergeChoice.Linked }));
        Assert.Equal(plan.Conflicts.Skip(1).ToArray(), ex.Missing.ToArray());
    }

    [Fact]
    public void Each_choice_takes_the_side_the_user_picked()
    {
        var linked = Linked(1111, "acct-1111", "Main", "G1", "N1", "#2F8FF0", favorite: false, archived: false);
        var label = Unlinked("Label", "G2", "N2", "#C44D9B", favorite: true, archived: true);
        var plan = RecordMergePlan.Build(linked, label);

        var takeLabel = plan.Apply(plan.Conflicts.ToDictionary(f => f, _ => MergeChoice.Unlinked));
        Assert.Equal(("Label", "G2", "N2", "#C44D9B", true, true),
            (takeLabel.Alias, takeLabel.Group, takeLabel.Notes, takeLabel.Color, takeLabel.Favorite, takeLabel.Archived));

        var takeLinked = plan.Apply(plan.Conflicts.ToDictionary(f => f, _ => MergeChoice.Linked));
        Assert.Equal(("Main", "G1", "N1", "#2F8FF0", false, false),
            (takeLinked.Alias, takeLinked.Group, takeLinked.Notes, takeLinked.Color, takeLinked.Favorite, takeLinked.Archived));

        // Whatever is chosen, the survivor stays the linked record.
        Assert.Equal(linked.Id, takeLabel.Id);
        Assert.Equal(linked.Identity, takeLabel.Identity);
        Assert.Equal(linked.AccountName, takeLabel.AccountName);
    }

    [Fact]
    public void Notes_can_keep_both_and_no_other_field_can()
    {
        var plan = RecordMergePlan.Build(
            Linked(1111, "acct-1111", "Main", notes: "first"),
            Unlinked("Label", notes: "second"));

        var both = plan.Apply(new Dictionary<MergeField, MergeChoice>
        {
            [MergeField.Alias] = MergeChoice.Linked,
            [MergeField.Notes] = MergeChoice.Both,
        });
        Assert.Equal("first\n\nsecond", both.Notes);

        Assert.Throws<ArgumentException>(() => plan.Apply(new Dictionary<MergeField, MergeChoice>
        {
            [MergeField.Alias] = MergeChoice.Both,
            [MergeField.Notes] = MergeChoice.Linked,
        }));
    }

    [Fact]
    public void Dates_follow_the_facts_not_a_choice()
    {
        var early = DateTimeOffset.UnixEpoch.AddDays(1);
        var late = DateTimeOffset.UnixEpoch.AddDays(9);
        var linked = Linked(1111, "acct-1111", "Main") with { Created = late, LastVerifiedLogin = early };
        var label = Unlinked("main") with { Created = early, LastVerifiedLogin = late };

        var merged = RecordMergePlan.Build(linked, label).Apply(new Dictionary<MergeField, MergeChoice>());

        Assert.Equal(early, merged.Created);
        Assert.Equal(late, merged.LastVerifiedLogin);
    }

    [Fact]
    public void A_plan_is_refused_for_two_linked_records_for_one_record_and_for_unreadable_details()
    {
        var linked = Linked(1111, "acct-1111", "Main");
        Assert.Throws<InvalidOperationException>(() => RecordMergePlan.Build(linked, Linked(2222, "acct-2222", "B")));
        Assert.Throws<InvalidOperationException>(() => RecordMergePlan.Build(linked, linked with { Identity = null, AccountName = null }));
        Assert.Throws<InvalidOperationException>(() =>
            RecordMergePlan.Build(linked, Unlinked("L") with { ProtectedFieldsUnreadable = true }));
        Assert.Throws<InvalidOperationException>(() =>
            RecordMergePlan.Build(linked with { ProtectedFieldsUnreadable = true }, Unlinked("L")));
    }

    // ---------------------------------------------------------- store merge

    [Fact]
    public void Merging_leaves_one_record_with_the_survivors_id_and_the_chosen_values()
    {
        var store = Open();
        var linked = Linked(1111, "acct-1111", "Main", group: "G1");
        var label = Unlinked("Label", group: "G2", notes: "from the label", favorite: true);
        store.Save(linked);
        store.Save(label);

        var merged = RecordMergePlan.Build(linked, label).Apply(new Dictionary<MergeField, MergeChoice>
        {
            [MergeField.Alias] = MergeChoice.Unlinked,     // keeps the label's alias: needs delete-before-update
            [MergeField.Group] = MergeChoice.Linked,
            [MergeField.Favorite] = MergeChoice.Unlinked,
        });
        store.MergeRecords(merged, label.Id);

        var all = store.List();
        var only = Assert.Single(all);
        Assert.Equal(linked.Id, only.Id);
        Assert.Equal(1111u, only.Identity?.AccountId);
        Assert.Equal(("Label", "G1", "from the label", true), (only.Alias, only.Group, only.Notes, only.Favorite));
    }

    [Fact]
    public void Switch_history_follows_the_absorbed_record_to_the_survivor()
    {
        var store = Open();
        var linked = Linked(1111, "acct-1111", "Main");
        var label = Unlinked("Label");
        store.Save(linked);
        store.Save(label);
        store.RecordSwitch(label.Id, SwitchOutcome.Completed, verified: true);
        store.RecordSwitch(linked.Id, SwitchOutcome.Completed, verified: true);

        store.MergeRecords(
            RecordMergePlan.Build(linked, label).Apply(
                new Dictionary<MergeField, MergeChoice> { [MergeField.Alias] = MergeChoice.Linked }),
            label.Id);

        var history = store.History();
        Assert.Equal(2, history.Count);
        Assert.All(history, h => Assert.Equal(linked.Id, h.AccountId));
    }

    [Fact]
    public void A_merge_whose_absorbed_record_was_linked_meanwhile_is_refused_and_changes_nothing()
    {
        var store = Open();
        var linked = Linked(1111, "acct-1111", "Main");
        var label = Unlinked("Label");
        store.Save(linked);
        store.Save(label);
        var merged = RecordMergePlan.Build(linked, label).Apply(
            new Dictionary<MergeField, MergeChoice> { [MergeField.Alias] = MergeChoice.Linked });

        // Meanwhile, a second dialog linked the label to another account.
        store.LinkRecord(LegacyRecordLink.Link(label, Session(2222, "acct-2222")));

        var ex = Assert.Throws<RecordLinkRefusedException>(() => store.MergeRecords(merged, label.Id));
        Assert.Equal(RecordLinkRefusal.AlreadyLinked, ex.Reason);
        Assert.Equal(2, store.Count());
        Assert.Equal(2222u, store.Get(label.Id)!.Identity?.AccountId);
    }

    [Fact]
    public void A_merge_cannot_move_the_survivor_to_another_account()
    {
        var store = Open();
        var linked = Linked(1111, "acct-1111", "Main");
        var label = Unlinked("Label");
        store.Save(linked);
        store.Save(label);

        var moved = linked with { Identity = SteamIdentity.FromAccountId(2222), AccountName = "acct-2222" };
        var ex = Assert.Throws<RecordLinkRefusedException>(() => store.MergeRecords(moved, label.Id));

        Assert.Equal(RecordLinkRefusal.SurvivorChanged, ex.Reason);
        Assert.Equal(2, store.Count());
    }

    [Fact]
    public void A_merge_that_fails_after_the_delete_has_landed_rolls_both_records_back()
    {
        // The failure is injected at the survivor's encryption, which runs
        // AFTER the history re-point and the delete. A test that threw before
        // any write could not tell a transaction from no transaction.
        var protector = new SwitchableProtector();
        var store = Open(protector);
        var linked = Linked(1111, "acct-1111", "Main", group: "G1", notes: "survivor notes");
        var label = Unlinked("Label", group: "G2", notes: "label notes");
        store.Save(linked);
        store.Save(label);
        store.RecordSwitch(label.Id, SwitchOutcome.Completed, verified: true);

        var merged = RecordMergePlan.Build(linked, label).Apply(new Dictionary<MergeField, MergeChoice>
        {
            [MergeField.Alias] = MergeChoice.Unlinked,
            [MergeField.Group] = MergeChoice.Unlinked,
            [MergeField.Notes] = MergeChoice.Both,
        });

        protector.Fail = true;
        Assert.ThrowsAny<CryptographicException>(() => store.MergeRecords(merged, label.Id));
        protector.Fail = false;

        Assert.Equal(1, protector.FailuresThrown);
        var all = store.List().OrderBy(r => r.Alias).ToList();
        Assert.Equal(2, all.Count);
        Assert.Equal(("Label", "G2", "label notes", false), (all[0].Alias, all[0].Group, all[0].Notes, all[0].IsLinked));
        Assert.Equal(("Main", "G1", "survivor notes", true), (all[1].Alias, all[1].Group, all[1].Notes, all[1].IsLinked));
        Assert.Equal(label.Id, store.History().Single().AccountId);
    }

    [Fact]
    public void A_merge_where_another_record_also_names_the_account_is_refused()
    {
        var store = Open();
        var linked = Linked(1111, "acct-1111", "Main");
        var duplicate = Unlinked("Dup") with { AccountName = "acct-1111" };
        var label = Unlinked("Label");
        store.Save(linked);
        store.Save(duplicate);
        store.Save(label);

        var merged = RecordMergePlan.Build(linked, label).Apply(
            new Dictionary<MergeField, MergeChoice> { [MergeField.Alias] = MergeChoice.Linked });

        var ex = Assert.Throws<RecordLinkRefusedException>(() => store.MergeRecords(merged, label.Id));
        Assert.Equal(RecordLinkRefusal.AccountAlreadyHasRecord, ex.Reason);
        Assert.Equal(3, store.Count());
    }

    // --------------------------------------------------------------- delete

    [Fact]
    public void Deleting_an_unlinked_record_removes_it_and_nothing_else()
    {
        var store = Open();
        var keep = Linked(1111, "acct-1111", "Main");
        var label = Unlinked("Label");
        store.Save(keep);
        store.Save(label);

        Assert.True(store.DeleteUnlinked(label.Id));
        Assert.False(store.DeleteUnlinked(label.Id));

        Assert.Equal(keep.Id, Assert.Single(store.List()).Id);
    }

    [Fact]
    public void Delete_refuses_a_record_that_names_an_account()
    {
        // The confirmation the user answered described an unlinked label. If
        // the record was linked in between, "yes" was not a decision about
        // this account's record.
        var store = Open();
        var account = Linked(1111, "acct-1111", "Main");
        store.Save(account);

        var ex = Assert.Throws<RecordLinkRefusedException>(() => store.DeleteUnlinked(account.Id));

        Assert.Equal(RecordLinkRefusal.AlreadyLinked, ex.Reason);
        Assert.Equal(1, store.Count());
    }

    [Fact]
    public void Link_merge_and_delete_all_refuse_a_record_whose_details_will_not_decrypt()
    {
        // Written by one Windows user, opened by another. Linking would write
        // the placeholder alias over the real one; deleting would destroy what
        // the user was never actually shown.
        var label = Unlinked("Their label", group: "Their group");
        var account = Linked(1111, "acct-1111", "Main");
        using (var first = new AccountStore(PathOf(), new UserScopedProtector(1)))
        {
            first.Save(label);
            first.Save(account);
        }
        SqliteConnection.ClearAllPools();

        var second = Open(new UserScopedProtector(2));
        var seen = second.Get(label.Id)!;
        Assert.True(seen.ProtectedFieldsUnreadable);

        Assert.ThrowsAny<Exception>(() => second.LinkRecord(LegacyRecordLink.Link(seen, Session(2222, "acct-2222"))));
        Assert.Throws<ProtectedDataUnreadableException>(() => second.DeleteUnlinked(label.Id));
        Assert.Equal(2, second.Count());

        second.Dispose();
        SqliteConnection.ClearAllPools();
        var back = Open(new UserScopedProtector(1));
        var original = back.Get(label.Id)!;
        Assert.Equal(("Their label", "Their group", false), (original.Alias, original.Group, original.IsLinked));
    }

    public enum Damaged { LinkTarget, MergeSurvivor, MergeAbsorbed, DeleteTarget }

    [Theory]
    [InlineData(Damaged.LinkTarget)]
    [InlineData(Damaged.MergeSurvivor)]
    [InlineData(Damaged.MergeAbsorbed)]
    [InlineData(Damaged.DeleteTarget)]
    public void One_damaged_row_is_refused_by_each_operation_while_the_key_itself_works(Damaged which)
    {
        // The cross-user test above is stopped earlier, by the whole-database
        // key failing. This is the other route to an unreadable row: the key
        // opens, one row's ciphertext does not. The plan was made while the
        // row still read, so only the store's own re-read can catch it.
        var store = Open(new SwitchableProtector());
        var linked = Linked(1111, "acct-1111", "Main");
        var label = Unlinked("Label", group: "G2");
        store.Save(linked);
        store.Save(label);

        var victim = which == Damaged.MergeSurvivor ? linked.Id : label.Id;
        using (var conn = new SqliteConnection($"Data Source={PathOf()};Pooling=False"))
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE accounts SET group_name = 'dpapi1:!!!' WHERE id = $id";
            cmd.Parameters.AddWithValue("$id", victim.ToString("D"));
            Assert.Equal(1, cmd.ExecuteNonQuery());
        }
        Assert.True(store.Get(victim)!.ProtectedFieldsUnreadable);

        Action act = which switch
        {
            Damaged.LinkTarget => () => store.LinkRecord(LegacyRecordLink.Link(label, Session(2222, "acct-2222"))),
            Damaged.DeleteTarget => () => store.DeleteUnlinked(label.Id),
            _ => () => store.MergeRecords(
                RecordMergePlan.Build(linked, label).Apply(
                    new Dictionary<MergeField, MergeChoice> { [MergeField.Alias] = MergeChoice.Linked }),
                label.Id),
        };

        Assert.Throws<ProtectedDataUnreadableException>(act);
        Assert.Equal(2, store.Count());
        Assert.False(store.Get(label.Id)!.IsLinked);
    }

    // ---------------------------------------------- encryption and recovery

    [Fact]
    public void A_merge_writes_no_plaintext_to_the_database_or_its_write_ahead_log()
    {
        // Real DPAPI, and a second connection held open across the merge so
        // the -wal is not checkpointed away before it is read: the incident
        // this guards against was 103 KB of plaintext sitting in an
        // uncheckpointed log.
        var store = Open(new DpapiProtector());
        var linked = Linked(1111, "acct-1111", "MergeAliasA7", group: "MergeGroupB8", notes: "MergeNotesC9");
        var label = Unlinked("MergeAliasD1", group: "MergeGroupE2", notes: "MergeNotesF3");
        store.Save(linked);
        store.Save(label);

        using var holder = new SqliteConnection($"Data Source={PathOf()};Pooling=False");
        holder.Open();
        using (var tx = holder.CreateCommand())
        {
            tx.CommandText = "SELECT COUNT(*) FROM accounts";
            tx.ExecuteScalar();
        }

        store.MergeRecords(RecordMergePlan.Build(linked, label).Apply(new Dictionary<MergeField, MergeChoice>
        {
            [MergeField.Alias] = MergeChoice.Unlinked,
            [MergeField.Group] = MergeChoice.Linked,
            [MergeField.Notes] = MergeChoice.Both,
        }), label.Id);

        var wal = PathOf() + "-wal";
        Assert.True(File.Exists(wal), "the fixture needs a live write-ahead log to be meaningful");

        foreach (var file in new[] { PathOf(), wal })
        {
            var bytes = ReadShared(file);
            foreach (var secret in new[] { "MergeAliasA7", "MergeGroupB8", "MergeNotesC9", "MergeAliasD1", "MergeGroupE2", "MergeNotesF3" })
            {
                Assert.False(Contains(bytes, Encoding.UTF8.GetBytes(secret)), $"{secret} in clear in {Path.GetFileName(file)}");
                Assert.False(Contains(bytes, Encoding.Unicode.GetBytes(secret)), $"{secret} (UTF-16) in clear in {Path.GetFileName(file)}");
            }
        }

        var merged = Assert.Single(store.List());
        Assert.Equal(("MergeAliasD1", "MergeGroupB8", "MergeNotesC9\n\nMergeNotesF3"), (merged.Alias, merged.Group, merged.Notes));
        Assert.False(merged.ProtectedFieldsUnreadable);
    }

    [Fact]
    public void A_backup_taken_before_a_merge_restores_both_records_with_their_details()
    {
        var store = Open(new DpapiProtector());
        var linked = Linked(1111, "acct-1111", "Main", group: "G1", notes: "N1");
        var label = Unlinked("Label", group: "G2", notes: "N2", color: "#C44D9B", archived: true);
        store.Save(linked);
        store.Save(label);

        var backup = PathOf("before-merge.db");
        store.BackupTo(backup);

        store.MergeRecords(RecordMergePlan.Build(linked, label).Apply(new Dictionary<MergeField, MergeChoice>
        {
            [MergeField.Alias] = MergeChoice.Linked,
            [MergeField.Group] = MergeChoice.Linked,
            [MergeField.Notes] = MergeChoice.Linked,
            [MergeField.Archived] = MergeChoice.Linked,
        }), label.Id);
        Assert.Equal(1, store.Count());

        var restored = Open(new DpapiProtector(), "before-merge.db");
        var back = restored.List().OrderBy(r => r.Alias).ToList();
        Assert.Equal(2, back.Count);
        Assert.Equal(("Label", "G2", "N2", "#C44D9B", true, false),
            (back[0].Alias, back[0].Group, back[0].Notes, back[0].Color, back[0].Archived, back[0].IsLinked));
        Assert.Equal(("Main", "G1", "N1"), (back[1].Alias, back[1].Group, back[1].Notes));
        Assert.All(back, r => Assert.False(r.ProtectedFieldsUnreadable));
    }

    // -------------------------------------------------------------- helpers

    private static byte[] ReadShared(string path)
    {
        using var s = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var m = new MemoryStream();
        s.CopyTo(m);
        return m.ToArray();
    }

    private static bool Contains(byte[] haystack, byte[] needle) =>
        haystack.AsSpan().IndexOf(needle) >= 0;

    /// <summary>A protector whose next Protect can be made to fail on demand.</summary>
    private sealed class SwitchableProtector : IDataProtector
    {
        public bool Fail { get; set; }
        public int FailuresThrown { get; private set; }

        public byte[] Protect(byte[] plaintext)
        {
            if (Fail)
            {
                FailuresThrown++;
                throw new CryptographicException("stopped after the delete");
            }
            var copy = new byte[plaintext.Length];
            for (var i = 0; i < plaintext.Length; i++) copy[i] = (byte)(plaintext[i] ^ 0x5A);
            return copy;
        }

        public byte[] Unprotect(byte[] ciphertext)
        {
            var copy = new byte[ciphertext.Length];
            for (var i = 0; i < ciphertext.Length; i++) copy[i] = (byte)(ciphertext[i] ^ 0x5A);
            return copy;
        }
    }

    /// <summary>
    /// DPAPI CurrentUser in miniature: blobs are stamped with the user who
    /// protected them and refuse to open for anyone else, while protecting
    /// still works for every user.
    /// </summary>
    private sealed class UserScopedProtector(byte who) : IDataProtector
    {
        public byte[] Protect(byte[] plaintext)
        {
            var copy = new byte[plaintext.Length + 1];
            copy[0] = who;
            for (var i = 0; i < plaintext.Length; i++) copy[i + 1] = (byte)(plaintext[i] ^ 0x5A);
            return copy;
        }

        public byte[] Unprotect(byte[] ciphertext)
        {
            if (ciphertext.Length == 0 || ciphertext[0] != who)
                throw new CryptographicException("protected by a different user");
            var copy = new byte[ciphertext.Length - 1];
            for (var i = 0; i < copy.Length; i++) copy[i] = (byte)(ciphertext[i + 1] ^ 0x5A);
            return copy;
        }
    }
}
