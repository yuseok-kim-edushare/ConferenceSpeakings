using System.Text.RegularExpressions;
using Demo.CdcWorker.Transforms;

namespace Demo.CdcWorker.Replication;

public sealed class CdcTable
{
    private static readonly Regex SafeName = new("^[A-Za-z0-9_]+$", RegexOptions.CultureInvariant | RegexOptions.Compiled);

    public CdcTable(
        string schema,
        string table,
        string captureInstance,
        string[] primaryKey,
        string[] sourceColumns,
        string[] targetColumns)
    {
        RequireName(schema);
        RequireName(table);
        RequireName(captureInstance);
        if (primaryKey.Length == 0)
            throw new ArgumentException("A CDC table needs a primary key.", nameof(primaryKey));

        foreach (var column in primaryKey.Concat(sourceColumns).Concat(targetColumns))
            RequireName(column);

        Schema = schema;
        Table = table;
        Name = schema + "." + table;
        CaptureInstance = captureInstance;
        PrimaryKey = primaryKey;
        SourceColumns = sourceColumns;
        TargetColumns = targetColumns;
    }

    public string Schema { get; }

    public string Table { get; }

    public string Name { get; }

    public string CaptureInstance { get; }

    public string[] PrimaryKey { get; }

    public string[] SourceColumns { get; }

    public string[] TargetColumns { get; }

    public bool IsKey(string column) =>
        PrimaryKey.Contains(column, StringComparer.OrdinalIgnoreCase);

    private static void RequireName(string value)
    {
        if (!SafeName.IsMatch(value))
            throw new ArgumentException($"Unsafe SQL identifier '{value}'.");
    }
}

public static class CdcTableCatalog
{
    public static IReadOnlyList<CdcTable> Tables { get; } =
    [
        new CdcTable(
            "dbo",
            "Customer",
            "dbo_Customer",
            ["CustomerCode"],
            ["CustomerCode", "CustomerName", "Segment", "CountryCode", "LegacyPartnerKey", "ContactName", "ContactPhone", "ContactEmail", "TaxRegistrationNo", "IsActive", "CreatedAtUtc"],
            ["CustomerCode", "CustomerName", "Segment", "CountryCode", "LegacyPartnerKey", "ContactName", "IsActive", "CreatedAtUtc"]),
        new CdcTable(
            "dbo",
            "Item",
            "dbo_Item",
            ["ItemCode"],
            ["ItemCode", "ItemName", "Uom", "UnitPrice", "IsActive", "CreatedAtUtc"],
            ["ItemCode", "ItemName", "Uom", "UnitPrice", "IsActive", "CreatedAtUtc"]),
        new CdcTable(
            "dbo",
            "SalesOrder",
            "dbo_SalesOrder",
            ["OrderNo"],
            ["OrderNo", "CustomerCode", "ItemCode", "Qty", "RequestedDeliveryDate", "Status", "LastChangeReason", "UpdatedBy", "UpdatedRequestId", "UpdatedAtUtc"],
            ["OrderNo", "CustomerCode", "ItemCode", "Qty", "RequestedDeliveryDate", "Status", "LastChangeReason", "UpdatedBy", "UpdatedRequestId", "UpdatedAtUtc"])
    ];

    public static void EnsureMatches(ColumnTransformPolicy policy)
    {
        foreach (var table in Tables)
        {
            ColumnTransformPolicy.ThrowIfPrimaryKeyTransformed(table.Name, table.PrimaryKey, policy.RulesFor(table.Name));

            var target = new HashSet<string>(table.TargetColumns, StringComparer.OrdinalIgnoreCase);
            foreach (var column in table.SourceColumns)
            {
                var dropped = policy.IsDropped(table.Name, column);
                var onReplica = target.Contains(column);
                if (dropped && onReplica)
                {
                    throw new InvalidOperationException(
                        $"{table.Name}.{column} is dropped but still listed on the read replica.");
                }

                if (!dropped && !onReplica)
                {
                    throw new InvalidOperationException(
                        $"{table.Name}.{column} is missing from the read replica.");
                }
            }

            foreach (var column in table.TargetColumns)
            {
                if (!table.SourceColumns.Contains(column, StringComparer.OrdinalIgnoreCase))
                    throw new InvalidOperationException($"{table.Name}.{column} is on the replica but not on the source.");
            }
        }
    }
}
