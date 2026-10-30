using Microsoft.EntityFrameworkCore.TestModels.UpdatesModel;
using Microsoft.EntityFrameworkCore.TestUtilities;
using EfTurso.FunctionalTests.TestUtilities;
using Xunit;

namespace Microsoft.EntityFrameworkCore.Update;

#nullable disable

/// <summary>
/// Fase 5 conformance: SaveChanges-based update pipeline (UpdatesModel) against Turso Cloud,
/// inheriting the official <c>UpdatesRelationalTestBase</c>. Mirrors <c>UpdatesSqliteTest</c> —
/// same two behavioral overrides (store-generated GUIDs unsupported, no identifier-length limit on
/// SQLite); SQL-baseline assertions are omitted.
/// </summary>
[Collection("Cloud")]
[Trait("Category", "CloudSmoke")]
[TursoCloudCondition]
public class TursoUpdatesTest(TursoUpdatesTest.TursoUpdatesFixture fixture)
    : UpdatesRelationalTestBase<TursoUpdatesTest.TursoUpdatesFixture>(fixture)
{
    public override Task Save_with_shared_foreign_key()
        // Store-generated guids are not supported (same as UpdatesSqliteTest)
        => Task.CompletedTask;

    public override void Identifiers_are_generated_correctly()
    {
        using var context = CreateContext();
        var entityType = context.Model.FindEntityType(
            typeof(
                LoginEntityTypeWithAnExtremelyLongAndOverlyConvolutedNameThatIsUsedToVerifyThatTheStoreIdentifierGenerationLengthLimitIsWorkingCorrectly
            ));
        Assert.Equal(
            "LoginEntityTypeWithAnExtremelyLongAndOverlyConvolutedNameThatIsUsedToVerifyThatTheStoreIdentifierGenerationLengthLimitIsWorkingCorrectly",
            entityType.GetTableName());
        Assert.Equal(
            "PK_LoginEntityTypeWithAnExtremelyLongAndOverlyConvolutedNameThatIsUsedToVerifyThatTheStoreIdentifierGenerationLengthLimitIsWorkingCorrectly",
            entityType.GetKeys().Single().GetName());
        Assert.Equal(
            "FK_LoginEntityTypeWithAnExtremelyLongAndOverlyConvolutedNameThatIsUsedToVerifyThatTheStoreIdentifierGenerationLengthLimitIsWorkingCorrectly_Profile_ProfileId_ProfileId1_ProfileId3_ProfileId4_ProfileId5_ProfileId6_ProfileId7_ProfileId8_ProfileId9_ProfileId10_ProfileId11_ProfileId12_ProfileId13_ProfileId14",
            entityType.GetForeignKeys().Single().GetConstraintName());
        Assert.Equal(
            "IX_LoginEntityTypeWithAnExtremelyLongAndOverlyConvolutedNameThatIsUsedToVerifyThatTheStoreIdentifierGenerationLengthLimitIsWorkingCorrectly_ProfileId_ProfileId1_ProfileId3_ProfileId4_ProfileId5_ProfileId6_ProfileId7_ProfileId8_ProfileId9_ProfileId10_ProfileId11_ProfileId12_ProfileId13_ProfileId14_ExtraProperty",
            entityType.GetIndexes().Single().GetDatabaseName());
    }

    public class TursoUpdatesFixture : UpdatesRelationalFixture
    {
        protected override ITestStoreFactory TestStoreFactory
            => TursoTestStoreFactory.Instance;

        protected override bool RecreateStore
            => true;
    }
}
