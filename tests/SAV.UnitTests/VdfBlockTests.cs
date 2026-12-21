using SAV.Steam;
using Xunit;

namespace SAV.UnitTests;

/// <summary>
/// Reading one block out of a large Steam file without reading the rest of it.
///
/// <para>The case these exist for is <c>config.vdf</c>. SAV needs its
/// <c>Accounts</c> name map and nothing else; on the development machine that
/// block is 423 bytes of a 63,969-byte file, and the <c>depots</c> block --
/// depot decryption keys -- starts 233 bytes after it ends. The previous code
/// read the file to its end and took a slice, so all of that was in memory,
/// ignored. CLAUDE.md allows reading the name map and forbids reading values,
/// and having already loaded a secret is not the same as not reading it.</para>
///
/// <para>Every fixture here is synthetic. The real file is never used as a
/// test input, and no real account name appears below.</para>
/// </summary>
public sealed class VdfBlockTests
{
    private const string ConfigShape = """
        "InstallConfigStore"
        {
        	"Software"
        	{
        		"Valve"
        		{
        			"Steam"
        			{
        				"Accounts"
        				{
        					"synthetic_one"
        					{
        						"SteamID"		"76561197960265729"
        					}
        					"synthetic_two"
        					{
        						"SteamID"		"76561197960265730"
        					}
        				}
        				"depots"
        				{
        					"1234"
        					{
        						"DecryptionKey"		"deadbeefdeadbeefdeadbeefdeadbeef"
        					}
        				}
        			}
        		}
        	}
        }
        """;

    /// <summary>
    /// The Accounts block's own shape: a map of entries, each a map of
    /// leaves. Every fixture here is that shape, so every call passes it.
    /// </summary>
    private const int MaxDepth = 2;

    private static string Read(string text, string key) =>
        VdfBlocks.ReadBlock(new StringReader(text), key, MaxDepth);

    [Fact]
    public void The_accounts_block_is_returned_whole()
    {
        var block = Read(ConfigShape, "Accounts");

        Assert.Contains("synthetic_one", block);
        Assert.Contains("synthetic_two", block);
        Assert.Contains("76561197960265730", block);
    }

    [Fact]
    public void Nothing_after_the_accounts_block_is_returned()
    {
        // The assertion that matters. A depot decryption key appearing here
        // means SAV read material it is not allowed to read.
        var block = Read(ConfigShape, "Accounts");

        Assert.DoesNotContain("depots", block);
        Assert.DoesNotContain("DecryptionKey", block);
        Assert.DoesNotContain("deadbeef", block);
    }

    [Fact]
    public void Reading_stops_at_the_block_rather_than_consuming_the_stream()
    {
        // ReadBlock stops consuming its reader at the block's closing brace:
        // the reader is left positioned inside the depots block, so nothing
        // after Accounts was pulled through it.
        //
        // What this does NOT prove, and what the comment here used to claim,
        // is that the rest of the file "is never touched" in production. A
        // StringReader has no buffer; the real caller wraps a FileStream in a
        // StreamReader, and both read ahead. The bound there is the buffer
        // size, which that caller sets explicitly for this reason. An audit
        // asked for this distinction and it is worth keeping: a test that
        // overstates what it proves is worse than no test, because it stops
        // anyone looking.
        using var reader = new StringReader(ConfigShape);

        var block = VdfBlocks.ReadBlock(reader, "Accounts", MaxDepth);
        var remainder = reader.ReadToEnd();

        Assert.Contains("synthetic_two", block);
        Assert.Contains("depots", remainder);
    }

