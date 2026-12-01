using System.Reflection;
using DigitalVault.DAL.Context;
using DigitalVault.DAL.Enums;

namespace DigitalVault.Tests.Model;

/// <summary>
/// M8: <c>SqlDialect</c> is internal to the DAL (no InternalsVisibleTo), so it is exercised through reflection.
/// </summary>
public sealed class SqlDialectTests
{
    private const string SqlServer = "Microsoft.EntityFrameworkCore.SqlServer";
    private const string Npgsql = "Npgsql.EntityFrameworkCore.PostgreSQL";

    private static readonly Type DialectType =
        typeof(AppDbContext).Assembly.GetType("DigitalVault.DAL.Context.SqlDialect", throwOnError: true)!;

    private static object For(string? provider)
    {
        try
        {
            return DialectType.GetMethod("For", BindingFlags.Public | BindingFlags.Static)!.Invoke(null, [provider])!;
        }
        catch (TargetInvocationException ex)
        {
            throw ex.InnerException!;
        }
    }

    private static object? Call(object dialect, string method, params object?[] args)
    {
        var m = DialectType.GetMethods(BindingFlags.Public | BindingFlags.Instance)
            .Single(x => x.Name == method && !x.IsGenericMethodDefinition && x.GetParameters().Length == args.Length
                && x.GetParameters().Select((p, i) => args[i] is null || p.ParameterType.IsInstanceOfType(args[i])).All(b => b));
        try
        {
            return m.Invoke(dialect, args);
        }
        catch (TargetInvocationException ex)
        {
            throw ex.InnerException!;
        }
    }

    private static string S(object dialect, string method, params object?[] args) => (string)Call(dialect, method, args)!;

    private static string Generic(object dialect, string method, Type enumType, params object?[] args)
    {
        var m = DialectType.GetMethods(BindingFlags.Public | BindingFlags.Instance)
            .Single(x => x.Name == method && x.IsGenericMethodDefinition && x.GetParameters().Length == args.Length
                && (method == "InEnum" || x.GetParameters()[1].ParameterType.IsGenericType))
            .MakeGenericMethod(enumType);
        try
        {
            return (string)m.Invoke(dialect, args)!;
        }
        catch (TargetInvocationException ex)
        {
            throw ex.InnerException!;
        }
    }

    [Fact]
    public void For_SqlServer_QuotesWithBrackets()
    {
        Assert.Equal("[Status]", S(For(SqlServer), "Col", "Status"));
    }

    [Fact]
    public void For_Npgsql_QuotesWithDoubleQuotes()
    {
        Assert.Equal("\"Status\"", S(For(Npgsql), "Col", "Status"));
    }

    [Theory]
    [InlineData("Microsoft.EntityFrameworkCore.Sqlite")]
    [InlineData("")]
    [InlineData(null)]
    public void For_UnknownProvider_Throws(string? provider)
    {
        Assert.Throws<NotSupportedException>(() => For(provider));
    }

    [Fact]
    public void In_BuildsInListForBothProviders()
    {
        Assert.Equal("[Status] IN ('A', 'B')", S(For(SqlServer), "In", "Status", new[] { "A", "B" }));
        Assert.Equal("\"Status\" IN ('A', 'B')", S(For(Npgsql), "In", "Status", new[] { "A", "B" }));
    }

    [Fact]
    public void In_EmptyList_Throws()
    {
        Assert.Throws<ArgumentException>(() => S(For(SqlServer), "In", "Status", Array.Empty<string>()));
    }

    [Fact]
    public void InEnum_ListsEveryMemberName()
    {
        var sql = Generic(For(SqlServer), "InEnum", typeof(ExecutorAssignmentStatus), "Status");
        Assert.Equal("[Status] IN ('Pending', 'Active', 'Declined', 'Revoked', 'Replaced', 'Completed')", sql);
    }

    [Fact]
    public void InGenericSubset_ListsOnlyGivenMembers()
    {
        var sql = Generic(For(SqlServer), "In", typeof(ExecutorAssignmentStatus), "Status", StatusSets.OpenExecutorAssignment);
        Assert.Equal("[Status] IN ('Pending', 'Active')", sql);
    }

    [Fact]
    public void ComparisonHelpers_ProduceExpectedSql()
    {
        var d = For(SqlServer);
        Assert.Equal("[Status] = 'Active'", S(d, "Eq", "Status", "Active"));
        Assert.Equal("[Status] <> 'Totp'", S(d, "NotEq", "Method", "Totp").Replace("[Method]", "[Status]"));
        Assert.Equal("[A] IS NULL", S(d, "IsNull", "A"));
        Assert.Equal("[A] IS NOT NULL", S(d, "IsNotNull", "A"));
        Assert.Equal("[SizeBytes] > 0", S(d, "Gt", "SizeBytes", 0m));
        Assert.Equal("[ReviewRound] >= 0", S(d, "Gte", "ReviewRound", 0m));
    }

    [Fact]
    public void Range_UsesExclusiveMinInclusiveMax_InvariantCulture()
    {
        var previous = Thread.CurrentThread.CurrentCulture;
        try
        {
            Thread.CurrentThread.CurrentCulture = new System.Globalization.CultureInfo("vi-VN");
            Assert.Equal("[Allocation] > 0 AND [Allocation] <= 100", S(For(SqlServer), "Range", "Allocation", 0m, 100m));
            Assert.Equal("[X] > 0.5 AND [X] <= 99.99", S(For(SqlServer), "Range", "X", 0.5m, 99.99m));
        }
        finally
        {
            Thread.CurrentThread.CurrentCulture = previous;
        }
    }

    [Fact]
    public void AndOr_Combine()
    {
        // Each AND operand is parenthesised so mixing with OR can never change precedence.
        Assert.Equal("(a) AND (b)", (string)DialectType.GetMethod("And")!.Invoke(null, [new[] { "a", "b" }])!);
        Assert.Equal("(a OR b)", (string)DialectType.GetMethod("Or")!.Invoke(null, [new[] { "a", "b" }])!);
    }

    [Theory]
    [InlineData("Status; DROP TABLE Users")]
    [InlineData("Sta tus")]
    [InlineData("1Status")]
    [InlineData("St'atus")]
    [InlineData("[Status]")]
    [InlineData("Status--")]
    [InlineData("")]
    public void Col_RejectsInvalidIdentifiers(string identifier)
    {
        Assert.Throws<ArgumentException>(() => S(For(SqlServer), "Col", identifier));
    }

    [Theory]
    [InlineData("A'; DROP TABLE X;--")]
    [InlineData("a b")]
    [InlineData("a-b")]
    [InlineData("")]
    [InlineData("it's")]
    public void Values_RejectUnsafeCharacters(string value)
    {
        var d = For(SqlServer);
        Assert.Throws<ArgumentException>(() => S(d, "Eq", "Status", value));
        Assert.Throws<ArgumentException>(() => S(d, "NotEq", "Status", value));
        Assert.Throws<ArgumentException>(() => S(d, "In", "Status", new[] { "Ok", value }));
    }

    [Fact]
    public void Values_AllowLettersDigitsUnderscore()
    {
        Assert.Equal("[S] = 'Pending_Executor9'", S(For(SqlServer), "Eq", "S", "Pending_Executor9"));
    }
}
