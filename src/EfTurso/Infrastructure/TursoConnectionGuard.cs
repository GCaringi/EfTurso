using System.Data.Common;

#if TURSO_DATABASE
namespace EfTurso.Database.Infrastructure;
#else
namespace EfTurso.Infrastructure;
#endif

/// <summary>The one check, with the one message, for a <see cref="DbConnection"/> given to <c>UseTurso</c>.</summary>
internal static class TursoConnectionGuard
{
    /// <summary>The method that configures a context, for the messages.</summary>
#if TURSO_DATABASE
    internal const string UseMethod = "UseTursoDatabase";
#else
    internal const string UseMethod = "UseTurso";
#endif

    /// <exception cref="ArgumentNullException"><paramref name="connection"/> is <see langword="null"/>.</exception>
    /// <exception cref="NotSupportedException">The connection is not a <see cref="TursoConnection"/>, or it was created for the other engine.</exception>
    internal static void Require(DbConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);

        if (connection is not TursoConnection turso)
        {
            throw new NotSupportedException(
                $"{UseMethod}(DbConnection) requires an {typeof(TursoConnection).FullName}, but a {connection.GetType().Name} was provided.");
        }

        // One that the application created with its constructor can only reach a server.
        turso.Engine ??= ProviderEngine.Instance;
        if (turso.Engine != ProviderEngine.Instance)
        {
            throw new NotSupportedException(
                $"The connection was created for another engine. {UseMethod} works with the connections of {ProviderEngine.Instance.GetType().Assembly.GetName().Name}.");
        }
    }

    /// <summary>
    /// Refuses the formats that EF Core does not know. It writes a <see cref="Guid"/> or a <see cref="DateTime"/> into the SQL
    /// by itself, and translates the functions on dates, always for the default formats: with another one a query would not
    /// find the values that a parameter wrote.
    /// </summary>
    /// <exception cref="NotSupportedException">The connection string sets another format.</exception>
    internal static void RequireDefaultFormats(DbConnection connection)
    {
        if (connection is TursoConnection { Formats: var formats } && formats != TursoFormats.Default)
        {
            var key = formats.Guid != TursoFormats.Default.Guid ? TursoConnectionStringBuilder.GuidFormatKey
                : formats.DateTime != TursoFormats.Default.DateTime ? TursoConnectionStringBuilder.DateTimeFormatKey
                : TursoConnectionStringBuilder.DateTimeKindKey;
            throw new NotSupportedException(
                $"'{key}' in the connection string is for ADO.NET only: the SQL of EF Core would not match the values. "
                + "Remove it, and set a value converter on the property, for example HasConversion<byte[]>() for a Guid stored as a BLOB.");
        }
    }
}
