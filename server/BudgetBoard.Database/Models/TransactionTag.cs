namespace BudgetBoard.Database.Models;

/// <summary>
/// Connects one transaction to one tag (a many-to-many join table).
/// </summary>
public class TransactionTag
{
    public required Guid TransactionID { get; set; }
    public required Guid TagID { get; set; }

    public Transaction? Transaction { get; set; }
    public Tag? Tag { get; set; }
}
