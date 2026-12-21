using SAV.Steam;
using Xunit;

namespace SAV.UnitTests;

/// <summary>
/// The acceptance check for the one property <see cref="VdfBlocks.ReadBlock"/>
/// actually claims: that what it hands back is the block it was asked for, and
/// never anything past it.
///
/// <para>Every other test of ReadBlock is a vector somebody thought of, and
/// that method has now three times produced an all-clear that did not hold. The
/// first fix counted braces and missed three syntaxes that can carry one. The
/// second applied the parser's structure rule, was reported as closing the
/// class, and left two vectors open. Writing this grid found a third the same
/// afternoon: a bare <c>{</c> with no key waiting for it.</para>
///
/// <para>Then an independent review found two more that this grid could not
/// see, and the reason is the skeleton it used to generate from. That skeleton
/// was FLAT -- the Accounts block sat at the top of the file with nothing after
/// it but depots. A real <c>config.vdf</c> nests Accounts four levels deep, so
/// the file ends in a run of closing braces. ReadBlock counts depth RELATIVE to
/// the block, so one level opened inside Accounts and never closed shifts the
/// count by one: Accounts' own <c>}</c> reads as an inner closer, the scan runs
/// on through depots, and a trailing closer at the end of the FILE brings the
/// count back to zero -- marking the overrun COMPLETE and returning it, depot
/// keys included. With no trailing closers there is nothing to absorb the
/// shift, the scan runs off the end, and the result is discarded as incomplete.
/// The old skeleton reported clean on both vectors; this one reports them.</para>
///
/// <para>So the skeleton below is the real shape of the file, and the positions
/// run from just before the Accounts key to just past its closing brace. The
/// <c>depots</c> block carries a sentinel standing in for a depot decryption
/// key, which is the material CLAUDE.md forbids reading and which sits a few
/// hundred bytes past the Accounts block in a real config.vdf.</para>
/// </summary>
public sealed class VdfBlockGridTests
{
    /// <summary>Stands in for a depot decryption key. Synthetic; not a real key.</summary>
    private const string Sentinel = "deadbeefdeadbeefdeadbeefdeadbeef";

    /// <summary>
    /// The depth the production caller passes, and the Accounts schema: the
    /// block's own body is one level, each account entry's body is the second.
    /// </summary>
    private const int MaxDepth = 2;

    /// <summary>
    /// Line shapes at the edge of the grammar: braces hidden in comments and
    /// values, the two halves of a quoted value split across lines, a bare
    /// brace, a key with a brace trailing it, a whole block on one line, the
    /// blank and whitespace lines the parser skips, and three lines carrying a
    /// lone carriage return.
    ///
    /// <para>The last three are the second vector the review found, and they
    /// are in the tokenizer rather than in anything ReadBlock inspects.
    /// <see cref="TextReader.ReadLine"/> ends a line at <c>\r</c>, <c>\n</c> or
    /// <c>\r\n</c>; <see cref="Vdf.Parse"/> splits on <c>\n</c> alone and trims
    /// <c>\r</c> off the ends. So <c>"k"\r{</c> is ONE malformed line to the
    /// parser and TWO -- a bare key, then an opening brace -- to a reader built
    /// on ReadLine. That is a nesting level the parser never opens, and it
    /// carried the depots block out with it.</para>
    /// </summary>
    private static readonly string[] Alphabet =
    [
        "{",
        "}",
        "\"loose\"",
        "\"loose\"\t\t\"value\"",
        "\"loose\" // trailing comment",
        "\"note\"\t\t\"first half",
        "still inside the value\"",
        "// a note with a { in it",
        "// a note that closes with a } in it",
        "/* { */",
        "\"k\" {",
        "\"q\"\t\t\"a } b { c\"",
        "\"Accounts\" { \"x\" { \"SteamID\" \"76561197960265733\" } }",
        "",
        "\t",
        "\"k\"\r{",
        "\"k\"\r}",
        "\"a\"\t\"b\"\r\"c\"\t\"d\"",
    ];

