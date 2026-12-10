namespace Voot.CodeGen.Domain.Schema;

/// <summary>
/// What SQL Server writes into a <c>GENERATED ALWAYS</c> column. The values match the
/// catalog's <c>sys.columns.generated_always_type</c>.
/// </summary>
public enum GeneratedAlwaysKind
{
    None = 0,
    RowStart = 1,
    RowEnd = 2,
    TransactionIdStart = 7,
    TransactionIdEnd = 8,
    SequenceNumberStart = 9,
    SequenceNumberEnd = 10
}
