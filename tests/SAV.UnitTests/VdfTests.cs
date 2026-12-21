using SAV.Steam;
using Xunit;

namespace SAV.UnitTests;

/// <summary>
/// Synthetic fixtures only. These tests never read the real Steam installation.
/// </summary>
public static class Fixture
{
    public const ulong Base = 76561197960265728UL;

    public static string SteamId(int index) => (Base + (ulong)(100000 + index)).ToString();

    /// <summary>Builds a loginusers.vdf in the schema the current client writes.</summary>
    public static string LoginUsers(int count, int activeIndex = 0, bool legacySchema = false,
                                   bool omitAutoLogin = false, bool offline = false)
    {
        var sb = new System.Text.StringBuilder();
        sb.Append("\"users\"\n{\n");
        for (var i = 0; i < count; i++)
        {
            var on = i == activeIndex ? "1" : "0";
            sb.Append($"\t\"{SteamId(i)}\"\n\t{{\n");
            sb.Append($"\t\t\"AccountName\"\t\t\"mock_user_{i}\"\n");
            sb.Append($"\t\t\"PersonaName\"\t\t\"Mock Persona {i}\"\n");
            sb.Append("\t\t\"RememberPassword\"\t\t\"1\"\n");
            sb.Append($"\t\t\"WantsOfflineMode\"\t\t\"{(offline ? "1" : "0")}\"\n");
            sb.Append("\t\t\"SkipOfflineModeWarning\"\t\t\"0\"\n");
            if (legacySchema)
            {
                sb.Append($"\t\t\"MostRecent\"\t\t\"{on}\"\n");
                sb.Append("\t\t\"AllowAutoLogin\"\t\t\"1\"\n");
                sb.Append("\t\t\"Timestamp\"\t\t\"1790000000\"\n");
            }
            else
            {
                sb.Append("\t\t\"timestamp\"\t\t\"1790000000\"\n");
            }
            if (!omitAutoLogin) sb.Append($"\t\t\"AutoLogin\"\t\t\"{on}\"\n");
            sb.Append("\t}\n");
        }
        sb.Append("}\n");
        return sb.ToString();
    }
}

