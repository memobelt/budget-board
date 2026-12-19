namespace BudgetBoard.Database.Models;

/// <summary>
/// A label the user can put on any number of transactions.
/// </summary>
public class Tag
{
    public const int MaxValueLength = 50;

    public Guid ID { get; set; } = Guid.NewGuid();
    public required Guid UserID { get; set; }
    /// <summary>
    /// The tag as the user typed it.
    /// </summary>
    public required string Value { get; set; }
    /// <summary>
    /// The tag in upper case. Unique per user, so "Food" and "food" are the same tag.
    /// </summary>
    public required string NormalizedValue { get; set; }

    public ApplicationUser? User { get; set; }
    public ICollection<TransactionTag> TransactionTags { get; set; } = [];
}
