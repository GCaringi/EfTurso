using System.Globalization;

namespace EfTurso.Client;

/// <summary>
/// Converts a REAL value (a <see cref="double"/>) to <see cref="decimal"/> keeping 15 significant digits, on every
/// .NET version (#163).
/// </summary>
/// <remarks>
/// Decimals computed by a query come back as REAL. Up to .NET 10 the runtime rounds to 15 significant digits when it
/// converts a <see cref="double"/>, so <c>1.23</c> gives <c>1.23</c>. Since .NET 11 it converts the exact binary
/// value, and the same <c>1.23</c> gives <c>1.229999999999999982236431606</c>.
/// </remarks>
internal static class RealToDecimal
{
    // Asks the runtime instead of checking its version. The value is parsed so that the compiler cannot fold the
    // conversion: the answer must come from the runtime the application runs on, not from the SDK that built us.
    private static readonly bool _runtimeRounds =
        Convert.ToDecimal(double.Parse("1.23", CultureInfo.InvariantCulture)) == 1.23m;

    /// <exception cref="OverflowException">The value is not finite or is too large for a <see cref="decimal"/>.</exception>
    public static decimal Convert15(double value)
        => _runtimeRounds || !double.IsFinite(value) ? Convert.ToDecimal(value) : Round15(value);

    /// <summary>
    /// The rounding for the runtimes that do not do it. It is not used where the runtime still rounds, because the two
    /// can differ by one unit in the 15th digit and the results there must not change.
    /// </summary>
    internal static decimal Round15(double value)
    {
        Span<char> text = stackalloc char[32]; // "G15" needs 22 at most: sign, 15 digits, point, E-308
        var written = value.TryFormat(text, out var length, "G15", CultureInfo.InvariantCulture);
        return written
            ? decimal.Parse(text[..length], NumberStyles.Float, CultureInfo.InvariantCulture)
            : throw new InvalidOperationException("The value could not be formatted.");
    }
}
