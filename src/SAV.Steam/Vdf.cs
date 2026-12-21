using System.Text;

namespace SAV.Steam;

/// <summary>
/// A node in a Valve KeyValues document: either a leaf string or an ordered map.
/// Key order and casing are preserved, because SAV's safety gate requires that
/// parsing and re-serializing a Steam file reproduces it byte for byte.
/// </summary>
public sealed class VdfNode
{
    private readonly List<string> _order = [];
    private readonly Dictionary<string, VdfNode> _children = new(StringComparer.Ordinal);

    public string? Value { get; private set; }
    public bool IsLeaf => Value is not null;
    public IReadOnlyList<string> Keys => _order;

    public static VdfNode Leaf(string value) => new() { Value = value };
    public static VdfNode Map() => new();

    public VdfNode? this[string key] => _children.TryGetValue(key, out var n) ? n : null;

    /// <summary>
    /// Case-insensitive lookup. Steam has shipped two spellings of the same
    /// fields (<c>timestamp</c> vs <c>Timestamp</c>, <c>AutoLogin</c> vs
    /// <c>MostRecent</c>), so reads must never depend on casing.
    /// </summary>
    public VdfNode? Find(string key)
    {
        foreach (var k in _order)
            if (string.Equals(k, key, StringComparison.OrdinalIgnoreCase))
                return _children[k];
        return null;
    }

    public string? FindValue(string key) => Find(key)?.Value;

    public void Set(string key, VdfNode node)
    {
        if (!_children.ContainsKey(key)) _order.Add(key);
        _children[key] = node;
    }

    /// <summary>Replaces an existing leaf's value, matching the key case-insensitively. Returns the key actually changed.</summary>
    public string? SetExistingValue(string key, string value)
    {
        foreach (var k in _order)
        {
            if (!string.Equals(k, key, StringComparison.OrdinalIgnoreCase)) continue;
            _children[k].Value = value;
            return k;
        }
        return null;
    }
}

public static class Vdf
{
    /// <summary>Parses Valve KeyValues text. Throws <see cref="FormatException"/> on malformed input.</summary>
    /// <summary>
    /// The deepest nesting accepted. Steam's own files nest about five levels;
    /// this is generous by a factor of twenty and still far below anything that
    /// could threaten the stack in <see cref="Write"/>.
    /// </summary>
    public const int MaxNestingDepth = 100;

    public static VdfNode Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        var root = VdfNode.Map();
        var stack = new List<VdfNode> { root };
        string? pendingKey = null;
        var lineNumber = 0;

        foreach (var raw in text.Split('\n'))
        {
            lineNumber++;
            var line = raw.Trim('\r', ' ', '\t');
            if (line.Length == 0 || line.StartsWith("//", StringComparison.Ordinal)) continue;

            if (line == "{")
            {
                if (pendingKey is null) throw new FormatException("VDF: block with no key.");

                // Parse itself is iterative, so depth cannot overflow the
                // stack here. The bound is for what comes after: Write recurses
                // per level, and a graph this deep would take the process down
                // with a StackOverflowException, which cannot be caught. Real
                // Steam files nest about five deep. Threat A4 is a malicious or
                // corrupted loginusers.vdf, and "deeply nested" is the cheapest
                // hostile input there is to produce.
                if (stack.Count > MaxNestingDepth)
                    throw new FormatException($"VDF: nested deeper than {MaxNestingDepth} levels.");

                var child = VdfNode.Map();
                stack[^1].Set(pendingKey, child);
                stack.Add(child);
                pendingKey = null;
                continue;
            }
            if (line == "}")
            {
                if (stack.Count <= 1) throw new FormatException("VDF: unbalanced brace.");
                stack.RemoveAt(stack.Count - 1);
                continue;
            }

            if (TrySplitPair(line, out var key, out var value))
            {
                stack[^1].Set(key, VdfNode.Leaf(value));
                continue;
            }
            if (TrySingleKey(line, out key))
            {
                pendingKey = key;
                continue;
            }
            // The line NUMBER only. The earlier message interpolated the line
            // itself, so a malformed loginusers.vdf put a real account name
            // into an exception message -- and from there into errors.log and
            // any diagnostic report. Identifiers never belong in either.
            throw new FormatException($"VDF: malformed line {lineNumber}.");
        }

