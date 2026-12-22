using SergioIzq.Domain.Kernel.Abstractions.Results;
using SergioIzq.Domain.Kernel.Interfaces;

namespace Synap.Shared.Domain.ValueObjects.Ids;

public readonly record struct GoalId : IGuidValueObject
{
    public Guid Value { get; init; }

    [Obsolete("Use GoalId.Create() for validation or GoalId.CreateFromDatabase() from infrastructure.", error: true)]
    public GoalId()
    {
        Value = Guid.Empty;
    }

    public GoalId(Guid value)
    {
        Value = value;
    }

    public static Result<GoalId> Create(Guid value)
    {
        if (value == Guid.Empty)
        {
            return Result.Failure<GoalId>(Error.Validation("El identificador del objetivo no puede estar vacío."));
        }

        return Result.Success(new GoalId(value));
    }

    public static GoalId CreateFromDatabase(Guid value) => new(value);
}
