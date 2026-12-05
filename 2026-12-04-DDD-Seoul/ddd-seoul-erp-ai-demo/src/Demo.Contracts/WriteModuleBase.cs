using System.Reflection;

namespace Demo.Contracts;

/// <summary>
/// Routes a module call to the operation registered under <see cref="ModuleRequest.OperationName"/>.
/// The module version comes from the assembly informational version (csproj Version).
/// </summary>
public abstract class WriteModuleBase : IWriteModule
{
    private readonly Dictionary<string, IWriteOperation> _operations = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<PermissionType> _permissions = [];

    protected WriteModuleBase(string name, IEnumerable<PermissionType>? permissions = null)
    {
        Name = name ?? throw new ArgumentNullException(nameof(name));
        Version = ReadInformationalVersion(GetType().Assembly);
        if (permissions is not null)
            _permissions.AddRange(permissions);
    }

    public string Name { get; }
    public string Version { get; }

    public virtual ModuleDescriptor Descriptor
    {
        get
        {
            var builder = new ModuleDescriptorBuilder()
                .WithName(Name)
                .WithVersion(Version)
                .AddPermissions(_permissions);

            foreach (var operation in _operations.Values)
                builder.AddOperation(operation);

            return builder.Build();
        }
    }

    public WriteModuleBase RegisterOperation(IWriteOperation operation)
    {
        ArgumentNullException.ThrowIfNull(operation);
        _operations[operation.Descriptor.Name] = operation;
        return this;
    }

    public virtual Task<ModulePreview> PreviewAsync(
        ModuleRequest request,
        IModuleExecutionContext context,
        CancellationToken ct = default)
        => Find(request.OperationName).PreviewAsync(request, context, ct);

    public virtual Task<ModuleResult> ExecuteAsync(
        ModuleRequest request,
        IModuleExecutionContext context,
        CancellationToken ct = default)
        => Find(request.OperationName).ExecuteAsync(request, context, ct);

    private IWriteOperation Find(string operationName)
    {
        if (_operations.TryGetValue(operationName, out var operation))
            return operation;

        throw new InvalidOperationException(
            $"Operation '{operationName}' is not registered in module '{Name}'.");
    }

    private static string ReadInformationalVersion(Assembly assembly)
    {
        var raw = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (string.IsNullOrWhiteSpace(raw))
            return "0.0.0";

        var value = raw.Trim();
        var plus = value.IndexOf('+', StringComparison.Ordinal);
        return plus >= 0 ? value[..plus] : value;
    }
}
