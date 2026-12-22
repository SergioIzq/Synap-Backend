using SergioIzq.Domain.Kernel.Abstractions.Results;
using SergioIzq.Domain.Kernel.Interfaces;

namespace Synap.Shared.Domain.ValueObjects.Ids;

public readonly record struct JournalEntryId : IGuidValueObject
{
    public Guid Value { get; init; }

    [Obsolete("Use JournalEntryId.Create() for validation or JournalEntryId.CreateFromDatabase() from infrastructure.", error: true)]
    public JournalEntryId()
    {
        Value = Guid.Empty;
    }

    public JournalEntryId(Guid value)
    {
        Value = value;
    }

    public static Result<JournalEntryId> Create(Guid value)
    {
        if (value == Guid.Empty)
        {
            return Result.Failure<JournalEntryId>(Error.Validation("El identificador de la entrada de diario no puede estar vacío."));
        }

        return Result.Success(new JournalEntryId(value));
    }

    public static JournalEntryId CreateFromDatabase(Guid value) => new(value);
}