    /// <summary>
    /// A realistic <c>config.vdf</c>: Accounts four levels down, depots after
    /// it, and the file's own closing braces after that. The nesting is not
    /// decoration -- see the class comment. It is the thing that makes the
    /// overrun returnable.
    /// </summary>
    private static readonly string[] Skeleton =
    [
        "\"InstallConfigStore\"",                                   // 0
        "{",                                                        // 1
        "\t\"Software\"",                                           // 2
        "\t{",                                                      // 3
        "\t\t\"Valve\"",                                            // 4
        "\t\t{",                                                    // 5
        "\t\t\t\"Steam\"",                                          // 6
        "\t\t\t{",                                                  // 7
        "\t\t\t\t\"Accounts\"",                                     // 8
        "\t\t\t\t{",                                                // 9
        "\t\t\t\t\t\"synthetic_one\"",                              // 10
        "\t\t\t\t\t{",                                              // 11
        "\t\t\t\t\t\t\"SteamID\"\t\t\"76561197960265729\"",         // 12
        "\t\t\t\t\t}",                                              // 13
        "\t\t\t\t\t\"synthetic_two\"",                              // 14
        "\t\t\t\t\t{",                                              // 15
        "\t\t\t\t\t\t\"SteamID\"\t\t\"76561197960265730\"",         // 16
        "\t\t\t\t\t}",                                              // 17
        "\t\t\t\t}",                                                // 18
        "\t\t\t\t\"depots\"",                                       // 19
        "\t\t\t\t{",                                                // 20
        "\t\t\t\t\t\"1234\"",                                       // 21
        "\t\t\t\t\t{",                                              // 22
        "\t\t\t\t\t\t\"DecryptionKey\"\t\t\"" + Sentinel + "\"",    // 23
        "\t\t\t\t\t}",                                              // 24
        "\t\t\t\t}",                                                // 25
        "\t\t\t}",                                                  // 26
        "\t\t}",                                                    // 27
        "\t}",                                                      // 28
        "}",                                                        // 29
    ];

    private const int AccountsKeyLine = 8;
    private const int AccountsCloseLine = 18;

    /// <summary>The canonical path to Accounts in a real config.vdf.</summary>
    private static readonly string[] AccountsPath =
        ["InstallConfigStore", "Software", "Valve", "Steam", "Accounts"];

    /// <summary>
    /// Every index from just before the Accounts key line through just past its
    /// closing brace. The position past the close is the one the old flat
    /// skeleton could not express, and it is where the overrun lives: the block
    /// itself is untouched, so ReadBlock is entitled to return it, and the
    /// question is only whether it stops.
    /// </summary>
    private static IEnumerable<int> Positions() =>
        Enumerable.Range(AccountsKeyLine - 1, AccountsCloseLine - AccountsKeyLine + 3);

    private sealed class Counts
    {
        public int Cases;
        public int RejectedByParser;
        public int EmptyResults;

        /// <summary>
        /// Parse rejects the file, ReadBlock returned something anyway, and the
        /// damage lies PAST the block. This is the legitimate disagreement --
        /// the whole purpose of a streaming reader is to stop at the block's
        /// closing brace and never see the rest -- and it was 0 by construction
        /// on the old skeleton, which is why the overrun had nowhere to show.
        /// </summary>
        public int AllowedDisagreements;

        /// <summary>
        /// Parse rejects the file and the damage is INSIDE the block, yet
        /// ReadBlock still returned something. Not forbidden in itself: the
        /// damage can be a line the parser rejects only at EOF. But this is the
        /// population checks (a) and (b) police, so the grid has to reach it.
        /// </summary>
        public int DamagedInsideButReturned;
    }

