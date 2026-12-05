using Demo.Contracts;

namespace Demo.WriteHost.Authorization;

/// <summary>
/// Stand-in for the production directory. Two sales users and one viewer, all synthetic.
/// The map stores extra grants only. <see cref="RolePermissionStore"/> adds Common for every registered user.
/// </summary>
public static class DemoPrincipals
{
    public const string Sales1 = "demo.sales1@demo.local";
    public const string Sales2 = "demo.sales2@demo.local";
    public const string Viewer = "demo.viewer@demo.local";

    public static Dictionary<string, HashSet<PermissionType>> CreateMap() =>
        new(StringComparer.OrdinalIgnoreCase)
        {
            [Sales1] = [PermissionType.Sales],
            [Sales2] = [PermissionType.Sales],
            [Viewer] = []
        };
}
