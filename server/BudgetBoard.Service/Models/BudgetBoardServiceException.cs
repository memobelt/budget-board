namespace BudgetBoard.Service.Models;

/// <summary>
/// An expected error. Its message is shown to the user, so translate it with ResponseStrings and
/// leave out technical details.
/// </summary>
public class BudgetBoardServiceException : Exception
{
    public BudgetBoardServiceException() { }

    public BudgetBoardServiceException(string? message)
        : base(message) { }

    public BudgetBoardServiceException(string? message, Exception? innerException)
        : base(message, innerException) { }
}