    [Fact]
    public void ReadBlock_agrees_with_the_parser_across_the_grid()
    {
        var failures = new List<string>();
        var n = new Counts();

        foreach (var position in Positions())
        {
            foreach (var first in Alphabet)
            {
                Check([first], position, failures, n);

                foreach (var second in Alphabet)
                    Check([first, second], position, failures, n);
            }
        }

        // The finding first. The self-checks below guard the grid itself, and
        // an earlier version asserted them first -- so running this against
        // the unfixed ReadBlock reported "the alphabet looks thin" and said
        // nothing at all about the leaks, which is the one thing it exists to
        // say.
        Assert.True(
            failures.Count == 0,
            $"{failures.Count} of {n.Cases} grid cases disagree with the parser:\n"
            + string.Join("\n", failures.Take(12))
            + (failures.Count > 12 ? $"\n... and {failures.Count - 12} more" : string.Empty));

        // The grid has to be able to fail and to pass. One where the parser
        // rejected everything would assert almost nothing through check (c),
        // and one where it accepted everything would never reach the
        // empty-result path. Floors, not proportions: the proportions shift
        // whenever the alphabet gains an entry, and a self-check that needs
        // updating every time is one that gets loosened instead of read.
        //
        // The last two are the floors whose absence hid the overrun. A grid
        // that never generates a malformed file with its damage past the block
        // cannot tell whether ReadBlock stopped at the block or ran to the end
        // of the file, because both answers look the same when there is
        // nothing after the block to read.
        Assert.True(n.Cases > 4_000, $"the grid shrank to {n.Cases} cases");
        Assert.True(n.RejectedByParser > 100, $"only {n.RejectedByParser} of {n.Cases} files are malformed");
        Assert.True(n.Cases - n.RejectedByParser > 100, $"only {n.Cases - n.RejectedByParser} of {n.Cases} files are well formed");
        Assert.True(n.EmptyResults > 100, $"only {n.EmptyResults} of {n.Cases} reads returned nothing");
        Assert.True(n.AllowedDisagreements > 100, $"only {n.AllowedDisagreements} cases damage the file past the block and still return it");
        Assert.True(n.DamagedInsideButReturned > 250, $"only {n.DamagedInsideButReturned} cases damage the block itself and still return something");
    }