    [Fact]
    public void A_search_that_never_finds_the_key_is_bounded()
    {
        // The block limit only ever applied once the key had been found. A file
        // that simply does not contain it ran the scan to the end -- which is
        // the "read the whole file" behaviour ReadBlock exists to avoid, and
        // the one a corrupt or hostile config.vdf would hit.
        //
        // The assertion is that the reader is NOT drained, because that is the
        // only thing the bound actually changes: a missing key returns empty
        // either way, and 40 MB of short lines scans fast enough that a timing
        // assertion would pass with the bound deleted. The first version of
        // this test asserted exactly that and proved nothing -- the same fault
        // as the restore test two files over, written in the same sitting.
        //
        // 40 MB of lines against a 32 MB budget leaves about 8 MB unread.
        var line = new string('x', 1024) + "\n";
        var text = string.Concat(Enumerable.Repeat(line, 40 * 1024));
        using var reader = new StringReader(text);

        var block = VdfBlocks.ReadBlock(reader, "Accounts", MaxDepth);

        Assert.True(block.Length == 0, "ReadBlock returned something where it must return nothing");
        Assert.NotEqual(-1, reader.Peek());
    }

    [Fact]
    public void A_missing_key_yields_nothing()
    {
        Assert.Equal(string.Empty, Read(ConfigShape, "ConnectCache"));
    }

    [Fact]
    public void A_block_written_on_one_line_is_not_a_block_at_all()
    {
        // This test used to be called "is still complete" and asserted the
        // opposite: that the SteamID came back. It was wrong, and it was wrong
        // in the direction that leaks.
        //
        // Vdf.Parse accepts a key line only where it accepts a bare key -- the
        // quoted key and then nothing but whitespace or a comment. A line
        // carrying the block's braces and body is a shape it refuses outright,
        // so there is no such block to return. ReadBlock matched it anyway, by
        // prefix, and then had to guess where the thing ended; a
        // re-verification showed a whole file written on one short line coming
        // back entire, DecryptionKey included, well under every size bound.
        //
        // Nothing is lost by refusing it. The caller scrapes the result with a
        // regex that requires the key, the brace and the SteamID on three
        // separate lines, so a one-line block has never yielded a name either
        // way -- and Steam does not write this shape.
        const string oneLine = """
            "Root"
            {
            	"Accounts" { "only" { "SteamID" "76561197960265731" } }
            	"depots" { "9" { "DecryptionKey" "cafe" } }
            }
            """;

        var block = Read(oneLine, "Accounts");

        Assert.True(block.Length == 0, "ReadBlock returned something where it must return nothing");
        Assert.DoesNotContain("cafe", block);
        Assert.DoesNotContain("DecryptionKey", block);
        Assert.Throws<FormatException>(() => Vdf.Parse(oneLine));
    }

    [Fact]
    public void A_whole_file_on_one_line_comes_back_as_nothing()
    {
        // The vector a re-verification found still open after the fix that was
        // reported as closing this class. 116 bytes, no newline, far below the
        // 1 MB block limit and the 32 MiB scan limit -- so neither size bound
        // was ever going to catch it, and the old prefix match on the key line
        // meant the whole string became "the Accounts block".
        const string vector =
            "\"Accounts\" { \"n\" { \"SteamID\" \"76561197960265729\" } } " +
            "\"depots\" { \"DecryptionKey\" \"deadbeefdeadbeefdeadbeefdeadbeef\" }";

        var block = Read(vector, "Accounts");

        Assert.True(block.Length == 0, "ReadBlock returned something where it must return nothing");
        Assert.DoesNotContain("deadbeef", block);
        Assert.DoesNotContain("DecryptionKey", block);
        Assert.Throws<FormatException>(() => Vdf.Parse(vector));
    }

