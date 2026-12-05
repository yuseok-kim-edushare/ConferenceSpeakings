namespace Demo.Contracts;

/// <summary>
/// Same permission model as the production write host, reduced to the values this demo names.
/// Registered principals receive <see cref="Common"/> automatically.
/// </summary>
public enum PermissionType
{
    Common,
    HR,
    Sales,
    Privileged,
    Research,
    Manufacturing,
    SysAdmin
}
