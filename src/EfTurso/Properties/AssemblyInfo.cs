using Microsoft.EntityFrameworkCore.Design;

// Lets `dotnet ef` locate the provider's design-time services (TursoDesignTimeServices),
// mirroring how the Sqlite provider declares its own. Without this, the design-time host
// silently skips provider design-time services and migrations lose Sqlite-specific
// annotations (e.g. Sqlite:Autoincrement).
#if TURSO_DATABASE
[assembly: DesignTimeProviderServices("EfTurso.Database.Design.Internal.TursoDesignTimeServices")]
#else
[assembly: DesignTimeProviderServices("EfTurso.Design.Internal.TursoDesignTimeServices")]
#endif