    [Fact]
    public void A_brace_alone_below_an_unterminated_value_does_not_drag_in_the_depots()
    {
        // The other vector that survived. The brace on the fourth line is
        // alone on its line, so the structure rule counted it as a nesting
        // level -- but it sits inside an unterminated quoted value, which the
        // parser refuses rather than nesting into. One phantom level meant the
        // Accounts block's own closing brace took the depth back to one
        // instead of zero, the scan carried on, and 216 bytes came back for a
        // 199-byte file: the depot block included.
        //
        // The brace has to be ALONE on that line for this to bite. With text
        // after it the line is not structure to either reader, which is why
        // the third vector in the theory below does not reproduce it and this
        // one does.
        const string vector =
            "\"Accounts\"\n" +
            "{\n" +
            "\t\"note\"\t\t\"first half\n" +
            "{\n" +
            "still inside the value\"\n" +
            "\t\"synthetic_one\"\n" +
            "\t{\n" +
            "\t\t\"SteamID\"\t\t\"76561197960265729\"\n" +
            "\t}\n" +
            "}\n" +
            "\"depots\"\n" +
            "{\n" +
            "\t\"1234\"\n" +
            "\t{\n" +
            "\t\t\"DecryptionKey\"\t\t\"deadbeefdeadbeefdeadbeefdeadbeef\"\n" +
            "\t}\n" +
            "}\n";

        var block = Read(vector, "Accounts");

        Assert.True(block.Length == 0, "ReadBlock returned something where it must return nothing");
        Assert.DoesNotContain("deadbeef", block);
        Assert.DoesNotContain("DecryptionKey", block);
        Assert.Throws<FormatException>(() => Vdf.Parse(vector));
    }

    [Fact]
    public void A_brace_with_no_key_waiting_for_it_does_not_open_a_level()
    {
        // Found by writing the grid, not by reading the code, and not by the
        // re-verification either: a bare brace is the one line shape the fix
        // for the two vectors above still accepted unconditionally. The parser
        // opens a block only when a bare key is pending and throws "block with
        // no key" otherwise; this loop just counted the level. The extra level
        // meant the Accounts block never closed and the depots block followed
        // it home -- the same leak, through the last shape left.
        //
        // ReadBlock now carries the parser's pending-key state, which is the
        // whole of the parser's rule rather than the part of it that is about
        // line shapes.
        const string vector = """
            "Accounts"
            {
            {
            	"synthetic_one"
            	{
            		"SteamID"		"76561197960265729"
            	}
            }
            "depots"
            {
            	"1234"
            	{
            		"DecryptionKey"		"deadbeefdeadbeefdeadbeefdeadbeef"
            	}
            }
            """;

        var block = Read(vector, "Accounts");

        Assert.True(block.Length == 0, "ReadBlock returned something where it must return nothing");
        Assert.DoesNotContain("deadbeef", block);
        Assert.DoesNotContain("DecryptionKey", block);
        Assert.Throws<FormatException>(() => Vdf.Parse(vector));
    }

    [Fact]
    public void An_unterminated_block_does_not_read_without_bound()
    {
        // A truncated or malformed file must not quietly turn this back into
        // reading everything, which is the behaviour being replaced.
        //
        // The length assertion alone became vacuous once ReadBlock started
        // returning nothing for a block it never saw closed: zero is under any
        // bound, so the test would have passed with the bound deleted. What
        // the bound actually changes is how much of the reader is consumed, so
        // that is what is asserted -- the same correction already made to
        // A_search_that_never_finds_the_key_is_bounded, for the same reason.
        //
        // 3.2 million lines of 8 characters is about 26 MB, inside the 32 MiB
        // scan budget, so the 1 MB block bound is what has to stop this one.
        var runaway = "\"Accounts\"\n{\n" + string.Concat(Enumerable.Repeat("\t\"k\"\t\"v\"\n", 3_200_000));
        using var reader = new StringReader(runaway);

        var block = VdfBlocks.ReadBlock(reader, "Accounts", MaxDepth);

        Assert.True(block.Length == 0, "ReadBlock returned something where it must return nothing");
        Assert.True(block.Length <= 1_000_100, $"read {block.Length} characters");
        Assert.NotEqual(-1, reader.Peek());
    }

