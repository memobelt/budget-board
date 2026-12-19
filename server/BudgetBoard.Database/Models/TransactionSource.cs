namespace BudgetBoard.Database.Models;

/// <summary>
/// Where a transaction came from: entered or imported by the user, or synced by a provider.
/// </summary>
public static class TransactionSource
{
    public const string Manual = "Manual";
    public const string SimpleFIN = "SimpleFIN";
    public const string LunchFlow = "LunchFlow";

    private static readonly HashSet<string> _allowedValues = new(
        [Manual, SimpleFIN, LunchFlow],
        StringComparer.Ordinal
    );
    public static IReadOnlyCollection<string> AllowedValues => _allowedValues;

    public static bool IsValid(string source)
    {
        return _allowedValues.Contains(source);
    }
}