public class VdfTests
{
    [Theory]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(10)]
    public void Parses_expected_number_of_user_blocks(int count)
    {
        var users = Vdf.Parse(Fixture.LoginUsers(count)).Find("users");
        Assert.NotNull(users);
        Assert.Equal(count, users!.Keys.Count);
    }

    [Fact]
    public void Round_trips_the_current_schema_byte_for_byte()
    {
        var text = Fixture.LoginUsers(6);
        Assert.True(Vdf.RoundTrips(text, out var reason), reason);
    }

    [Fact]
    public void Round_trips_the_legacy_schema_byte_for_byte()
    {
        // Both schemas are Valve's own: a legacy-schema file written by Steam's
        // bootstrapper was found alongside a current-schema one on one machine.
        var text = Fixture.LoginUsers(6, legacySchema: true);
        Assert.True(Vdf.RoundTrips(text, out var reason), reason);
    }

    [Fact]
    public void Preserves_unknown_and_future_keys()
    {
        var text = $"\"users\"\n{{\n\t\"{Fixture.SteamId(0)}\"\n\t{{\n"
                   + "\t\t\"SomeFutureKey\"\t\t\"xyz\"\n\t\t\"AutoLogin\"\t\t\"1\"\n\t}\n}\n";
        var written = Vdf.Write(Vdf.Parse(text));
        Assert.Contains("SomeFutureKey", written, StringComparison.Ordinal);
        Assert.True(Vdf.RoundTrips(text, out _));
    }

    [Fact]
    public void Lookup_is_case_insensitive_across_both_schemas()
    {
        var current = Vdf.Parse(Fixture.LoginUsers(1)).Find("users")!;
        var legacy = Vdf.Parse(Fixture.LoginUsers(1, legacySchema: true)).Find("users")!;

        Assert.Equal("1790000000", current[Fixture.SteamId(0)]!.FindValue("TIMESTAMP"));
        Assert.Equal("1790000000", legacy[Fixture.SteamId(0)]!.FindValue("timestamp"));
    }

    [Theory]
    [InlineData("\"users\"\n{\n")]                       // unclosed
    [InlineData("}\n")]                                  // unbalanced
    [InlineData("\"users\"\n{\n\tnot-a-valid-line\n}\n")] // garbage
    public void Rejects_malformed_input(string text)
    {
        Assert.Throws<FormatException>(() => Vdf.Parse(text));
    }

    [Fact]
    public void Round_trip_gate_refuses_a_malformed_file()
    {
        Assert.False(Vdf.RoundTrips("\"users\"\n{\n\t\"123\"\n\t{\n\t\tnope\n\t}\n}\n", out var reason));
        Assert.Contains("parse failed", reason, StringComparison.Ordinal);
    }

    [Fact]
    public void SetExistingValue_matches_case_insensitively_and_reports_the_real_key()
    {
        var node = Vdf.Parse(Fixture.LoginUsers(1, legacySchema: true)).Find("users")![Fixture.SteamId(0)]!;
        var changed = node.SetExistingValue("mostrecent", "0");
        Assert.Equal("MostRecent", changed);
        Assert.Equal("0", node.FindValue("MostRecent"));
    }

    [Fact]
    public void SetExistingValue_returns_null_when_the_key_is_absent()
    {
        var node = Vdf.Parse(Fixture.LoginUsers(1)).Find("users")![Fixture.SteamId(0)]!;
        Assert.Null(node.SetExistingValue("MostRecent", "1"));
    }

    [Theory]
    [InlineData(100)]
    [InlineData(1000)]
    [InlineData(10000)]
    public void Handles_large_account_collections(int count)
    {
        var text = Fixture.LoginUsers(count);
        var users = Vdf.Parse(text).Find("users");
        Assert.Equal(count, users!.Keys.Count);
        Assert.True(Vdf.RoundTrips(text, out _));
    }

    // ---------------------------------------------------------------- escapes
    // Steam writes a persona name of  He said "hi"  as  "He said \"hi\"".
    // The first parser searched for the next raw quote and then rejected any
    // value still containing one, so that line threw FormatException — and
    // WindowsSteamAdapter.GetRememberedAccounts turns FormatException into an
    // empty list. A single quoted persona name therefore hid every account the
    // user had, silently. These tests pin the behaviour down.

    private static string OneAccountWithPersona(string personaLiteral) =>
        "\"users\"\n{\n\t\"" + Fixture.SteamId(0) + "\"\n\t{\n"
        + "\t\t\"AccountName\"\t\t\"mock_user_0\"\n"
        + "\t\t\"PersonaName\"\t\t\"" + personaLiteral + "\"\n"
        + "\t}\n}\n";

    [Fact]
    public void Parses_a_value_containing_an_escaped_quote()
    {
        var block = Vdf.Parse(OneAccountWithPersona("He said \\\"hi\\\""))
                       .Find("users")![Fixture.SteamId(0)]!;

        Assert.Equal("mock_user_0", block.FindValue("AccountName"));
        Assert.Equal("He said \"hi\"", block.FindValue("PersonaName"));
    }

    [Fact]
    public void Round_trips_a_value_containing_an_escaped_quote()
    {
        var text = OneAccountWithPersona("He said \\\"hi\\\"");
        Assert.True(Vdf.RoundTrips(text, out var reason), reason);
    }

    [Fact]
    public void One_quoted_persona_name_no_longer_hides_every_other_account()
    {
        var text = Fixture.LoginUsers(6)
                          .Replace("\"Mock Persona 3\"", "\"Mock \\\"Quoted\\\" Persona 3\"",
                                   StringComparison.Ordinal);

        var users = Vdf.Parse(text).Find("users")!;

        Assert.Equal(6, users.Keys.Count);
        Assert.Equal("Mock \"Quoted\" Persona 3", users[Fixture.SteamId(3)]!.FindValue("PersonaName"));
    }

    [Fact]
    public void Unescapes_a_doubled_backslash_in_a_path_value()
    {
        var text = "\"config\"\n{\n\t\"Path\"\t\t\"C:\\\\Program Files\\\\Steam\"\n}\n";

        Assert.Equal(@"C:\Program Files\Steam", Vdf.Parse(text).Find("config")!.FindValue("Path"));
        Assert.True(Vdf.RoundTrips(text, out var reason), reason);
    }

    [Fact]
    public void An_unmodelled_escape_parses_verbatim_but_fails_the_write_gate()
    {
        // Nothing is invented for an escape the parser does not model, and the
        // round-trip gate then refuses the file rather than letting SAV write a
        // guess back over Steam's data.
        var text = "\"config\"\n{\n\t\"Odd\"\t\t\"a\\qb\"\n}\n";

        Assert.Equal(@"a\qb", Vdf.Parse(text).Find("config")!.FindValue("Odd"));
        Assert.False(Vdf.RoundTrips(text, out _));
    }

    [Fact]
    public void Accepts_a_trailing_line_comment_after_a_pair()
    {
        var users = Vdf.Parse("\"users\"\n{\n\t\"Key\"\t\t\"v\" // note\n}\n").Find("users")!;
        Assert.Equal("v", users.FindValue("Key"));
    }

    [Theory]
    [InlineData("\"users\"\n{\n\t\"Key\"\t\t\"unterminated\n}\n")]   // no closing quote
    [InlineData("\"users\"\n{\n\t\"Key\"\t\t\"ok\" junk\n}\n")]      // trailing garbage
    [InlineData("\"users\"\n{\n\t\"Key\"\t\t\"trailing\\\"\n}\n")]   // escape eats the terminator
    public void Still_rejects_broken_quoting(string text)
    {
        Assert.Throws<FormatException>(() => Vdf.Parse(text));
    }
}
