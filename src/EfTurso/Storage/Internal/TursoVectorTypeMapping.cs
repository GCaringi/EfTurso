using System.Buffers.Binary;
using System.Data;
using System.Data.Common;
using System.Globalization;
using System.Linq.Expressions;
using System.Reflection;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Storage;

#if TURSO_DATABASE
namespace EfTurso.Database.Storage.Internal;
#else
namespace EfTurso.Storage.Internal;
#endif

/// <summary>
/// This is an internal API that supports the EfTurso infrastructure and not
/// subject to the same compatibility standards as public APIs.
/// A <c>float[]</c> in a column <c>F32_BLOB(n)</c> (#281): the values one after the other, in 4 bytes each, which is what the
/// function <c>vector32</c> of libSQL and of Turso Database returns.
/// </summary>
/// <remarks>
/// The engines do not look at the number of values when a row is written. Only a search fails, later and for every row, so the
/// number is checked here before a value is sent. Public because a compiled model names it.
/// </remarks>
public class TursoVectorTypeMapping : RelationalTypeMapping
{
    /// <summary>The name of the type, without the number of values.</summary>
    public const string TypeName = "F32_BLOB";

    private static readonly MethodInfo GetBytes
        = typeof(DbDataReader).GetMethod(nameof(DbDataReader.GetFieldValue), [typeof(int)])!.MakeGenericMethod(typeof(byte[]));

    private static readonly MethodInfo FromBytesMethod = typeof(TursoVectorTypeMapping).GetMethod(nameof(FromBytes), [typeof(byte[])])!;

    private readonly int? _dimensions;

    /// <summary>For a column without a number of values, and for a compiled model.</summary>
    public static TursoVectorTypeMapping Default { get; } = new(TypeName);

    /// <param name="storeType"><c>F32_BLOB(n)</c>, or <c>F32_BLOB</c> for any number of values.</param>
    public TursoVectorTypeMapping(string storeType)
        : this(new RelationalTypeMappingParameters(
            new CoreTypeMappingParameters(typeof(float[]), comparer: new VectorComparer(), keyComparer: new VectorComparer()),
            storeType,
            dbType: System.Data.DbType.Binary))
    {
    }

    /// <summary>A copy with other parameters.</summary>
    protected TursoVectorTypeMapping(RelationalTypeMappingParameters parameters)
        : base(parameters)
        => _dimensions = TryParse(StoreType, out var dimensions) ? dimensions : null;

    /// <summary>Whether a type of a column is a vector of 32-bit numbers.</summary>
    /// <param name="storeType">The type of the column.</param>
    /// <param name="dimensions">The number of values, if the type has it.</param>
    public static bool TryParse(string? storeType, out int? dimensions)
    {
        dimensions = null;
        var type = storeType.AsSpan().Trim();
        if (!type.StartsWith(TypeName, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        type = type[TypeName.Length..].Trim();
        if (type.IsEmpty)
        {
            return true;
        }

        if (type is not ['(', .. var number, ')']
            || !int.TryParse(number, NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite, CultureInfo.InvariantCulture, out var count)
            || count <= 0)
        {
            return false;
        }

        dimensions = count;
        return true;
    }

    /// <summary>Reads a value of the database.</summary>
    /// <param name="value">The bytes.</param>
    /// <exception cref="InvalidCastException">It is not a vector of 32-bit numbers.</exception>
    public static float[] FromBytes(byte[] value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (value.Length % sizeof(float) != 0)
        {
            throw new InvalidCastException($"The database has a value of {value.Length} bytes, which is not a vector of 32-bit numbers ({TypeName}).");
        }

        var vector = new float[value.Length / sizeof(float)];
        for (var i = 0; i < vector.Length; i++)
        {
            vector[i] = BinaryPrimitives.ReadSingleLittleEndian(value.AsSpan(i * sizeof(float)));
        }

        return vector;
    }

    /// <summary>Whether two vectors have the same values. Public, like the next two, because a compiled model calls it.</summary>
    /// <param name="left">A vector.</param>
    /// <param name="right">Another vector.</param>
    public static bool AreEqual(float[]? left, float[]? right)
        => left is null ? right is null : right is not null && left.AsSpan().SequenceEqual(right);

    /// <summary>The hash code of the values.</summary>
    /// <param name="vector">The vector.</param>
    public static int GetHash(float[] vector)
    {
        ArgumentNullException.ThrowIfNull(vector);
        var hash = new HashCode();
        foreach (var value in vector)
        {
            hash.Add(value);
        }

        return hash.ToHashCode();
    }

    /// <summary>A copy, for the original values of an entity.</summary>
    /// <param name="vector">The vector.</param>
    public static float[] Copy(float[] vector)
    {
        ArgumentNullException.ThrowIfNull(vector);
        return [.. vector];
    }

    /// <inheritdoc />
    protected override RelationalTypeMapping Clone(RelationalTypeMappingParameters parameters)
        => new TursoVectorTypeMapping(parameters);

    /// <inheritdoc />
    protected override void ConfigureParameter(DbParameter parameter)
    {
        ArgumentNullException.ThrowIfNull(parameter);
        if (parameter.Value is float[] vector)
        {
            parameter.Value = ToBytes(vector);
        }
    }

    /// <inheritdoc />
    protected override string GenerateNonNullSqlLiteral(object value)
        => $"X'{Convert.ToHexString(ToBytes((float[])value))}'";

    /// <inheritdoc />
    public override MethodInfo GetDataReaderMethod()
        => GetBytes;

    /// <inheritdoc />
    public override Expression CustomizeDataReaderExpression(Expression expression)
        => Expression.Call(FromBytesMethod, expression);

    private byte[] ToBytes(float[] vector)
    {
        if (_dimensions is { } dimensions && vector.Length != dimensions)
        {
            throw new InvalidOperationException(
                $"The vector has {vector.Length} values, and the column has the type {StoreType}, for {dimensions} values.");
        }

        var bytes = new byte[vector.Length * sizeof(float)];
        for (var i = 0; i < vector.Length; i++)
        {
            BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(i * sizeof(float)), vector[i]);
        }

        return bytes;
    }

    // By value: the default one compares the reference, and SaveChanges would miss a number changed in place.
    private sealed class VectorComparer() : ValueComparer<float[]>(
        (left, right) => AreEqual(left, right), vector => GetHash(vector), vector => Copy(vector));
}
