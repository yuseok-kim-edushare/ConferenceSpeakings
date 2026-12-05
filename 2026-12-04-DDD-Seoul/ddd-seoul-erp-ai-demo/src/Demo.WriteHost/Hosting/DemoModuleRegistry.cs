using Demo.Contracts;

namespace Demo.WriteHost.Hosting;

public sealed class DemoModuleRegistry
{
    private readonly IReadOnlyList<IWriteModule> _modules;

    public DemoModuleRegistry(IEnumerable<IWriteModule> modules)
    {
        ArgumentNullException.ThrowIfNull(modules);
        _modules = modules.ToArray();
        if (_modules.Count == 0)
            throw new ArgumentException("At least one write module is required.", nameof(modules));
    }

    public IReadOnlyList<IWriteModule> All => _modules;

    public IWriteModule GetRequired(string moduleName)
    {
        if (string.IsNullOrWhiteSpace(moduleName))
        {
            throw new WriteControlException(
                StatusCodes.Status400BadRequest,
                "module_name_required",
                "moduleName is required.");
        }

        var module = _modules.FirstOrDefault(candidate =>
            string.Equals(candidate.Descriptor.Name, moduleName.Trim(), StringComparison.OrdinalIgnoreCase));

        if (module is null)
        {
            throw new WriteControlException(
                StatusCodes.Status404NotFound,
                "module_not_found",
                $"Module '{moduleName}' was not found.");
        }

        return module;
    }
}
