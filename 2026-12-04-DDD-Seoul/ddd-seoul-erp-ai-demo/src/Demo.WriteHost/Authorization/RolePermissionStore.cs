using Demo.Contracts;

namespace Demo.WriteHost.Authorization;

public sealed class RolePermissionStore
{
    private readonly Dictionary<string, HashSet<PermissionType>> _grants;

    public RolePermissionStore()
        : this(DemoPrincipals.CreateMap())
    {
    }

    public RolePermissionStore(Dictionary<string, HashSet<PermissionType>> grants)
    {
        _grants = grants ?? throw new ArgumentNullException(nameof(grants));
    }

    public bool IsRegistered(string actorEmail)
        => !string.IsNullOrWhiteSpace(actorEmail) && _grants.ContainsKey(actorEmail.Trim());

    public IReadOnlySet<PermissionType> GetPermissions(string actorEmail)
    {
        if (!IsRegistered(actorEmail))
            return EmptyPermissions.Instance;

        var effective = new HashSet<PermissionType>(_grants[actorEmail.Trim()])
        {
            PermissionType.Common
        };
        return effective;
    }

    public bool HasPermission(string actorEmail, IEnumerable<PermissionType> requiredPermissions)
        => HasPermission(GetPermissions(actorEmail), requiredPermissions);

    /// <summary>Rehearsal hook. The running host never removes a grant.</summary>
    public void RemoveGrant(string actorEmail, PermissionType permission)
    {
        if (_grants.TryGetValue(actorEmail.Trim(), out var grants))
            grants.Remove(permission);
    }

    public static bool HasPermission(
        IReadOnlySet<PermissionType> actorPermissions,
        IEnumerable<PermissionType> requiredPermissions)
    {
        ArgumentNullException.ThrowIfNull(requiredPermissions);

        var requirementList = requiredPermissions.Distinct().ToArray();
        var requiresCommon = requirementList.Contains(PermissionType.Common);
        var normalizedRequirements = requirementList
            .Where(permission => permission != PermissionType.Common)
            .ToArray();

        if (requiresCommon && !actorPermissions.Contains(PermissionType.Common))
            return false;

        if (normalizedRequirements.Length == 0)
            return true;

        if (actorPermissions.Contains(PermissionType.SysAdmin))
            return true;

        if (actorPermissions.Contains(PermissionType.Privileged)
            && !normalizedRequirements.Contains(PermissionType.SysAdmin))
        {
            return true;
        }

        return actorPermissions.Intersect(normalizedRequirements).Any();
    }

    private sealed class EmptyPermissions : IReadOnlySet<PermissionType>
    {
        public static readonly EmptyPermissions Instance = new();
        public int Count => 0;
        public bool Contains(PermissionType item) => false;
        public IEnumerator<PermissionType> GetEnumerator() => Enumerable.Empty<PermissionType>().GetEnumerator();
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
        public bool IsProperSubsetOf(IEnumerable<PermissionType> other) => other.Any();
        public bool IsProperSupersetOf(IEnumerable<PermissionType> other) => false;
        public bool IsSubsetOf(IEnumerable<PermissionType> other) => true;
        public bool IsSupersetOf(IEnumerable<PermissionType> other) => !other.Any();
        public bool Overlaps(IEnumerable<PermissionType> other) => false;
        public bool SetEquals(IEnumerable<PermissionType> other) => !other.Any();
    }
}
