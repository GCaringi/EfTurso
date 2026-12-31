using System.Globalization;

namespace EfTurso.Client;

/// <summary>How <c>Mode</c> of the connection string opens a local file.</summary>
public enum TursoOpenMode
{
    /// <summary>Reads and writes, and creates the file if it does not exist. The default.</summary>
    ReadWriteCreate,

    /// <summary>Reads and writes a file that has to exist.</summary>
    ReadWrite,

    /// <summary>Only reads a file that has to exist.</summary>
    ReadOnly,

    /// <summary>A database in memory, which lives as long as its connection. The same as <c>Data Source=:memory:</c>.</summary>
    Memory,
}

/// <summary>How <c>Guid Format</c> of the connection string stores a <see cref="Guid"/>.</summary>
public enum TursoGuidFormat
{
    /// <summary>Text, in upper case. The default, and the format of EF Core.</summary>
    Text,

    /// <summary>A BLOB with the 16 bytes of <see cref="Guid.ToByteArray()"/>.</summary>
    Blob,
}

/// <summary>
/// How <c>DateTime Format</c> of the connection string stores a <see cref="DateTime"/> and a <see cref="DateTimeOffset"/>.
/// The numbers count from an instant in UTC.
/// </summary>
public enum TursoDateTimeFormat
{
    /// <summary>Text such as <c>2026-12-31 08:30:00.1234567</c>. The default, and the format of EF Core. A number is read as a Julian day.</summary>
    Text,

    /// <summary>The days of the Julian calendar, as the function <c>julianday</c> of SQLite, to the millisecond.</summary>
    JulianDay,

    /// <summary>The whole seconds from 1 January 1970, as the function <c>unixepoch</c> of SQLite.</summary>
    UnixSeconds,

    /// <summary>The whole milliseconds from 1 January 1970.</summary>
    UnixMilliseconds,
}

/// <summary>The formats of a connection string: how values are written, and how the same values are read back.</summary>
internal sealed record TursoFormats(TursoGuidFormat Guid, TursoDateTimeFormat DateTime, DateTimeKind Kind)
{
    /// <summary>What Microsoft.Data.Sqlite and EF Core use.</summary>
    public static readonly TursoFormats Default = new(TursoGuidFormat.Text, TursoDateTimeFormat.Text, DateTimeKind.Unspecified);

    private const string DateTimeText = "yyyy-MM-dd HH:mm:ss.FFFFFFF";
    private const string DateTimeOffsetText = "yyyy-MM-dd HH:mm:ss.FFFFFFFzzz";

    private const double MillisecondsPerDay = 86400000;
    private const long JulianMillisecondsOfYearOne = 148731163200000;

    public HranaValue Write(Guid value)
        => Guid == TursoGuidFormat.Blob
            ? HranaValue.Blob(value.ToByteArray())
            : HranaValue.Text(value.ToString().ToUpperInvariant());

    public HranaValue Write(DateTime value)
    {
        if (DateTime != TursoDateTimeFormat.Text)
        {
            // A value of an unknown kind is in the one of the connection string, or in UTC.
            var isLocal = value.Kind == DateTimeKind.Local || (value.Kind == DateTimeKind.Unspecified && Kind == DateTimeKind.Local);
            return WriteNumber(isLocal ? value.ToUniversalTime() : value);
        }

        var clock = (Kind, value.Kind) switch
        {
            (DateTimeKind.Utc, DateTimeKind.Local) => value.ToUniversalTime(),
            (DateTimeKind.Local, DateTimeKind.Utc) => value.ToLocalTime(),
            _ => value,
        };
        return HranaValue.Text(clock.ToString(DateTimeText, CultureInfo.InvariantCulture));
    }

    public HranaValue Write(DateTimeOffset value)
        => DateTime == TursoDateTimeFormat.Text
            ? HranaValue.Text(value.ToString(DateTimeOffsetText, CultureInfo.InvariantCulture))
            : WriteNumber(value.UtcDateTime);

    private HranaValue WriteNumber(DateTime utc)
    {
        var instant = new DateTimeOffset(utc.Ticks, TimeSpan.Zero);
        return DateTime switch
        {
            TursoDateTimeFormat.UnixSeconds => HranaValue.Integer(instant.ToUnixTimeSeconds()),
            TursoDateTimeFormat.UnixMilliseconds => HranaValue.Integer(instant.ToUnixTimeMilliseconds()),

            // Whole milliseconds divided once, as SQLite does: the same instant is then the same number.
            _ => HranaValue.Float(((utc.Ticks / TimeSpan.TicksPerMillisecond) + JulianMillisecondsOfYearOne) / MillisecondsPerDay),
        };
    }

