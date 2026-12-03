using SergioIzq.Domain.Kernel.Abstractions.Results;
using SergioIzq.Domain.Kernel.Interfaces;

namespace Synap.Shared.Domain.ValueObjects.Ids;

public readonly record struct ChecklistItemId : IGuidValueObject
{
    public Guid Value { get; init; }

    [Obsolete("Use ChecklistItemId.Create() for validation or ChecklistItemId.CreateFromDatabase() from infrastructure.", error: true)]
    public ChecklistItemId()
    {
        Value = Guid.Empty;
    }

    public ChecklistItemId(Guid value)
    {
        Value = value;
    }

    public static Result<ChecklistItemId> Create(Guid value)
    {
        if (value == Guid.Empty)
        {
            return Result.Failure<ChecklistItemId>(Error.Validation("El identificador del ítem no puede estar vacío."));
        }

        return Result.Success(new ChecklistItemId(value));
    }

    public static ChecklistItemId CreateFromDatabase(Guid value) => new(value);
}
