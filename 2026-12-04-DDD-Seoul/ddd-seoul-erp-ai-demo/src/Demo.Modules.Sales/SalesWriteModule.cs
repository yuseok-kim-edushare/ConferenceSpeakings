using Demo.Contracts;
using Demo.Modules.Sales.Operations;

namespace Demo.Modules.Sales;

public sealed class SalesWriteModule : WriteModuleBase
{
    public const string ModuleName = "sales";

    public SalesWriteModule()
        : base(ModuleName, permissions: [PermissionType.Sales])
    {
        RegisterOperation(new ChangeDeliveryDateOperation());
    }
}
