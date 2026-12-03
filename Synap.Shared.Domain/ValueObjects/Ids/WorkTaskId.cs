using SergioIzq.Domain.Kernel.Abstractions.Results;
using SergioIzq.Domain.Kernel.Interfaces;

namespace Synap.Shared.Domain.ValueObjects.Ids;

public readonly record struct WorkTaskId : IGuidValueObject
{
    public Guid Value { get; init; }

    [Obsolete("Use WorkTaskId.Create() for validation or WorkTaskId.CreateFromDatabase() from infrastructure.", error: true)]
    public WorkTaskId()
    {
        Value = Guid.Empty;
    }

    public WorkTaskId(Guid value)
    {
        Value = value;
    }

    public static Result<WorkTaskId> Create(Guid value)
    {
        if (value == Guid.Empty)
        {
            return Result.Failure<WorkTaskId>(Error.Validation("El identificador de la tarea no puede estar vacío."));
        }

        return Result.Success(new WorkTaskId(value));
    }

    public static WorkTaskId CreateFromDatabase(Guid value) => new(value);
}