    private static void Check(string[] injected, int position, List<string> failures, Counts n)
    {
        n.Cases++;

        var lines = new List<string>(Skeleton);
        lines.InsertRange(position, injected);
        var text = string.Join("\n", lines) + "\n";

        // Parsed BEFORE the checks below, and counted here, because an earlier
        // version counted it inside the last check -- so every case that
        // returned early from a failing check never reached the counter, the
        // distribution looked different on a broken ReadBlock than on a
        // working one, and the self-check fired instead of the finding it was
        // meant to be guarding. A grid whose own bookkeeping depends on the
        // result it is measuring reports the wrong thing first.
        VdfNode? whole;
        try
        {
            whole = Vdf.Parse(text);
        }
        catch (FormatException)
        {
            whole = null;
            n.RejectedByParser++;
        }

        var block = VdfBlocks.ReadBlock(new StringReader(text), "Accounts", MaxDepth);
        if (block.Length == 0) n.EmptyResults++;

        if (whole is null && block.Length > 0)
        {
            if (position > AccountsCloseLine) n.AllowedDisagreements++;
            else n.DamagedInsideButReturned++;
        }

        var where = $"at {position}: [{string.Join(" | ", injected.Select(Visible))}]";

        // (a) The security property, and the reason this file exists: nothing
        // from OUTSIDE the block that was asked for may come back, whatever the
        // file looks like. The sentinel sits in the depots block, which is
        // where the material actually is in a real config.vdf.
        //
        // The wording matters, and an audit produced the counterexample that
        // shows why. This used to say "nothing from the depots block may come
        // back, whatever the file looks like" -- and a file shaped
        // `"depots" { "Accounts" { "1234" { "DecryptionKey" "..." } } }`
        // returns 125 characters that parse to exactly one Accounts block at
        // the right depth. The depot entry shape, an id holding leaves, is
        // structurally identical to the account entry shape, so no depth bound
        // can separate them: ReadBlock is given a NAME and returns what is
        // under it. What the three layers deliver is that material outside the
        // named block never comes back, which is the property this grid tests
        // and the one the caller needs -- SAV asks for `Accounts`, and Steam
        // does not write an Accounts block inside depots.
        if (block.Contains("DecryptionKey", StringComparison.Ordinal)
            || block.Contains(Sentinel, StringComparison.Ordinal))
        {
            failures.Add($"LEAKED depot material {where}");
            return;
        }

        // (b) Whatever does come back is a complete block the parser accepts on
        // its own terms -- not a prefix of one. A prefix is the quiet half of
        // the same defect: the caller scrapes this text with a regex and would
        // hand the user a short account list with nothing to say why.
        VdfNode? parsedBlock = null;
        if (block.Length > 0)
        {
            try
            {
                parsedBlock = Vdf.Parse(block);
            }
            catch (FormatException ex)
            {
                failures.Add($"returned text the parser rejects ({ex.Message}) {where}");
                return;
            }

            if (parsedBlock.Keys.Count != 1 || parsedBlock.Keys[0] != "Accounts")
            {
                failures.Add($"returned [{string.Join(",", parsedBlock.Keys)}] rather than one Accounts block {where}");
                return;
            }
        }

        // (c) No silent truncation on a file the parser accepts -- the
        // production case. Where Parse reads an Accounts block at the path the
        // real file puts it, ReadBlock must return the same keys in the same
        // order.
        //
        // Nothing is asserted the other way. Where Parse rejects the file,
        // ReadBlock may still return the Accounts block if the damage lies
        // past it: it stops at the block's closing brace and never reads the
        // rest, which is the whole purpose of the method. Demanding full
        // agreement there would mean reading the file to its end to find out
        // whether it was allowed to stop early -- and those cases are counted
        // instead, so that the grid can prove it reaches them.
        // ReadBlock is deliberately STRICTER than the parser in one place, and
        // the grid found it the first time it was run on a realistic skeleton.
        // Where a line sits between the Accounts key and its opening brace,
        // Parse keeps the key pending across that line and still opens the
        // block for it; ReadBlock sees a structural line that is not "{" while
        // nothing has opened yet and stops. Twenty-two cases, all of them the
        // injection landing on the line after the key.
        //
        // That stays as it is. The depth-0 rule is the one that decides
        // whether to keep reading BEFORE appending, and relaxing it to chase
        // parity on a shape Steam does not write would widen the reader in the
        // one direction that has leaked three times. Failing closed costs the
        // caller a fallback name map and nothing else.
        //
        // So the asymmetry is named rather than waved through: where the key
        // is not followed by its brace, ReadBlock must return NOTHING -- an
        // assertion, not an exemption -- and check (c) does not apply.
        if (!KeyIsFollowedByItsBrace(lines))
        {
            if (block.Length > 0)
                failures.Add($"returned a block although the key is not followed by its brace {where}");
            return;
        }

        if (whole is null) return;

        var expected = Walk(whole, AccountsPath);
        if (expected is null) return;

        var got = parsedBlock?.Find("Accounts");
        if (got is null)
        {
            failures.Add($"the parser reads an Accounts block here and ReadBlock returned nothing {where}");
            return;
        }

        if (!got.Keys.SequenceEqual(expected.Keys, StringComparer.Ordinal))
        {
            failures.Add(
                $"keys [{string.Join(",", got.Keys)}] differ from the parser's "
                + $"[{string.Join(",", expected.Keys)}] {where}");
        }
    }

    /// <summary>
    /// Whether the first bare <c>Accounts</c> key in the generated file is
    /// followed immediately by its opening brace -- skipping only the blank
    /// lines and line comments the parser skips too. This is the shape Steam
    /// writes, and the only shape ReadBlock undertakes to read.
    /// </summary>
    private static bool KeyIsFollowedByItsBrace(List<string> lines)
    {
        var at = lines.FindIndex(l => l.Trim('\r', ' ', '\t') == "\"Accounts\"");
        if (at < 0) return false;

        for (var i = at + 1; i < lines.Count; i++)
        {
            var trimmed = lines[i].Trim('\r', ' ', '\t');
            if (trimmed.Length == 0 || trimmed.StartsWith("//", StringComparison.Ordinal)) continue;
            return trimmed == "{";
        }

        return false;
    }

    private static VdfNode? Walk(VdfNode root, string[] path)
    {
        var node = root;
        foreach (var step in path)
        {
            node = node.Find(step);
            if (node is null) return null;
        }
        return node;
    }

    private static string Visible(string line) =>
        line.Length == 0
            ? "<blank>"
            : line.Replace("\t", "\\t", StringComparison.Ordinal)
                  .Replace("\r", "\\r", StringComparison.Ordinal);
}