    [Fact]
    public void A_key_that_merely_contains_the_name_is_not_mistaken_for_it()
    {
        const string decoy = """
            "Root"
            {
            	"AccountsMigrated"
            	{
            		"SteamID"		"1"
            	}
            	"Accounts"
            	{
            		"real"
            		{
            			"SteamID"		"76561197960265732"
            		}
            	}
            }
            """;

        // "AccountsMigrated" starts with the same ten characters as the opening
        // token, so a prefix test alone matches the wrong block.
        var block = Read(decoy, "Accounts");

        Assert.Contains("76561197960265732", block);
    }

    [Fact]
    public void The_reader_and_key_are_required()
    {
        Assert.Throws<ArgumentNullException>(() => VdfBlocks.ReadBlock(null!, "Accounts", MaxDepth));
        Assert.Throws<ArgumentException>(() => VdfBlocks.ReadBlock(new StringReader(""), " ", MaxDepth));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => VdfBlocks.ReadBlock(new StringReader(""), "Accounts", 0));
    }

    // ----------------------------------------- braces inside quoted values

    private const string BraceInAName = """
        "InstallConfigStore"
        {
        	"Accounts"
        	{
        		"synthetic_{_one"
        		{
        			"SteamID"		"76561197960265729"
        		}
        	}
        	"depots"
        	{
        		"1234"
        		{
        			"DecryptionKey"		"deadbeefdeadbeefdeadbeefdeadbeef"
        		}
        	}
        }
        """;

    [Fact]
    public void An_opening_brace_inside_a_value_does_not_drag_in_the_depots()
    {
        // The brace counter looked at every character on the line, quoted or
        // not. One '{' inside a quoted value meant the count never returned to
        // zero, so the scan ran past the Accounts block's real end and pulled
        // the depots block -- decryption keys -- into the returned string. An
        // audit proved it with a StringReader.
        //
        // Neither size bound helps: a real config.vdf is around 64 KB, far
        // under the 1 MB block limit and the 32 MiB scan limit. And "we loaded
        // it but ignored it" is not a defence this project accepts; the
        // comment in ReadBlock says so in as many words.
        var block = Read(BraceInAName, "Accounts");

        Assert.Contains("76561197960265729", block);
        Assert.DoesNotContain("depots", block);
        Assert.DoesNotContain("DecryptionKey", block);
        Assert.DoesNotContain("deadbeef", block);
    }

    [Fact]
    public void A_closing_brace_inside_a_value_does_not_truncate_the_block()
    {
        // The mirror image, and the quieter of the two: a '}' in a value ended
        // the block early, so account names after it were silently dropped and
        // the user saw a short list with nothing saying why.
        const string text = """
            "Accounts"
            {
            	"synthetic_}_one"
            	{
            		"SteamID"		"76561197960265729"
            	}
            	"synthetic_two"
            	{
            		"SteamID"		"76561197960265730"
            	}
            }
            """;

        var block = Read(text, "Accounts");

        Assert.Contains("76561197960265729", block);
        Assert.Contains("76561197960265730", block);
    }

    [Fact]
    public void A_file_with_no_newline_cannot_return_itself_whole()
    {
        // ReadLine materialises a whole line, so a file with no newline in it
        // is one line. The block limit was checked only on subsequent lines,
        // after the append -- so the entire file, depot keys included, went
        // into the block and was returned. The caller's length gate on the
        // stream is the real defence, but this check is what makes the method
        // safe on its own terms.
        var secret = new string('f', 64);
        var padding = new string('p', 1_200_000);
        var oneLine = $"\"Accounts\" {{ \"name\" {{ \"SteamID\" \"7656119796026572\" }} {padding} }} " +
                      $"\"depots\" {{ \"DecryptionKey\" \"{secret}\" }}";

        var block = Read(oneLine, "Accounts");

        Assert.DoesNotContain(secret, block);
        Assert.DoesNotContain("DecryptionKey", block);
    }

    // ----------------------------------- the third audit's five leak vectors

    /// <summary>
    /// The Accounts/depots shape with one line of the caller's choosing dropped
    /// inside the Accounts block, so each vector below differs from the next by
    /// exactly that line and nothing else.
    /// </summary>
    private const string InjectionShape = """
        "Accounts"
        {
            #INJECT#
            "synthetic_one"
            {
                "SteamID"       "76561197960265729"
            }
        }
        "depots"
        {
            "1234"
            {
                "DecryptionKey"     "deadbeefdeadbeefdeadbeefdeadbeef"
            }
        }
        """;

    private static string WithLineInsideAccounts(string injected) =>
        InjectionShape.Replace("#INJECT#", injected, StringComparison.Ordinal);

    [Theory]
    // A brace in a // comment. KeyValues supports comments, and the
    // quote-aware counter read this brace as structure.
    [InlineData("// a note with a { in it")]
    // A brace in a /* */ comment on one line.
    [InlineData("/* { */")]
    // A quoted value continued onto the NEXT line, with a brace on that line.
    // This one defeated the quote-aware counter by construction: the counter
    // ran per line, so its quote state reset at every newline and a brace
    // below an unterminated quote was read as structure.
    //
    // Note what this fixture does and does not cover. The brace here has text
    // after it, so it is not a line either reader treats as structure -- which
    // means it does NOT reproduce the leak a later re-verification found,
    // where the brace is ALONE on that line. The comment here used to say the
    // brace "has to be on the second line for it to bite" and left it at that,
    // which read as though this position were the dangerous one; it is the
    // harmless one. The dangerous one has its own test,
    // A_brace_alone_below_an_unterminated_value_does_not_drag_in_the_depots,
    // and the grid covers both. Kept as written, because what the fixture
    // pins is still worth pinning: a brace with text after it is not
    // structure, however the line is quoted.
    [InlineData("""
        "note"      "first half
        { still inside the value"
        """)]
    public void No_brace_outside_structure_drags_in_the_depots(string injected)
    {
        // Three of the five vectors a third audit found still open after the
        // brace counter had been made quote-aware. They are why the counter is
        // gone rather than extended once more: every fix left the next syntax
        // that can carry a brace unhandled, and there is always another.
        //
        // Vdf.Parse treats a line as structure only when it is exactly "{" or
        // "}" after trimming, opens a block only when a bare key is pending,
        // and refuses any other line outright. ReadBlock applies all three and
        // nothing else. Agreement with the parser is checkable -- the grid in
        // VdfBlockGridTests checks it over generated input -- while coverage
        // of every syntax that could hide a brace is not, which is what two
        // premature all-clears on this method were built on.
        var block = Read(WithLineInsideAccounts(injected), "Accounts");

        Assert.DoesNotContain("depots", block);
        Assert.DoesNotContain("DecryptionKey", block);
        Assert.DoesNotContain("deadbeef", block);
    }

    [Fact]
    public void A_closing_brace_in_a_comment_does_not_truncate_the_block()
    {
        // The quieter half of the brace-counter defect: a '}' the parser does
        // not read as structure ended the block early, so account names after
        // it were silently dropped and the user saw a short list with nothing
        // saying why.
        //
        // A comment is the right fixture for this, because the parser SKIPS a
        // comment and carries on -- so there is a full block to come back,
        // and the assertion can be that it does. The other fixture this used
        // to share a theory with was an unterminated quoted value, which the
        // parser refuses; that one is now below, asserting what honestly
        // happens there instead.
        // The injected line sits BEFORE the only account in this fixture, so
        // the name coming back is what proves the read carried on past it.
        // That the whole account SET survives an injection at any position is
        // what the grid asserts, by comparing the keys it returns with the
        // keys the parser reads from the same text.
        var block = Read(WithLineInsideAccounts("// a note that closes with a } in it"), "Accounts");

        Assert.Contains("76561197960265729", block);
        Assert.DoesNotContain("deadbeef", block);
    }

    [Theory]
    // A quoted value the parser cannot finish reading, with a brace on the
    // continuation line -- one of each direction.
    [InlineData("""
        "note"      "first half
        } still inside the value"
        """)]
    [InlineData("""
        "note"      "first half
        still inside the value"
        """)]
    public void A_line_the_parser_refuses_ends_the_read_rather_than_shortening_it(string injected)
    {
        // What changed here, and why the assertion is not the one above.
        //
        // These fixtures are files Vdf.Parse rejects: there is no account map
        // in them at all. ReadBlock used to keep going past the line it could
        // not read and return the part of the block before it, and this test
        // asserted the names survived. That is a prefix of a block, and a
        // prefix is the same silent-short-list defect in a different coat --
        // the caller scrapes this text with a regex and has no way to know it
        // was handed half a block.
        //
        // So the read ends, and ends at nothing. Empty is what the caller
        // already does with a file too large to read, and it is what the
        // parser does with this one.
        var block = Read(WithLineInsideAccounts(injected), "Accounts");

        Assert.True(block.Length == 0, "ReadBlock returned something where it must return nothing");
        Assert.DoesNotContain("deadbeef", block);
        Assert.DoesNotContain("DecryptionKey", block);
        Assert.Throws<FormatException>(() => Vdf.Parse(WithLineInsideAccounts(injected)));
    }

    [Fact]
    public void A_block_whose_body_never_opens_is_not_followed_any_further()
    {
        // Falls out of applying the parser's rule, and is worth pinning
        // because it is the shape that would otherwise be scanned hopefully to
        // the end. After the key line the parser requires the brace alone on a
        // line of its own; anything else means the file is not what this
        // method reads, so it stops rather than carrying more of the file into
        // memory in order to throw it away.
        const string noBody = """
            "Accounts"
            "depots"
            {
                "1234"
                {
                    "DecryptionKey"     "deadbeefdeadbeefdeadbeefdeadbeef"
                }
            }
            """;

        var block = Read(noBody, "Accounts");

        Assert.DoesNotContain("depots", block);
        Assert.DoesNotContain("deadbeef", block);
    }
}

