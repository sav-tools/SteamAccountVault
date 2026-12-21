using SAV.Core;
using SAV.Steam;
using Xunit;

namespace SAV.UnitTests;

/// <summary>
/// H1 of the independent follow-up review: the first of the two values was
/// written, the second was not, and putting the first back failed as well.
/// SAV then said the selection "had not been changed".
///
/// <para>The real writer and the real coordinator over values held in memory.
/// Steam's own registry key is never opened.</para>
/// </summary>
public class SelectionWriterTests
{
    /// <summary>Steam's key, with faults. <c>Writes</c> counts every set and delete tried.</summary>
    private sealed class Key
    {
        public Dictionary<string, object> Values { get; } = new()
        {
            [SelectionWriter.NameValue] = "alice", [SelectionWriter.RememberValue] = 0,
        };
        public int Writes { get; private set; }
        public HashSet<int> FailingWrites { get; } = [];
        /// <summary>From this write on the key is gone: it opens as null and an open handle fails.</summary>
        public int GoneFrom { get; set; } = int.MaxValue;
        public bool Unreadable { get; set; }

        private bool Gone => Writes >= GoneFrom;
        public SelectionWriter Writer => new(() => Gone ? null : new Handle(this));

        public SteamSelection Now => new()
        {
            Captured = true,
            AutoLoginUser = Values.GetValueOrDefault(SelectionWriter.NameValue) as string,
            RememberPassword = Values.GetValueOrDefault(SelectionWriter.RememberValue) as int?,
        };

        private sealed class Handle(Key key) : ISelectionValues
        {
            private void Write(Action change)
            {
                key.Writes++;
                if (key.Gone || key.FailingWrites.Contains(key.Writes)) throw new IOException("injected");
                change();
            }
            public object? Get(string name) =>
                key.Unreadable && key.Writes > 0 ? throw new IOException("injected") : key.Values.GetValueOrDefault(name);
            public void SetString(string name, string value) => Write(() => key.Values[name] = value);
            public void SetNumber(string name, int value) => Write(() => key.Values[name] = value);
            public void Delete(string name) => Write(() => key.Values.Remove(name));
            public void Dispose() { }
        }
    }

    private static async Task<(SwitchReport Report, MockSteamAdapter Steam)> Switch(Key key)
    {
        var steam = new MockSteamAdapter { SteamStartedAt = DateTimeOffset.UtcNow };
        steam.AddAccount(MockSteamAdapter.Account(1111, "alice"));
        steam.AddAccount(MockSteamAdapter.Account(2222, "bob"));
        steam.LivePids.Add(200);
        steam.StateScript.Add(MockSteamAdapter.SignedIn(1111, 200));
        steam.SelectWith = key.Writer.Select;
        return (await new SwitchCoordinator(steam).SwitchAsync(
            new SwitchRequest { TargetAccountName = "bob", Execute = true }), steam);
    }

    private static readonly SteamSelection Before = new Key().Now;

    [Fact]
    public async Task A_half_written_selection_that_cannot_be_put_back_is_not_called_unchanged()
    {
        var key = new Key { FailingWrites = { 2, 3 } };

        var (report, steam) = await Switch(key);

        Assert.Equal("bob", key.Now.AutoLoginUser);           // the control: it WAS changed
        Assert.Equal(SelectionRollback.Failed, report.Rollback);
        Assert.Contains("could NOT be restored", report.Reason, StringComparison.Ordinal);
        Assert.Equal(SwitchOutcome.AdapterError, report.Outcome);
        Assert.Equal(0, steam.StartCount);
    }

    [Fact]
    public async Task A_key_that_vanishes_half_way_is_reported_as_not_put_back()
    {
        var (report, steam) = await Switch(new Key { GoneFrom = 2 });

        Assert.Equal(SelectionRollback.Failed, report.Rollback);
        Assert.Contains("could NOT be restored", report.Reason, StringComparison.Ordinal);
        Assert.Equal(0, steam.StartCount);
    }

    [Fact]
    public async Task A_half_written_selection_that_was_put_back_says_so()
    {
        var key = new Key { FailingWrites = { 2 } };

        var (report, steam) = await Switch(key);

        Assert.Equal(Before, key.Now);
        Assert.Equal(SelectionRollback.Restored, report.Rollback);
        Assert.Contains("was restored", report.Reason, StringComparison.Ordinal);
        Assert.Equal(0, steam.StartCount);
    }

    [Fact]
    public async Task What_the_key_holds_decides_whether_a_restore_worked()
    {
        // Write 4 failed, but it would only have rewritten a flag that never
        // changed: both values are what they were. When the key cannot be read
        // back there is no telling, and that is not called restored.
        var (same, _) = await Switch(new Key { FailingWrites = { 2, 4 } });
        Assert.Equal(SelectionRollback.Restored, same.Rollback);

        var (unknown, _) = await Switch(new Key { FailingWrites = { 2, 4 }, Unreadable = true });
        Assert.Equal(SelectionRollback.Failed, unknown.Rollback);
    }

    [Fact]
    public async Task Nothing_written_is_still_reported_as_unchanged()
    {
        // The first write fails, and so would any attempt to "restore".
        var key = new Key { FailingWrites = { 1, 2, 3 } };

        var (report, _) = await Switch(key);

        Assert.Equal(Before, key.Now);
        Assert.Equal(SelectionRollback.NotNeeded, report.Rollback);
        Assert.Contains("had not been changed", report.Reason, StringComparison.Ordinal);
        Assert.Equal(1, key.Writes);
    }

    [Fact]
    public async Task The_failure_that_started_it_is_the_one_named()
    {
        var (report, _) = await Switch(new Key { FailingWrites = { 2, 3 } });
        Assert.Contains(nameof(IOException), report.Reason, StringComparison.Ordinal);
        Assert.DoesNotContain("injected", report.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void A_normal_write_and_restore_bring_back_exactly_what_was_there()
    {
        var key = new Key();
        var previous = key.Writer.Select("bob");
        Assert.Equal(("bob", 1), (key.Now.AutoLoginUser, key.Now.RememberPassword));
        key.Writer.Restore(previous);
        Assert.Equal(Before, key.Now);

        // Absent values come back as absent, not as empty ones.
        key.Values.Clear();
        key.Writer.Restore(key.Writer.Select("bob"));
        Assert.Empty(key.Values);
    }

    [Fact]
    public void Restoring_to_a_missing_key_is_an_error_not_a_success()
    {
        var key = new Key();
        var previous = key.Writer.Select("bob");
        key.GoneFrom = 0;
        Assert.Throws<InvalidOperationException>(() => key.Writer.Restore(previous));
    }
}
