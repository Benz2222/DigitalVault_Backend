using System.Globalization;
using System.Text.RegularExpressions;

namespace DigitalVault.DAL.Context;

/// <summary>
/// The only place that contains provider-specific SQL (CHECK constraints and filtered-index predicates).
/// Predicates use only <c>IN</c>, <c>=</c>, <c>&lt;&gt;</c>, <c>IS [NOT] NULL</c> joined by <c>AND</c> so they are valid
/// as SQL Server filtered-index filters. Identifiers and values are validated before being embedded in SQL.
/// <para>
/// NULL trap: a CHECK constraint passes when it evaluates to UNKNOWN, so any comparison (<c>=</c>, <c>&gt;=</c>, <c>IN</c>...)
/// on a nullable column inside a CHECK needs an explicit <c>IS NOT NULL</c> (see <see cref="IsNotNull"/>) wherever NULL must be rejected.
/// </para>
/// </summary>
internal sealed partial class SqlDialect
{
    private const string SqlServerProvider = "Microsoft.EntityFrameworkCore.SqlServer";
    private const string NpgsqlProvider = "Npgsql.EntityFrameworkCore.PostgreSQL";

    [GeneratedRegex("^[A-Za-z_][A-Za-z0-9_]*$")]
    private static partial Regex IdentifierPattern();

    [GeneratedRegex("^[A-Za-z0-9_]+$")]
    private static partial Regex ValuePattern();

    private readonly char _open;
    private readonly char _close;
    private readonly string _true;

    private SqlDialect(char open, char close, string trueLiteral)
    {
        _open = open;
        _close = close;
        _true = trueLiteral;
    }

    public static SqlDialect For(string? providerName) => providerName switch
    {
        SqlServerProvider => new SqlDialect('[', ']', "1"),
        NpgsqlProvider => new SqlDialect('"', '"', "true"),
        _ => throw new NotSupportedException($"Database provider '{providerName}' is not supported by {nameof(SqlDialect)}."),
    };

    public string Col(string column)
    {
        if (!IdentifierPattern().IsMatch(column))
        {
            throw new ArgumentException($"Invalid SQL identifier '{column}'.", nameof(column));
        }

        return $"{_open}{column}{_close}";
    }

    public string In(string column, IEnumerable<string> values)
    {
        var list = values.Select(Literal).ToList();
        if (list.Count == 0)
        {
            throw new ArgumentException("At least one value is required.", nameof(values));
        }

        return $"{Col(column)} IN ({string.Join(", ", list)})";
    }

    public string In<TEnum>(string column, IEnumerable<TEnum> values)
        where TEnum : struct, Enum
        => In(column, values.Select(v => v.ToString()));

    public string InEnum<TEnum>(string column)
        where TEnum : struct, Enum
        => In(column, Enum.GetNames<TEnum>());

    /// <summary>
    /// Statement that moves the identity sequence of <paramref name="table"/>.<paramref name="column"/> up to the current maximum
    /// (rows seeded with explicit ids do not advance it on PostgreSQL), or null when the provider needs nothing.
    /// </summary>
    public string? AdvanceIdentityToMax(string table, string column)
    {
        if (_open != '"')
        {
            return null;
        }

        var t = Col(table);
        var c = Col(column);
        return $"SELECT setval(pg_get_serial_sequence('{t}', '{column}'), COALESCE((SELECT MAX({c}) FROM {t}), 1), (SELECT MAX({c}) FROM {t}) IS NOT NULL)";
    }

    public string Eq(string column, string value) => $"{Col(column)} = {Literal(value)}";

    public string NotEq(string column, string value) => $"{Col(column)} <> {Literal(value)}";

    /// <summary>Boolean column is set (<c>= true</c> / <c>= 1</c>), valid as a filtered-index predicate.</summary>
    public string IsTrue(string column) => $"{Col(column)} = {_true}";

    public string IsNull(string column) => $"{Col(column)} IS NULL";

    public string IsNotNull(string column) => $"{Col(column)} IS NOT NULL";

    public string Gt(string column, decimal value) => $"{Col(column)} > {Number(value)}";

    public string Gte(string column, decimal value) => $"{Col(column)} >= {Number(value)}";

    /// <summary>column &gt; exclusiveMin AND column &lt;= inclusiveMax.</summary>
    public string Range(string column, decimal exclusiveMin, decimal inclusiveMax)
        => $"{Col(column)} > {Number(exclusiveMin)} AND {Col(column)} <= {Number(inclusiveMax)}";

    public static string And(params string[] parts) => "(" + string.Join(") AND (", parts) + ")";

    public static string Or(params string[] parts) => "(" + string.Join(" OR ", parts) + ")";

    private static string Literal(string value)
    {
        if (!ValuePattern().IsMatch(value))
        {
            throw new ArgumentException($"Invalid SQL literal value '{value}'.", nameof(value));
        }

        return $"'{value}'";
    }

    private static string Number(decimal value) => value.ToString(CultureInfo.InvariantCulture);
}
