namespace BudgetBoard.Database.Interfaces;

/// <summary>
/// Stores large binary data, such as the trained auto-categorizer model, outside of normal tables.
/// </summary>
public interface ILargeObjectStore
{
    /// <summary>
    /// Saves the data and returns its new ID. Deletes the object with the given ID, unless it's 0.
    /// </summary>
    Task<long> WriteLargeObjectAsync(long objectId, byte[] data);

    Task<byte[]?> ReadLargeObjectAsync(long objectId);
}