        if (stack.Count != 1) throw new FormatException("VDF: unclosed block.");
        return root;
    }

    /// <summary>Serializes with Steam's own layout: tab indent, two tabs between key and value.</summary>
    public static string Write(VdfNode node, int depth = 0)
    {
        var sb = new StringBuilder();
        WriteInto(sb, node, depth);
        return sb.ToString();
    }

    private static void WriteInto(StringBuilder sb, VdfNode node, int depth)
    {
        // Parse now refuses to build a graph deeper than this, so reaching it
        // means a graph assembled in code rather than parsed. Throwing beats
        // recursing into a StackOverflowException, which no caller can catch
        // and which takes the process with it.
        if (depth > MaxNestingDepth)
            throw new InvalidOperationException($"VDF: nested deeper than {MaxNestingDepth} levels.");

        var pad = new string('\t', depth);
        foreach (var key in node.Keys)
        {
            var child = node[key]!;
            if (child.IsLeaf)
            {
                sb.Append(pad).Append('"').Append(Escape(key)).Append("\"\t\t\"").Append(Escape(child.Value!)).Append("\"\n");
            }
            else
            {
                sb.Append(pad).Append('"').Append(Escape(key)).Append("\"\n").Append(pad).Append("{\n");
                WriteInto(sb, child, depth + 1);
                sb.Append(pad).Append("}\n");
            }
        }
    }

    /// <summary>
    /// Safety gate: proves that parse → write reproduces the file exactly. If it
    /// does not, the file uses a construct this parser does not model and SAV
    /// must refuse to write it.
    /// </summary>
    public static bool RoundTrips(string text, out string reason)
    {
        try
        {
            var produced = Write(Parse(text));
            var a = Normalise(text);
            var b = Normalise(produced);
            if (a == b) { reason = "byte-identical after normalising line endings"; return true; }
            reason = "serialized output differs from source";
            return false;
        }
        catch (FormatException ex)
        {
            reason = $"parse failed: {ex.Message}";
            return false;
        }
    }

    internal static string Normalise(string s) => s.Replace("\r\n", "\n").TrimEnd('\n');

    /// <summary>
    /// Reads one quoted token starting at <paramref name="start"/>, honouring
    /// Valve's backslash escapes, and reports where it ended.
    ///
    /// The first version of this parser searched for the next raw '"' and then
    /// rejected any value still containing one. That made a persona name with a
    /// quote in it — which Steam stores as \" — a parse failure for the WHOLE
    /// file, and the adapter turns a parse failure into an empty account list.
    /// One such name among a user's accounts therefore hid every account, with
    /// no error anywhere. Found by audit, not by use.
    /// </summary>
    private static bool TryReadQuoted(string line, int start, out string value, out int next)
    {
        value = string.Empty;
        next = start;
        if (start >= line.Length || line[start] != '"') return false;

        var sb = new StringBuilder();
        var i = start + 1;
        while (i < line.Length)
        {
            var c = line[i];
            if (c == '\\')
            {
                if (i + 1 >= line.Length) return false;   // trailing backslash
                var e = line[i + 1];
                switch (e)
                {
                    case '\\': sb.Append('\\'); break;
                    case '"': sb.Append('"'); break;
                    case 'n': sb.Append('\n'); break;
                    case 't': sb.Append('\t'); break;
                    case 'r': sb.Append('\r'); break;
                    default:
                        // An escape this parser does not model. Keep both
                        // characters verbatim rather than inventing a meaning:
                        // Write re-escapes the backslash, so RoundTrips then
                        // reports a difference and SAV refuses to write the
                        // file. Failing closed on an unknown construct is the
                        // safe direction; silently guessing is not.
                        sb.Append('\\').Append(e);
                        break;
                }
                i += 2;
                continue;
            }
            if (c == '"')
            {
                value = sb.ToString();
                next = i + 1;
                return true;
            }
            sb.Append(c);
            i++;
        }
        return false;   // unterminated
    }

    /// <summary>True if only whitespace, or a line comment, follows.</summary>
    private static bool IsOnlyTrailing(string line, int i)
    {
        while (i < line.Length && (line[i] == ' ' || line[i] == '\t')) i++;
        if (i >= line.Length) return true;
        return line[i] == '/' && i + 1 < line.Length && line[i + 1] == '/';
    }

    internal static bool TrySplitPair(string line, out string key, out string value)
    {
        key = value = string.Empty;
        if (!TryReadQuoted(line, 0, out key, out var afterKey)) return false;

        var i = afterKey;
        while (i < line.Length && (line[i] == ' ' || line[i] == '\t')) i++;
        if (i >= line.Length || line[i] != '"') return false;

        if (!TryReadQuoted(line, i, out value, out var afterValue)) return false;
        return IsOnlyTrailing(line, afterValue);
    }

    internal static bool TrySingleKey(string line, out string key)
    {
        key = string.Empty;
        return TryReadQuoted(line, 0, out key, out var after) && IsOnlyTrailing(line, after);
    }

    /// <summary>
    /// Inverse of the unescaping in <see cref="TryReadQuoted"/>, so that
    /// <see cref="RoundTrips"/> still means what it says.
    /// </summary>
    internal static string Escape(string s)
    {
        var needs = false;
        foreach (var c in s)
        {
            if (c is '\\' or '"' or '\n' or '\t' or '\r') { needs = true; break; }
        }
        if (!needs) return s;

        var sb = new StringBuilder(s.Length + 8);
        foreach (var c in s)
        {
            switch (c)
            {
                case '\\': sb.Append("\\\\"); break;
                case '"': sb.Append("\\\""); break;
                case '\n': sb.Append("\\n"); break;
                case '\t': sb.Append("\\t"); break;
                case '\r': sb.Append("\\r"); break;
                default: sb.Append(c); break;
            }
        }
        return sb.ToString();
    }
}

