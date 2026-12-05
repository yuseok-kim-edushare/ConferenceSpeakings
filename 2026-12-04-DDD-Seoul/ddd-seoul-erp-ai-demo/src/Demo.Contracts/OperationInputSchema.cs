using System.Text.Json;

namespace Demo.Contracts;

public sealed record OperationInputField(
    string Name,
    string Type,
    string Description,
    bool Required = false);

/// <summary>Builds the JSON Schema that MCP shows to the model. The operation must validate the same fields.</summary>
public sealed class ObjectOperationInputSchema
{
    private readonly IReadOnlyList<OperationInputField> _fields;

    public ObjectOperationInputSchema(IEnumerable<OperationInputField> fields)
    {
        ArgumentNullException.ThrowIfNull(fields);
        _fields = fields.ToArray();
    }

    public string ToJson()
    {
        var properties = new Dictionary<string, object?>(StringComparer.Ordinal);
        var required = new List<string>();

        foreach (var field in _fields)
        {
            properties[field.Name] = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["type"] = field.Type,
                ["description"] = field.Description
            };

            if (field.Required)
                required.Add(field.Name);
        }

        var schema = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["type"] = "object",
            ["properties"] = properties
        };

        if (required.Count > 0)
            schema["required"] = required;

        return JsonSerializer.Serialize(schema);
    }
}
