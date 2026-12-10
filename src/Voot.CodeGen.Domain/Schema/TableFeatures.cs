namespace Voot.CodeGen.Domain.Schema;

/// <summary>Kinds of table with their own <c>CREATE TABLE</c> options.</summary>
[Flags]
public enum TableFeatures
{
    None = 0,
    MemoryOptimized = 1,
    GraphNode = 2,
    GraphEdge = 4,
    Ledger = 8
}
