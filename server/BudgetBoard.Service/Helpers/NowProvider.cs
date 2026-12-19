namespace BudgetBoard.Service.Helpers;

/// <summary>
/// Gives the current time. Use this instead of DateTime.Now, so tests can choose the date.
/// </summary>
public interface INowProvider
{
    DateTime Now { get; }
    DateTime UtcNow { get; }
    DateOnly Today { get; }
}

public class NowProvider : INowProvider
{
    public DateTime Now => DateTime.Now;
    public DateTime UtcNow => DateTime.UtcNow;
    public DateOnly Today => DateOnly.FromDateTime(DateTime.Now);
}
