using Xunit;

namespace Turso.EntityFrameworkCore.FunctionalTests;

/// <summary>
/// Serializes all cloud-gated test classes: they share one physical Turso Cloud database
/// (TURSO_URL/TURSO_TOKEN) and each drops/recreates the same fixed schema, so they must
/// never run in parallel. Decorate a cloud test class with [Collection("Cloud")].
/// </summary>
[CollectionDefinition("Cloud")]
public sealed class CloudCollection
{
}
