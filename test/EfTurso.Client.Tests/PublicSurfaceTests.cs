using System.Reflection;

namespace EfTurso.Client.Tests;

/// <summary>
/// Guards the public API of <c>EfTurso.Client</c>: transport types are an implementation detail and must stay
/// internal (#41), every public type is a SemVer commitment.
/// </summary>
public class PublicSurfaceTests
{
    [Fact]
    public void Hrana_transport_types_are_not_public()
    {
        var publicTypes = typeof(TursoConnection).Assembly.GetExportedTypes().Select(t => t.Name).ToHashSet();

        foreach (var name in new[] { "HranaHttpClient", "HranaExecuteResult", "NamedArg", "HranaBatchStatement", "HranaStatementOutcome" })
        {
            Assert.DoesNotContain(name, publicTypes);
        }

        Assert.Contains("HranaException", publicTypes);
        Assert.Contains("TursoException", publicTypes);
    }

    [Fact]
    public void Every_public_type_is_in_the_namespace_of_the_package()
        => Assert.All(typeof(TursoConnection).Assembly.GetExportedTypes(), t => Assert.Equal("EfTurso.Client", t.Namespace));

    // One package for the applications that only use a server: no other library, and nothing native (#270).
    [Fact]
    public void The_library_only_references_the_runtime()
        => Assert.All(
            typeof(TursoConnection).Assembly.GetReferencedAssemblies(),
            a => Assert.True(a.Name!.StartsWith("System.", StringComparison.Ordinal), $"Unexpected reference: {a.Name}"));

    [Fact]
    public void No_public_member_exposes_a_transport_type()
    {
        var transport = new HashSet<string> { "HranaHttpClient", "HranaExecuteResult", "NamedArg", "HranaBatchStatement", "HranaStatementOutcome" };

        var leaks = typeof(TursoConnection).Assembly.GetExportedTypes()
            .SelectMany(t => t.GetMembers(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
            .Where(m => m is MethodBase or PropertyInfo or FieldInfo)
            .Where(m => Mentions(m, transport))
            .Select(m => $"{m.DeclaringType!.Name}.{m.Name}")
            .ToList();

        Assert.Empty(leaks);
    }

    private static bool Mentions(MemberInfo member, HashSet<string> names)
    {
        static bool Has(Type type, HashSet<string> names)
            => names.Contains(type.Name) || type.IsGenericType && type.GetGenericArguments().Any(a => Has(a, names));

        return member switch
        {
            MethodBase m => m.GetParameters().Any(p => Has(p.ParameterType, names))
                || m is MethodInfo mi && Has(mi.ReturnType, names),
            PropertyInfo p => Has(p.PropertyType, names),
            FieldInfo f => Has(f.FieldType, names),
            _ => false
        };
    }

    [Fact]
    public void Statement_outcome_is_either_a_result_or_an_error()
    {
        var result = new HranaExecuteResult([], [], [], 0, null);

        var ok = HranaStatementOutcome.Success(result);
        Assert.False(ok.IsError);
        Assert.Same(result, ok.Result);
        Assert.Null(ok.ErrorMessage);

        var failed = HranaStatementOutcome.Failure("boom");
        Assert.True(failed.IsError);
        Assert.Equal("boom", failed.ErrorMessage);
        Assert.Null(failed.Result);

        Assert.Throws<ArgumentNullException>(() => HranaStatementOutcome.Failure(null!));
        Assert.Throws<ArgumentNullException>(() => HranaStatementOutcome.Success(null!));
    }
}