public static partial class VdfBlocks
{
    /// <summary>
    /// Reads a single named block out of a KeyValues stream and stops there,
    /// returning its text including the key line and braces. Empty if the key
    /// is not found.
    ///
    /// <para>This exists so that reading one block out of a large Steam file
    /// does not mean reading the whole file. <c>config.vdf</c> is the case that
    /// matters: SAV needs its <c>Accounts</c> name map, which on a real install
    /// is 423 bytes of a 63,969-byte file, with the <c>depots</c> block --
    /// depot decryption keys -- starting 233 bytes after Accounts ends. The
    /// previous code read to the end of the file and then used a slice,
    /// which pulled that material into memory to ignore it. CLAUDE.md allows
    /// reading the name map and forbids reading values, and having already
    /// loaded a secret is not the same as not having read it.</para>
    ///
    /// <para>Takes a <see cref="TextReader"/> rather than a path so it can be
    /// tested against a string, and so the caller owns the file handle and its
    /// sharing mode. The reader is left positioned at the end of the block and
    /// no further, which callers rely on; see <c>Lines</c> for why that is not
    /// free.</para>
    ///
    /// <para><b>Two ways this is not a parser, stated because a review found
    /// both and because the alternative to stating them is a caller assuming
    /// otherwise.</b></para>
    ///
    /// <para><i>First occurrence, not last.</i> A duplicate key is read
    /// first-wins, where <see cref="Vdf.Parse"/> is last-wins: a later
    /// definition replaces an earlier one, and a streaming reader cannot know a
    /// later one exists without reading to the end of the file, which is the
    /// one thing this method exists not to do. Steam does not write duplicate
    /// keys; this is a difference in principle, not a case anybody meets.</para>
    ///
    /// <para><i>Stricter, and failing closed.</i> Where a line sits between the
    /// key and its opening brace, Parse keeps the key pending across it and
    /// still opens the block; this stops and returns nothing. Likewise where
    /// the block nests deeper than <paramref name="maxDepth"/>. Both are
    /// deliberate. The rules that decide whether to keep reading run BEFORE the
    /// text is appended, and relaxing them to match Parse on files Steam does
    /// not write would widen the reader in the one direction that has now
    /// leaked three times. An empty result costs the caller a fallback name map
    /// and nothing else -- see <c>WindowsSteamAdapter.ReadAccountNameMap</c>,
    /// whose contract is already that an unreadable map yields unnamed
    /// accounts.</para>
    /// </summary>
    /// <param name="maxDepth">
    /// The deepest nesting the caller expects INSIDE the block, counting the
    /// block's own body as one. <c>config.vdf</c>'s <c>Accounts</c> is a map
    /// of entries each holding leaves, so it is 2.
    ///
    /// <para>Required rather than defaulted, because a default here is a
    /// decision nobody makes on purpose, and this parameter is the thing that
    /// stops the scan before it reads what it must not read. A depth that
    /// exceeds the caller's own schema means the file is not shaped the way
    /// the caller believes, and at that point reading further is reading
    /// somebody else's data.</para>
    /// </param>
    public static string ReadBlock(TextReader reader, string key, int maxDepth)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxDepth, 1);

        var block = new StringBuilder();
        var depth = 0;
        var inside = false;
        var complete = false;

        // The parser's own state, mirrored. Vdf.Parse opens a block only when
        // a bare key is waiting for one, and throws "block with no key"
        // otherwise. It starts true because the key line just matched is
        // exactly the bare key Parse would have left pending.
        var pendingKey = true;

        // A malformed block with no closing brace would grow `block` without
        // limit, and a file that never contains the key at all would be
        // scanned to its end -- which is the "read the whole file" behaviour
        // this method exists to avoid. The second bound is in characters
        // CONSUMED, not characters kept, so it applies to the search as well
        // as to the block. It matches WindowsSteamAdapter.MaxSteamFileBytes on
        // purpose: a file too large to open is also too large to scan.
        const int maxChars = 1_000_000;
        const long maxScanned = 32L * 1024 * 1024;

        foreach (var line in Lines(reader, maxScanned, maxChars))
        {
            var trimmed = line.Trim('\r', ' ', '\t');

            if (!inside)
            {
                // The parser accepts a key line only where it accepts a bare
                // key: the quoted key, then nothing but whitespace or a line
                // comment. Testing it with the parser's own predicate is the
                // point -- an earlier version tested StartsWith, which is a
                // rule of ReadBlock's own and more permissive than the parser
                // in exactly the direction that leaks.
                //
                // Ordinal, like the parser's own Set. config.vdf writes
                // `Accounts` and the caller asks for `Accounts`.
                if (!Vdf.TrySingleKey(trimmed, out var found)) continue;
                if (!string.Equals(found, key, StringComparison.Ordinal)) continue;

                inside = true;
                if (line.Length > maxChars) break;
                block.AppendLine(line);
                continue;
            }

            var structural = trimmed.Length > 0 && !trimmed.StartsWith("//", StringComparison.Ordinal);

            // Nothing has opened yet, so the first line that means anything
            // has to be the opening brace. This check comes BEFORE the append
            // on purpose: appending first and deciding afterwards is how the
            // material this method exists to avoid reading gets read.
            if (depth == 0 && structural && trimmed != "{") break;

            // Keep only what the parser would accept. Vdf.Parse stops at the
            // first line it cannot read; so does this.
            if (structural && trimmed != "{" && trimmed != "}"
                && !Vdf.TrySplitPair(trimmed, out _, out _)
                && !Vdf.TrySingleKey(trimmed, out _)) break;

            if (block.Length + line.Length > maxChars) break;
            block.AppendLine(line);

            if (!structural) continue;
            if (trimmed == "{")
            {
                if (!pendingKey) break;

                // The bound that closes the leak an independent review found.
                //
                // Depth here is counted RELATIVE to the block, and that is the
                // whole weakness: one level opened inside the block and never
                // closed shifts the count by one, so the block's own closing
                // brace reads as an inner closer and the scan runs on. In a
                // real config.vdf, where Accounts sits four levels deep, the
                // trailing closers at the end of the file then bring the count
                // back to zero -- so the scan does not merely overrun, it
                // marks the result COMPLETE and returns it, depots block and
                // decryption keys included. Reproduced through the production
                // FileStream/StreamReader: 260 characters returned for a file
                // Vdf.Parse rejects outright, with the key in them.
                //
                // No streaming reader can tell that an inner block was never
                // closed without reading to the end of the file, which is the
                // one thing this method exists not to do. So it stops relying
                // on balance alone and uses what the CALLER knows instead: the
                // block's own shape. Anything nested deeper than the caller's
                // schema is not the block being read, whatever the braces say,
                // and the scan ends there -- before the deeper material is
                // read, not after.
                if (depth >= maxDepth) break;

                pendingKey = false;
                depth++;
                continue;
            }
            if (trimmed == "}")
            {
                if (--depth <= 0) { complete = true; break; }
                continue;
            }

            // Only a bare key leaves a block waiting to be opened. A pair, a
            // closing brace, a blank line and a comment all leave the pending
            // key as it was, which is what Parse does too: it clears it in one
            // place only, where a brace consumes it.
            if (Vdf.TrySingleKey(trimmed, out _)) pendingKey = true;
        }

        if (!complete) return string.Empty;

        // The backstop, and the only part of this that is a guarantee rather
        // than a precaution.
        //
        // Everything above is a streaming decision made one line at a time,
        // and three rounds of this have now shown that such decisions can be
        // wrong in ways nobody has thought of. This one is not streaming: the
        // text about to be handed back is small, bounded by maxChars, and can
        // simply be parsed. If it is not exactly one block under the name that
        // was asked for, it is not what the caller asked for and none of it is
        // returned.
        //
        // Parsing it is not on its own enough, and the first version of this
        // backstop claimed otherwise. I wrote that it caught the overrun even
        // with the depth bound removed, on the grounds that the leak "parses to
        // an Accounts block that never closes". That was wrong, and a review
        // caught it before the next re-verification did. What my probe saw
        // Parse reject was the whole FILE; the text actually returned is a
        // different thing. It cannot be unbalanced: `complete` is set only when
        // depth comes back to zero, so whatever is returned is brace-balanced
        // by construction, it starts with the key line, and every line in it
        // already passed the parser's own predicates. Parse therefore accepts
        // it as exactly one Accounts block. Measured on the grid with the
        // depth bound reverted and this check in place: 20 cases still leaked.
        //
        // So the check is depth as well as shape, which is the property the
        // leak actually violates. The overrun swallows a level -- the block's
        // own closing brace is consumed as an inner one -- so the tree it
        // parses to is nested one deeper than the caller's schema allows, and
        // the depot key sits at that extra level. Measuring the parsed tree
        // catches it without knowing anything about which lines carried a
        // brace, which is the point: the streaming pass can be wrong in a way
        // nobody has thought of and this still holds.
        //
        // Belt and braces on purpose -- the belt is not reading the material,
        // the braces are not returning it -- because CLAUDE.md's standard is
        // that having loaded a secret is not the same as not having read it,
        // and only the belt satisfies that.
        //
        // The two are now independent implementations of the SAME bound, one
        // streaming and one over the parsed tree, so no test can separate them
        // through the public API: a file that trips one trips the other. The
        // only way to know each holds is to revert the other and run the grid,
        // which is a manual procedure and is written down in CLAUDE.md. Done
        // on this change, both directions: depth bound out, grid green;
        // depth bound and the \n-only splitter both out, grid green.
        try
        {
            var parsed = Vdf.Parse(block.ToString());
            if (parsed.Keys.Count != 1) return string.Empty;
            if (!string.Equals(parsed.Keys[0], key, StringComparison.Ordinal)) return string.Empty;

            var body = parsed[parsed.Keys[0]];
            if (body is null || MapDepth(body) > maxDepth) return string.Empty;
        }
        catch (FormatException)
        {
            return string.Empty;
        }

        return block.ToString();

        // On why there is no brace-counting helper here any more.
        //
        // There were three versions of one. The first counted every '{' and
        // '}' in the line, so a single '{' inside a quoted account name meant
        // the count never returned to zero: the scan ran past the block's real
        // end and pulled the following `depots` block -- depot decryption keys
        // -- into the returned string. A '}' in a value did the reverse,
        // truncating the block and silently dropping later account names.
        //
        // The second version made the counting quote-aware, which fixed those
        // two and left the same hole open for anything else that can carry a
        // brace: a '{' in a '//' comment, one in a '/* */' comment, and one on
        // the continuation of a quoted value, since a per-line counter resets
        // its quote state at every newline. A third audit found all three. The
        // lesson was not "handle comments too": it was that a second,
        // more-permissive idea of where a block ends will keep disagreeing
        // with the parser in ways nobody has thought of yet.
        //
        // The third version applied the parser's structure rule and stopped
        // there, which was most of the way and was reported as all of it. A
        // re-verification found two vectors still open, both of them lines the
        // parser rejects outright. The rule now is the whole of the parser's:
        // its structure AND its rejection, and a complete block or nothing.
        // That invariant is checkable against Vdf.Parse itself on generated
        // input, which is what VdfBlockGridTests does, rather than against a
        // list of vectors somebody thought of -- the method that produced the
        // premature all-clear.
        //
        // This matters because of what sits 233 bytes past the Accounts block
        // in a real config.vdf. CLAUDE.md allows reading the name map and
        // forbids reading values, and "it was loaded but ignored" is not a
        // defence this project accepts.
    }

    /// <summary>
    /// The file's lines, split on <c>\n</c> and nothing else -- the same split
    /// <see cref="Vdf.Parse"/> makes.
    ///
    /// <para>This replaced <see cref="TextReader.ReadLine"/>, and the reason
    /// is a leak. ReadLine ends a line at <c>\r</c>, <c>\n</c> or
    /// <c>\r\n</c>; Parse splits on <c>\n</c> alone and then trims <c>\r</c>
    /// off the ends. So <c>"k"\r{</c> is ONE malformed line to the parser and
    /// TWO lines -- a bare key, then an opening brace -- to a reader using
    /// ReadLine. That is a nesting level the parser never opens, arriving
    /// through the tokenizer rather than through anything this method
    /// inspects, and it carried the depots block out with it. An independent
    /// review suspected it; it reproduced at 241 characters.</para>
    ///
    /// <para>Two bounds, for the two ways reading a file by hand runs away. A
    /// file with no <c>\n</c> in it at all is a single line, so the line
    /// itself is capped; and the total consumed is capped, which bounds the
    /// search for a key that is not there.</para>
    ///
    /// <para>One character at a time, not a block at a time, and that is not an
    /// oversight. A first version filled a <c>char[4096]</c>, which read up to
    /// four kilobytes PAST the block's closing brace before the caller had
    /// decided it was done -- and in a real <c>config.vdf</c> the depots block
    /// begins a couple of hundred bytes after Accounts ends. The existing test
    /// that the remainder of the stream still holds <c>depots</c> caught it.
    /// ReadBlock's contract is that it leaves the reader positioned at the end
    /// of the block and no further.
    ///
    /// <para>An audit was right to narrow the claim that used to end this
    /// paragraph: "callers downstream of it rely on that". None do.
    /// <c>ReadAccountNameMap</c> disposes the reader on the statement after the
    /// call, and it is the only production caller. The contract is kept because
    /// it is the honest description of a method whose entire purpose is not
    /// reading material it is forbidden to read, and because the four-kilobyte
    /// read-ahead pulled the depot block into memory on every single call. Only
    /// a test depends on the position; the reason is the material.</para>
    ///
    /// <para>There is no I/O cost here: the <see cref="StreamReader"/> the
    /// caller supplies has its own buffer, so each call is an index into it,
    /// and this is the same read-ahead <see cref="TextReader.ReadLine"/> did
    /// before.</para>
    /// </summary>
    private static IEnumerable<string> Lines(TextReader reader, long maxScanned, int maxLine)
    {
        var line = new StringBuilder();
        var scanned = 0L;

        int next;
        while ((next = reader.Read()) >= 0)
        {
            if (++scanned > maxScanned) yield break;

            var c = (char)next;
            if (c == '\n')
            {
                yield return line.ToString();
                line.Clear();
                continue;
            }

            if (line.Length >= maxLine) yield break;
            line.Append(c);
        }

        if (line.Length > 0) yield return line.ToString();
    }

    /// <summary>
    /// How many levels of map a node is, counting itself as one and leaves as
    /// none. A well-formed <c>Accounts</c> block is 2: the block, then each
    /// account entry, whose contents are all leaves.
    ///
    /// <para>Recursion is safe here without a depth guard of its own, because
    /// the only caller has already had the text through
    /// <see cref="Vdf.Parse"/>, which refuses anything past
    /// <see cref="Vdf.MaxNestingDepth"/>.</para>
    /// </summary>
    private static int MapDepth(VdfNode node)
    {
        if (node.IsLeaf) return 0;

        var deepest = 0;
        foreach (var child in node.Keys)
        {
            var inner = node[child];
            if (inner is null) continue;

            var depth = MapDepth(inner);
            if (depth > deepest) deepest = depth;
        }

        return deepest + 1;
    }

}
