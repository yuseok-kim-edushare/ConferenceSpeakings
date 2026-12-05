namespace Demo.WriteHost.Authorization;

public sealed class DraftState
{
    public string DraftId { get; set; } = "";
    public string ActorEmail { get; set; } = "";
    public string ModuleName { get; set; } = "";
    public string OperationName { get; set; } = "";
    public string RequestId { get; set; } = "";
    public List<string> FieldOrder { get; set; } = [];
    public HashSet<string> RequiredFields { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, string> Fields { get; set; } = new(StringComparer.Ordinal);
    public DateTimeOffset ExpiresAtUtc { get; set; }
    public long Revision { get; set; }
}
