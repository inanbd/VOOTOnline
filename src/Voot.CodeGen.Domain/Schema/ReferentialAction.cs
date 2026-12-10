namespace Voot.CodeGen.Domain.Schema;

/// <summary>
/// What a foreign key does to the dependent rows when the referenced row is deleted or its key
/// updated. The values match <c>sys.foreign_keys.delete_referential_action</c>.
/// </summary>
public enum ReferentialAction
{
    NoAction = 0,
    Cascade = 1,
    SetNull = 2,
    SetDefault = 3
}
