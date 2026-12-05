using System.Text.RegularExpressions;

namespace Demo.Mcp.Read;

/// <summary>
/// Read-only gate for DemoERP_Read. A forbidden word inside a string literal is still rejected.
/// </summary>
public sealed class DemoQueryGuard
{
    public const int MaxRows = 500;
    public const int CommandTimeoutSeconds = 30;
    public const int MaxSqlLength = 10_000;

    private static readonly Regex StartsOk =
        new(@"^\s*(select|with)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex ProcPrefix =
        new(@"(^|\W)(sp|xp)_", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly string[] Forbidden =
    [
        "insert", "update", "delete", "merge", "truncate", "drop", "alter", "create",
        "grant", "revoke", "deny", "exec", "execute", "into", "backup", "restore",
        "shutdown", "reconfigure", "waitfor", "openrowset", "openquery", "opendatasource",
        "dbcc", "bulk", "writetext", "updatetext"
    ];

    public void ValidateSelect(string sql)
    {
        if (string.IsNullOrWhiteSpace(sql))
            throw new ArgumentException("빈 쿼리 불가.");
        if (sql.Length > MaxSqlLength)
            throw new InvalidOperationException($"쿼리 길이 초과 — 최대 {MaxSqlLength:N0}자.");

        var text = sql.Trim().TrimEnd(';');
        if (text.Contains(';'))
            throw new InvalidOperationException("단일 SELECT만 허용.");

        if (!StartsOk.IsMatch(StripLeadingComments(text)))
            throw new InvalidOperationException("SELECT/WITH 시작 읽기 전용만 허용.");

        var lowered = text.ToLowerInvariant();
        if (ProcPrefix.IsMatch(lowered))
            throw new InvalidOperationException("금지 패턴: 시스템 프로시저 접두(sp_/xp_).");

        foreach (var keyword in Forbidden)
        {
            if (Regex.IsMatch(lowered, $@"(^|\W){Regex.Escape(keyword)}(\W|$)"))
                throw new InvalidOperationException($"금지 키워드: {keyword}");
        }
    }

    public void ValidateIdentifier(string identifier)
    {
        if (!Regex.IsMatch(identifier, @"^[A-Za-z0-9_]+(\.[A-Za-z0-9_]+)?$"))
            throw new InvalidOperationException($"잘못된 식별자: {identifier}");
    }

    private static string StripLeadingComments(string text)
    {
        while (true)
        {
            text = text.TrimStart();
            if (text.StartsWith("--", StringComparison.Ordinal))
            {
                var newline = text.IndexOf('\n');
                if (newline < 0)
                    return string.Empty;

                text = text[(newline + 1)..];
            }
            else if (text.StartsWith("/*", StringComparison.Ordinal))
            {
                var end = text.IndexOf("*/", StringComparison.Ordinal);
                if (end < 0)
                    return string.Empty;

                text = text[(end + 2)..];
            }
            else
            {
                return text;
            }
        }
    }
}
