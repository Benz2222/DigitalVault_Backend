using System.Reflection;
using DigitalVault.BLL.Common;
using DigitalVault.DAL.Context;

namespace DigitalVault.Tests.Architecture;

public sealed class LayerDependencyTests
{
    private static readonly Assembly Api = typeof(Program).Assembly;
    private static readonly Assembly Bll = typeof(IClock).Assembly;
    private static readonly Assembly Dal = typeof(AppDbContext).Assembly;
    private const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

    private static IEnumerable<Type> LoadableTypes(Assembly a)
    {
        try { return a.GetTypes(); }
        catch (ReflectionTypeLoadException e) { return e.Types.Where(t => t is not null)!; }
    }

    private static bool IsDal(Type t)
    {
        while (t.HasElementType) t = t.GetElementType()!;
        if (t.IsGenericType && t.GetGenericArguments().Any(IsDal)) return true;
        return t.Namespace?.StartsWith("DigitalVault.DAL", StringComparison.Ordinal) == true;
    }

    [Fact]
    public void Api_Assembly_DoesNotReferenceDal()
        => Assert.DoesNotContain(Api.GetReferencedAssemblies(), r => r.Name == "DigitalVault.DAL");

    [Fact]
    public void Api_Types_DoNotUseDalTypesInCtorsOrFields()
    {
        var violations = new List<string>();
        foreach (var type in LoadableTypes(Api))
        {
            foreach (var f in type.GetFields(All).Where(f => IsDal(f.FieldType)))
                violations.Add($"{type.FullName}.{f.Name}");
            foreach (var c in type.GetConstructors(All))
                foreach (var p in c.GetParameters().Where(p => IsDal(p.ParameterType)))
                    violations.Add($"{type.FullName}.ctor({p.Name})");
        }

        Assert.Empty(violations);
    }

    [Fact]
    public void Bll_Assembly_DoesNotReferenceAspNetCore()
        => Assert.DoesNotContain(Bll.GetReferencedAssemblies(),
            r => r.Name!.StartsWith("Microsoft.AspNetCore", StringComparison.Ordinal));

    [Fact]
    public void Dal_Assembly_DoesNotReferenceBllOrApi()
        => Assert.DoesNotContain(Dal.GetReferencedAssemblies(),
            r => r.Name is "DigitalVault.BLL" or "DigitalVault.API");

    [Fact]
    public void Api_Assembly_DoesNotReferenceEfCoreOrSqlClient()
        => Assert.DoesNotContain(Api.GetReferencedAssemblies(), r =>
            r.Name!.StartsWith("Microsoft.EntityFrameworkCore", StringComparison.Ordinal) ||
            r.Name.StartsWith("Microsoft.Data.SqlClient", StringComparison.Ordinal));

    [Fact]
    public void Bll_OnlyTransactionManager_DependsOnUnitOfWork()
    {
        var uowType = typeof(DigitalVault.DAL.Transactions.IUnitOfWork);
        static Type Root(Type t) { while (t.DeclaringType is not null) t = t.DeclaringType; return t; }
        static bool Uses(Type t, Type uow)
        {
            while (t.HasElementType) t = t.GetElementType()!;
            return t == uow || (t.IsGenericType && t.GetGenericArguments().Any(a => Uses(a, uow)));
        }

        var violations = new List<string>();
        foreach (var type in LoadableTypes(Bll).Where(t => Root(t) != typeof(DigitalVault.BLL.Services.Common.TransactionManager)))
        {
            foreach (var f in type.GetFields(All).Where(f => Uses(f.FieldType, uowType)))
                violations.Add($"{type.FullName}.{f.Name}");
            foreach (var p in type.GetProperties(All).Where(p => Uses(p.PropertyType, uowType)))
                violations.Add($"{type.FullName}.{p.Name}");
            foreach (var m in type.GetMethods(All).Cast<MethodBase>().Concat(type.GetConstructors(All)))
            {
                if (m is MethodInfo mi && Uses(mi.ReturnType, uowType)) violations.Add($"{type.FullName}.{m.Name} (return)");
                foreach (var p in m.GetParameters().Where(p => Uses(p.ParameterType, uowType)))
                    violations.Add($"{type.FullName}.{m.Name}({p.Name})");
            }
        }

        Assert.Empty(violations);
    }

    [Fact]
    public void Bll_Dtos_DoNotExposeDalTypes()
    {
        var violations = new List<string>();
        foreach (var type in LoadableTypes(Bll).Where(t => t.Namespace?.StartsWith("DigitalVault.BLL.DTOs", StringComparison.Ordinal) == true))
        {
            foreach (var p in type.GetProperties(All).Where(p => IsDal(p.PropertyType)))
                violations.Add($"{type.FullName}.{p.Name}");
            foreach (var c in type.GetConstructors(All))
                foreach (var p in c.GetParameters().Where(p => IsDal(p.ParameterType)))
                    violations.Add($"{type.FullName}.ctor({p.Name})");
        }

        Assert.Empty(violations);
    }
}
