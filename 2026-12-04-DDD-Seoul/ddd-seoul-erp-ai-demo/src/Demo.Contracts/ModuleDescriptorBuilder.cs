namespace Demo.Contracts;

public sealed class ModuleDescriptorBuilder
{
    private string _name = string.Empty;
    private string _version = "1.0.0";
    private readonly List<OperationDescriptor> _operations = [];
    private readonly List<PermissionType> _permissions = [];

    public ModuleDescriptorBuilder WithName(string name)
    {
        _name = name;
        return this;
    }

    public ModuleDescriptorBuilder WithVersion(string version)
    {
        _version = version;
        return this;
    }

    public ModuleDescriptorBuilder AddPermission(PermissionType permission)
    {
        if (!_permissions.Contains(permission))
            _permissions.Add(permission);
        return this;
    }

    public ModuleDescriptorBuilder AddPermissions(IEnumerable<PermissionType> permissions)
    {
        foreach (var permission in permissions)
            AddPermission(permission);
        return this;
    }

    public ModuleDescriptorBuilder AddOperation(IWriteOperation operation)
    {
        ArgumentNullException.ThrowIfNull(operation);
        _operations.Add(operation.Descriptor);
        return this;
    }

    public ModuleDescriptor Build() => new(_name, _version, _operations, _permissions);
}
