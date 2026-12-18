using SergioIzq.Domain.Kernel.Abstractions.Results;
using SergioIzq.Domain.Kernel.Interfaces;

namespace Synap.Shared.Domain.ValueObjects.Ids;

public readonly record struct HabitId : IGuidValueObject
{
    public Guid Value { get; init; }

    [Obsolete("Use HabitId.Create() for validation or HabitId.CreateFromDatabase() from infrastructure.", error: true)]
    public HabitId()
    {
        Value = Guid.Empty;
    }

    public HabitId(Guid value)
    {
        Value = value;
    }

    public static Result<HabitId> Create(Guid value)
    {
        if (value == Guid.Empty)
        {
            return Result.Failure<HabitId>(Error.Validation("El identificador del hábito no puede estar vacío."));
        }

        return Result.Success(new HabitId(value));
    }

    public static HabitId CreateFromDatabase(Guid value) => new(value);
}