    public Guid ReadGuid(object value)
        => value switch
        {
            byte[] { Length: 16 } bytes when Guid == TursoGuidFormat.Blob => new Guid(bytes),
            byte[] bytes => throw new FormatException(
                $"A BLOB of {bytes.Length} bytes is not a Guid. For the 16 bytes of Guid.ToByteArray() set 'Guid Format=Blob' in the connection string."),
            _ => System.Guid.Parse(Convert.ToString(value, CultureInfo.InvariantCulture)!),
        };

    public DateTime ReadDateTime(object value)
    {
        if (value is long or double)
        {
            var utc = ReadNumber(value);
            return Kind switch
            {
                DateTimeKind.Utc => System.DateTime.SpecifyKind(utc, DateTimeKind.Utc),
                DateTimeKind.Local => System.DateTime.SpecifyKind(utc, DateTimeKind.Utc).ToLocalTime(),
                _ => utc,
            };
        }

        // Unspecified, unless the text has an offset or a Z.
        var parsed = System.DateTime.Parse(
            Convert.ToString(value, CultureInfo.InvariantCulture)!, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
        return (Kind, parsed.Kind) switch
        {
            (DateTimeKind.Unspecified, _) => parsed,
            (_, DateTimeKind.Unspecified) => System.DateTime.SpecifyKind(parsed, Kind),
            (DateTimeKind.Utc, _) => parsed.ToUniversalTime(),
            _ => parsed.ToLocalTime(),
        };
    }

    /// <summary>Without an offset the value is in UTC, unless the connection string says that dates are local.</summary>
    public DateTimeOffset ReadDateTimeOffset(object value)
        => value is long or double
            ? new DateTimeOffset(ReadNumber(value), TimeSpan.Zero)
            : DateTimeOffset.Parse(
                Convert.ToString(value, CultureInfo.InvariantCulture)!, CultureInfo.InvariantCulture,
                Kind == DateTimeKind.Local ? DateTimeStyles.AssumeLocal : DateTimeStyles.AssumeUniversal);

    // In UTC, with the kind Unspecified.
    private DateTime ReadNumber(object value)
    {
        var number = Convert.ToDouble(value, CultureInfo.InvariantCulture);
        return DateTime switch
        {
            TursoDateTimeFormat.UnixSeconds => value is long seconds
                ? DateTimeOffset.FromUnixTimeSeconds(seconds).DateTime
                : DateTimeOffset.UnixEpoch.AddSeconds(number).DateTime,
            TursoDateTimeFormat.UnixMilliseconds => value is long milliseconds
                ? DateTimeOffset.FromUnixTimeMilliseconds(milliseconds).DateTime
                : DateTimeOffset.UnixEpoch.AddMilliseconds(number).DateTime,
            _ => FromJulianDay(number),
        };
    }

    private static DateTime FromJulianDay(double julianDay)
    {
        // Same algorithm as Microsoft.Data.Sqlite (from SQLite's date.c). The names below replace the one-letter
        // ones of date.c: iJD = julianMs, Z = dayNumber, A = centuryStep, B = shifted, C = yearStep, D = leapDays,
        // E = monthStep, X1 = monthDays.
        var julianMs = (long)(julianDay * 86400000.0 + 0.5);
        var dayNumber = (int)((julianMs + 43200000) / 86400000);
        var centuryStep = (int)((dayNumber - 1867216.25) / 36524.25);
        centuryStep = dayNumber + 1 + centuryStep - (centuryStep / 4);
        var shifted = centuryStep + 1524;
        var yearStep = (int)((shifted - 122.1) / 365.25);
        var leapDays = (36525 * (yearStep & 32767)) / 100;
        var monthStep = (int)((shifted - leapDays) / 30.6001);
        var monthDays = (int)(30.6001 * monthStep);
        var day = shifted - leapDays - monthDays;
        var month = monthStep < 14 ? monthStep - 1 : monthStep - 13;
        var year = month > 2 ? yearStep - 4716 : yearStep - 4715;

        var secondOfDay = (int)((julianMs + 43200000) % 86400000);
        var fracSecond = secondOfDay / 1000.0;
        secondOfDay = (int)fracSecond;
        fracSecond -= secondOfDay;
        var hour = secondOfDay / 3600;
        secondOfDay -= hour * 3600;
        var minute = secondOfDay / 60;
        fracSecond += secondOfDay - minute * 60;

        var second = (int)fracSecond;
        var millisecond = (int)Math.Round((fracSecond - second) * 1000.0);

        return new DateTime(year, month, day, hour, minute, second, millisecond);
    }
}