/// <summary>
/// Nesting depth. Threat A4 is a malicious or corrupted loginusers.vdf, and
/// deeply nested braces are the cheapest hostile input there is to produce.
/// </summary>
public sealed class VdfDepthTests
{
    [Fact]
    public void Steam_sized_nesting_is_accepted()
    {
        // Real Steam files nest about five deep. The bound must not be anywhere
        // near ordinary input.
        var text = string.Concat(Enumerable.Range(0, 10).Select(i => $"\"k{i}\"\n{{\n"))
                 + "\t\"leaf\"\t\"v\"\n"
                 + string.Concat(Enumerable.Repeat("}\n", 10));

        var parsed = Vdf.Parse(text);

        Assert.NotNull(parsed);
    }

    [Fact]
    public void Absurd_nesting_is_refused_rather_than_overflowing_the_stack()
    {
        // Parse is iterative, so it survives this. Write recurses per level,
        // and a StackOverflowException cannot be caught -- it takes the process
        // down. Refusing to build the graph is what protects the writer.
        var depth = Vdf.MaxNestingDepth + 50;
        var text = string.Concat(Enumerable.Range(0, depth).Select(i => $"\"k{i}\"\n{{\n"))
                 + string.Concat(Enumerable.Repeat("}\n", depth));

        var ex = Assert.Throws<FormatException>(() => Vdf.Parse(text));

        Assert.Contains("nested deeper", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_refusal_names_no_file_content()
    {
        // Same rule as every other parser message: the limit and the depth, and
        // nothing read out of the file. These reach errors.log.
        var depth = Vdf.MaxNestingDepth + 2;
        var text = string.Concat(Enumerable.Range(0, depth).Select(_ => "\"secretname\"\n{\n"))
                 + string.Concat(Enumerable.Repeat("}\n", depth));

        var ex = Assert.Throws<FormatException>(() => Vdf.Parse(text));

        Assert.DoesNotContain("secretname", ex.Message, StringComparison.Ordinal);
    }
}
