using System.Globalization;

namespace SAV.Updates;

/// <summary>
/// A stable release number, MAJOR.MINOR.PATCH, compared as numbers.
///
/// <para>Compared numerically on purpose: as strings "1.0.10" sorts BELOW
/// "1.0.9", which would offer a downgrade as an update. Build metadata after
/// '+' (the running executable reports <c>1.0.2+621be95...</c>) is ignored,
/// as SemVer says it must be. A pre-release suffix after '-' is rejected:
/// the stable channel never offers one, and a version this type cannot
/// represent exactly is not a version SAV will act on.</para>
/// </summary>
public readonly record struct ReleaseVersion(int Major, int Minor, int Patch)
    : IComparable<ReleaseVersion>
{
    public static bool TryParse(string? text, out ReleaseVersion version)
    {
        version = default;
        if (string.IsNullOrWhiteSpace(text) || text.Length > 64) return false;

        var core = text.Trim();
        var plus = core.IndexOf('+', StringComparison.Ordinal);
        if (plus >= 0) core = core[..plus];
        if (core.Contains('-', StringComparison.Ordinal)) return false;   // pre-release

        var parts = core.Split('.');
        // Windows file versions have four parts (1.0.2.0); accept a trailing
        // ".0" only, so 1.0.2.0 reads as 1.0.2 and 1.0.2.7 is refused rather
        // than silently truncated.
        if (parts.Length == 4 && parts[3] == "0") parts = parts[..3];
        if (parts.Length != 3) return false;

        Span<int> n = stackalloc int[3];
        for (var i = 0; i < 3; i++)
        {
            var p = parts[i];
            if (p.Length is 0 or > 9) return false;
            if (p.Length > 1 && p[0] == '0') return false;               // no leading zeros
            foreach (var c in p) if (c is < '0' or > '9') return false;   // ASCII digits only
            n[i] = int.Parse(p, NumberStyles.None, CultureInfo.InvariantCulture);
        }

        version = new ReleaseVersion(n[0], n[1], n[2]);
        return true;
    }

    public static ReleaseVersion Parse(string text) =>
        TryParse(text, out var v) ? v : throw new FormatException("not a stable release version");

    public int CompareTo(ReleaseVersion other)
    {
        var c = Major.CompareTo(other.Major);
        if (c != 0) return c;
        c = Minor.CompareTo(other.Minor);
        return c != 0 ? c : Patch.CompareTo(other.Patch);
    }

    public static bool operator <(ReleaseVersion a, ReleaseVersion b) => a.CompareTo(b) < 0;
    public static bool operator >(ReleaseVersion a, ReleaseVersion b) => a.CompareTo(b) > 0;
    public static bool operator <=(ReleaseVersion a, ReleaseVersion b) => a.CompareTo(b) <= 0;
    public static bool operator >=(ReleaseVersion a, ReleaseVersion b) => a.CompareTo(b) >= 0;

    public override string ToString() =>
        string.Create(CultureInfo.InvariantCulture, $"{Major}.{Minor}.{Patch}");
}
