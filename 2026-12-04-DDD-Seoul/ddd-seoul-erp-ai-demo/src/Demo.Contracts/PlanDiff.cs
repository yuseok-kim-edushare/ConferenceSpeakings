using System.Globalization;

namespace Demo.Contracts;

/// <summary>One field the user is asked to approve. Inserts leave <see cref="Before"/> null.</summary>
public sealed record PlanChange(string Field, string? Before, string? After)
{
    public static PlanChange Insert(string field, object? after)
        => new(field, null, Format(after));

    public static PlanChange Update(string field, object? before, object? after)
        => new(field, Format(before), Format(after));

    public static PlanChange Delete(string field, object? before)
        => new(field, Format(before), null);

    private static string? Format(object? value) => value switch
    {
        null => null,
        string text => text,
        IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString()
    };
}

/// <summary>The preview shown to the user. Execute must apply this plan, not a second interpretation of the payload.</summary>
public sealed record PlanDiff(
    string TargetTable,
    IReadOnlyList<PlanChange> Changes,
    int EstimatedAffectedRows,
    string? Note = null);

/// <summary>Thrown when the row count at execute does not match the count preview promised.</summary>
public sealed class ModulePlanMismatchException : InvalidOperationException
{
    public ModulePlanMismatchException(string message) : base(message) { }
}

/// <summary>Plan values that must not appear in the user-facing diff (actor, request id).</summary>
[AttributeUsage(AttributeTargets.Property)]
public sealed class NotInDiffAttribute : Attribute;
