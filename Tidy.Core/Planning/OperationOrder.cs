namespace Tidy.Core.Planning;

/// <summary>The order the executor should run approved operations in.</summary>
public static class OperationOrder
{
    public static IReadOnlyList<PlannedOperation> ForExecution(IEnumerable<PlannedOperation> operations)
    {
        var ops = operations.ToList();
        return
        [
            .. ops.Where(o => o.Type == OperationType.CreateFolder),
            // Removals before moves: a duplicate being removed may sit exactly where a
            // kept copy is about to land, and should not force a "(2)" rename.
            .. ops.Where(o => o.Type == OperationType.Remove),
            .. ops.Where(o => o.Type == OperationType.Move),
            // Folder deletions last: by then nothing else will touch those folders.
            .. ops.Where(o => o.Type == OperationType.DeleteEmptyFolder),
        ];
    }
}
