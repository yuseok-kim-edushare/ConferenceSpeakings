using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Demo.CdcWorker.Transforms;

public enum ColumnTransformMode
{
    None,
    Drop,
    Static,
    Hash
}

public sealed record ColumnTransformRule(string Column, ColumnTransformMode Mode, string? StaticValue = null);

/// <summary>
/// Matches the production PII/HMAC rules presented on slides 10 and 15:
/// - PII columns are dropped (ContactPhone, ContactEmail, TaxRegistrationNo) or replaced with an
///   irreversible static placeholder (ContactName -> [REDACTED]).
/// - Hash (HMAC-SHA256) is applied ONLY to non-PII join keys (LegacyPartnerKey), never to PII.
/// - Primary-key columns cannot be transformed: the replica would no longer be able to identify rows.
/// </summary>
public sealed class ColumnTransformPolicy
{
    public const string DefaultHmacKey = "ddd-seoul-demo-hmac-key";
    public const string RedactedPlaceholder = "[REDACTED]";

    private static readonly (string Table, string Column, ColumnTransformMode Mode, string? StaticValue)[] Configured =
    [
        ("dbo.Customer", "ContactPhone", ColumnTransformMode.Drop, null),
        ("dbo.Customer", "ContactEmail", ColumnTransformMode.Drop, null),
        ("dbo.Customer", "TaxRegistrationNo", ColumnTransformMode.Drop, null),
        ("dbo.Customer", "ContactName", ColumnTransformMode.Static, RedactedPlaceholder),
        ("dbo.Customer", "LegacyPartnerKey", ColumnTransformMode.Hash, null)
    ];

    private readonly byte[] _hmacKeyBytes;
    private readonly Dictionary<string, Dictionary<string, ColumnTransformRule>> _rules = new(StringComparer.OrdinalIgnoreCase);

    public ColumnTransformPolicy(string hmacKey)
    {
        if (string.IsNullOrWhiteSpace(hmacKey))
            throw new ArgumentException("An HMAC key is required.", nameof(hmacKey));

        _hmacKeyBytes = Encoding.UTF8.GetBytes(hmacKey);
        foreach (var (table, column, mode, staticValue) in Configured)
        {
            if (!_rules.TryGetValue(table, out var columns))
            {
                columns = new Dictionary<string, ColumnTransformRule>(StringComparer.OrdinalIgnoreCase);
                _rules[table] = columns;
            }

            columns[column] = new ColumnTransformRule(column, mode, staticValue);
        }
    }

    public IReadOnlyList<ColumnTransformRule> RulesFor(string table)
    {
        if (!_rules.TryGetValue(table, out var columns))
            return [];

        return columns.Values.ToArray();
    }

    public bool IsDropped(string table, string column) =>
        RuleFor(table, column)?.Mode == ColumnTransformMode.Drop;

    public object? Transform(string table, string column, object? value)
    {
        var rule = RuleFor(table, column);
        var mode = rule?.Mode ?? ColumnTransformMode.None;
        if (mode == ColumnTransformMode.Drop)
            throw new InvalidOperationException($"{table}.{column} is dropped and cannot be written to the read replica.");

        if (value is null)
            return null;

        return mode switch
        {
            ColumnTransformMode.None => value,
            ColumnTransformMode.Static => rule?.StaticValue ?? RedactedPlaceholder,
            ColumnTransformMode.Hash => ComputeHmacSha256(Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty, _hmacKeyBytes),
            _ => throw new InvalidOperationException($"Unsupported transform {mode} on {table}.{column}.")
        };
    }

    public static void ThrowIfPrimaryKeyTransformed(
        string table,
        IReadOnlyList<string> primaryKey,
        IEnumerable<ColumnTransformRule> rules)
    {
        var altered = rules
            .Where(rule =>
                rule.Mode is ColumnTransformMode.Drop or ColumnTransformMode.Static or ColumnTransformMode.Hash
                && primaryKey.Contains(rule.Column, StringComparer.OrdinalIgnoreCase))
            .Select(rule => $"{rule.Column}={rule.Mode}")
            .ToArray();

        if (altered.Length > 0)
        {
            throw new InvalidOperationException(
                $"Primary key columns cannot be transformed on {table}: {string.Join(", ", altered)}.");
        }
    }

    public static string ComputeHmacSha256(string value, string hmacKey) =>
        ComputeHmacSha256(value, Encoding.UTF8.GetBytes(hmacKey));

    private static string ComputeHmacSha256(string value, byte[] hmacKeyBytes)
    {
        var hash = HMACSHA256.HashData(hmacKeyBytes, Encoding.UTF8.GetBytes(value));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private ColumnTransformRule? RuleFor(string table, string column)
    {
        if (_rules.TryGetValue(table, out var columns) && columns.TryGetValue(column, out var rule))
            return rule;

        return null;
    }
}
