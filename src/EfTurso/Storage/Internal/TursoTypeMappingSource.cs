// EF1001 is suppressed in this file on purpose: it derives from an internal type of the Sqlite provider
// (see TursoQueryTranslationPostprocessor for the rationale, #22).
#pragma warning disable EF1001

using Microsoft.EntityFrameworkCore.Sqlite.Storage.Internal;
using Microsoft.EntityFrameworkCore.Storage;

#if TURSO_DATABASE
namespace EfTurso.Database.Storage.Internal;
#else
namespace EfTurso.Storage.Internal;
#endif

/// <summary>
/// This is an internal API that supports the EfTurso infrastructure and not
/// subject to the same compatibility standards as public APIs.
/// The types of the Sqlite provider, and vectors (#281).
/// </summary>
public class TursoTypeMappingSource(TypeMappingSourceDependencies dependencies, RelationalTypeMappingSourceDependencies relationalDependencies)
    : SqliteTypeMappingSource(dependencies, relationalDependencies)
{
    /// <inheritdoc />
    protected override RelationalTypeMapping? FindMapping(in RelationalTypeMappingInfo mappingInfo)
        => (mappingInfo.ClrType is null || mappingInfo.ClrType == typeof(float[]))
            && mappingInfo.StoreTypeName is { } storeType
            && TursoVectorTypeMapping.TryParse(storeType, out _)
                ? new TursoVectorTypeMapping(storeType)
                : base.FindMapping(mappingInfo);
}
