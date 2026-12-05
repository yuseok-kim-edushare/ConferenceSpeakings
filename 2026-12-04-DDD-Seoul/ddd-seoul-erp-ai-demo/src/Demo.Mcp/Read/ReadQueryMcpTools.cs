using System.ComponentModel;
using System.Data;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using ModelContextProtocol.Server;

namespace Demo.Mcp.Read;

[McpServerToolType]
public sealed class ReadQueryMcpTools(DemoDictionaryService dictionary, ReadDb database, IHttpClientFactory httpFactory)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly DemoQueryGuard _guard = new();

    [McpServerTool(Name = "erp_read_list_domains", ReadOnly = true, Destructive = false)]
    [Description("Lists business domains in the local ERP dictionary.")]
    public string ListDomains() =>
        JsonSerializer.Serialize(new { domains = dictionary.ListDomains() }, Json);

    [McpServerTool(Name = "erp_read_search_dictionary", ReadOnly = true, Destructive = false)]
    [Description("Searches the ERP dictionary. Returns a short snippet, not the full article. Keyword weight is 10, business name 6, body 1.")]
    public string SearchDictionary(
        [Description("Business words to search for, for example 납품.")] string query,
        [Description("Maximum hits, from 1 to 20.")] int topN = 5)
    {
        if (string.IsNullOrWhiteSpace(query))
            return Error(StatusCodes.Status400BadRequest, "query_required", "검색어가 필요합니다.");

        return JsonSerializer.Serialize(new { results = dictionary.Search(query, topN) }, Json);
    }

    [McpServerTool(Name = "erp_read_describe_table", ReadOnly = true, Destructive = false)]
    [Description("Returns the dictionary article plus the live column list from DemoERP_Read. Never queries DemoERP.")]
    public async Task<string> DescribeTableAsync(
        [Description("Table name, for example dbo.Customer or Customer.")] string table,
        CancellationToken ct = default)
    {
        try
        {
            _guard.ValidateIdentifier(table);
        }
        catch (InvalidOperationException ex)
        {
            return Error(StatusCodes.Status400BadRequest, "query_rejected", ex.Message);
        }

        var entry = dictionary.Get(table);
        var (schema, name) = Split(table);
        List<Dictionary<string, object?>> columns;
        try
        {
            columns = await ReadColumnsAsync(schema, name, ct);
        }
        catch (Exception ex) when (ex is SqlException or InvalidOperationException)
        {
            return Error(StatusCodes.Status503ServiceUnavailable, "read_db_unavailable", ex.Message);
        }

        if (entry is null && columns.Count == 0)
            return Error(StatusCodes.Status404NotFound, "table_not_found", $"사전과 DemoERP_Read 어디에도 {table} 이 없습니다.");

        return JsonSerializer.Serialize(new
        {
            table = entry?.Table ?? schema + "." + name,
            domain = entry?.Domain,
            bizName = entry?.BizName,
            keywords = entry?.Keywords,
            sensitivity = entry?.Sensitivity,
            markdown = entry?.Markdown,
            columns
        }, Json);
    }

    [McpServerTool(Name = "erp_read_run_select", ReadOnly = true, Destructive = false)]
    [Description("Runs one guarded SELECT against DemoERP_Read. DML, DDL, and multiple statements are rejected.")]
    public async Task<string> RunSelectAsync(
        [Description("One SELECT or WITH query.")] string sql,
        CancellationToken ct = default)
    {
        try
        {
            _guard.ValidateSelect(sql);
        }
        catch (ArgumentException ex)
        {
            return Error(StatusCodes.Status400BadRequest, "query_rejected", ex.Message);
        }
        catch (InvalidOperationException ex)
        {
            return Error(StatusCodes.Status400BadRequest, "query_rejected", ex.Message);
        }

        try
        {
            await using var connection = await database.OpenAsync(ct);
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            command.CommandTimeout = DemoQueryGuard.CommandTimeoutSeconds;
            await using var reader = await command.ExecuteReaderAsync(ct);
            var rows = new List<Dictionary<string, object?>>();
            var truncated = false;
            while (await reader.ReadAsync(ct))
            {
                if (rows.Count >= DemoQueryGuard.MaxRows)
                {
                    truncated = true;
                    break;
                }

                var row = new Dictionary<string, object?>(reader.FieldCount, StringComparer.OrdinalIgnoreCase);
                for (var i = 0; i < reader.FieldCount; i++)
                {
                    var value = reader.GetValue(i);
                    row[reader.GetName(i)] = value is DBNull ? null : value;
                }

                rows.Add(row);
            }

            return JsonSerializer.Serialize(new { rowCount = rows.Count, truncated, rows }, Json);
        }
        catch (Exception ex) when (ex is SqlException or InvalidOperationException)
        {
            return Error(StatusCodes.Status400BadRequest, "query_failed", ex.Message);
        }
    }

    [McpServerTool(Name = "erp_read_cdc_status", ReadOnly = true, Destructive = false)]
    [Description("Returns Demo.CdcWorker checkpoint LSNs, rows applied, and the active PII transform rules.")]
    public async Task<string> CdcStatusAsync(CancellationToken ct = default)
    {
        try
        {
            var client = httpFactory.CreateClient("cdc");
            using var response = await client.GetAsync(new Uri("api/cdc/status", UriKind.Relative), ct);
            var text = await response.Content.ReadAsStringAsync(ct);
            if (!response.IsSuccessStatusCode)
                return Error(StatusCodes.Status503ServiceUnavailable, "cdc_unavailable", text);

            return text;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return Error(StatusCodes.Status503ServiceUnavailable, "cdc_unavailable", ex.Message);
        }
    }

    private async Task<List<Dictionary<string, object?>>> ReadColumnsAsync(string schema, string table, CancellationToken ct)
    {
        const string sql =
            """
            SELECT COLUMN_NAME, DATA_TYPE, CHARACTER_MAXIMUM_LENGTH, IS_NULLABLE
            FROM INFORMATION_SCHEMA.COLUMNS
            WHERE TABLE_SCHEMA = @schema AND TABLE_NAME = @table
            ORDER BY ORDINAL_POSITION
            """;

        await using var connection = await database.OpenAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.CommandTimeout = DemoQueryGuard.CommandTimeoutSeconds;
        command.Parameters.Add(new SqlParameter("@schema", SqlDbType.NVarChar, 128) { Value = schema });
        command.Parameters.Add(new SqlParameter("@table", SqlDbType.NVarChar, 128) { Value = table });
        await using var reader = await command.ExecuteReaderAsync(ct);
        var columns = new List<Dictionary<string, object?>>();
        while (await reader.ReadAsync(ct))
        {
            columns.Add(new Dictionary<string, object?>
            {
                ["name"] = reader.GetString(0),
                ["dataType"] = reader.GetString(1),
                ["maxLength"] = reader.IsDBNull(2) ? null : reader.GetInt32(2),
                ["isNullable"] = reader.GetString(3).Equals("YES", StringComparison.OrdinalIgnoreCase)
            });
        }

        return columns;
    }

    private static (string Schema, string Name) Split(string table)
    {
        var parts = table.Split('.');
        return parts.Length == 2 ? (parts[0], parts[1]) : ("dbo", parts[0]);
    }

    private static string Error(int status, string error, string message) =>
        JsonSerializer.Serialize(new { status, error, message }, Json);
}
