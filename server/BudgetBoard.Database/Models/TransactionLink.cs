namespace BudgetBoard.Database.Models;

/// <summary>
/// Marks two transactions as the two sides of one transfer between the user's accounts, e.g. -100
/// from checking and +100 into savings. A transaction can be in at most one link.
/// "Source" is the transaction the user linked from. It doesn't say which way the money went.
/// </summary>
public class TransactionLink
{
    public Guid ID { get; set; } = Guid.NewGuid();

    public required Guid SourceTransactionID { get; set; }
    public Transaction? SourceTransaction { get; set; }

    public required Guid TargetTransactionID { get; set; }
    public Transaction? TargetTransaction { get; set; }
}
