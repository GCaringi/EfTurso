#if !TURSO_DATABASE
using System.Linq.Expressions;
using EfTurso.Metadata.Internal;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Storage;

// ReSharper disable once CheckNamespace
namespace Microsoft.EntityFrameworkCore;

/// <summary>The search with a vector index of libSQL.</summary>
public static class TursoVectorSearchExtensions
{
    /// <summary>
    /// The rows whose vector is closest to <paramref name="question"/>, the closest first, found with the vector index of the
    /// property (<c>vector_top_k</c>) instead of reading the whole table.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The index is approximate: it can miss a row that is a little closer than another one. Rows without a vector are not found. On a
    /// SQLite file, which has no vector index, the search reads every row and is exact.
    /// </para>
    /// <para>
    /// What follows, such as <c>Where</c>, a join or a query filter of the model, works on the rows already found, so it can leave fewer than
    /// <paramref name="count"/>. It is a method of the <c>DbSet</c>, to be called at the start of a query and not inside a lambda.
    /// </para>
    /// </remarks>
    /// <typeparam name="TEntity">The type of the entity.</typeparam>
    /// <param name="source">The set to search.</param>
    /// <param name="vector">The property with the vector, such as <c>d => d.Embedding</c>. Its index has <c>IsVectorIndex</c>.</param>
    /// <param name="question">The vector to compare with, with the same number of values as the column.</param>
    /// <param name="count">How many rows to find, at least 1.</param>
    /// <exception cref="InvalidOperationException">The model has no vector index on the property, or more than one.</exception>
    public static IQueryable<TEntity> VectorSearch<TEntity>(
        this DbSet<TEntity> source, Expression<Func<TEntity, float[]?>> vector, float[] question, int count)
        where TEntity : class
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(vector);
        ArgumentNullException.ThrowIfNull(question);

        // libSQL crashes when it is asked for 0 rows.
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(count);

        if (vector.Body is not MemberExpression { Expression: ParameterExpression, Member.Name: var name }
            || source.EntityType.FindProperty(name) is not { } property)
        {
            throw new ArgumentException($"'{vector}' is not a property of {source.EntityType.DisplayName()} in the model.", nameof(vector));
        }

        var found = source.EntityType.GetIndexes()
            .Where(i => i.Properties is [var p] && p == property)
            .Select(i => (Index: i, Options: VectorIndexOptions.Read(i)))
            .Where(i => i.Options is not null)
            .ToList();
        if (found is not [var (index, options)])
        {
            throw new InvalidOperationException(
                found.Count == 0
                    ? $"{source.EntityType.DisplayName()}.{name} has no vector index in the model. Add HasIndex(e => e.{name}).IsVectorIndex(...), or order by EF.Functions.VectorDistanceCosine, which needs none."
                    : $"{source.EntityType.DisplayName()}.{name} has more than one vector index in the model, and the search cannot choose.");
        }

        var context = source.GetService<ICurrentDbContext>().Context;
        if (context.Database.GetDbConnection() is not TursoConnection connection)
        {
            throw new InvalidOperationException($"{nameof(VectorSearch)} needs a context with UseTurso.");
        }

        var helper = context.GetService<ISqlGenerationHelper>();
        var table = StoreObjectIdentifier.Create(source.EntityType, StoreObjectType.Table)
            ?? throw new InvalidOperationException($"{source.EntityType.DisplayName()} has no table.");
        var tableSql = Quote(table.Name);
        var column = Quote(property.GetColumnName(table)!);
        var cosine = options!.Metric == VectorMetric.Cosine;

        // _rowid_ and not the key: it is what the index gives back, and what a key of another type has too.
        var sql = connection.LocalPath is null
            ? $"SELECT * FROM {tableSql} WHERE _rowid_ IN (SELECT id FROM vector_top_k('{index.GetDatabaseName(table)}', {{0}}, {{1}}))"
            : $"SELECT * FROM {tableSql} WHERE {column} IS NOT NULL ORDER BY {(cosine ? "vector_distance_cos" : "vector_distance_l2")}({column}, {{0}}) LIMIT {{1}}";

        // Neither query promises an order to what is built on it.
        var bytes = ((TursoVectorTypeMapping)property.GetRelationalTypeMapping()).ToBytes(question);
        var rows = source.FromSqlRaw(sql, bytes, count);
        return cosine
            ? rows.OrderBy(e => EF.Functions.VectorDistanceCosine(EF.Property<float[]>(e, name), question))
            : rows.OrderBy(e => EF.Functions.VectorDistanceL2(EF.Property<float[]>(e, name), question));

        // FromSqlRaw reads the braces as the place of a parameter.
        string Quote(string identifier)
            => helper.DelimitIdentifier(identifier).Replace("{", "{{", StringComparison.Ordinal).Replace("}", "}}", StringComparison.Ordinal);
    }
}
#endif
