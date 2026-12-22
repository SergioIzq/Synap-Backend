using SergioIzq.Domain.Kernel.Abstractions.Results;
using SergioIzq.Domain.Kernel.Interfaces;

namespace Synap.Shared.Domain.ValueObjects.Ids;

public readonly record struct TaskTemplateId : IGuidValueObject
{
    public Guid Value { get; init; }

    [Obsolete("Use TaskTemplateId.Create() for validation or TaskTemplateId.CreateFromDatabase() from infrastructure.", error: true)]
    public TaskTemplateId()
    {
        Value = Guid.Empty;
    }

    public TaskTemplateId(Guid value)
    {
        Value = value;
    }

    public static Result<TaskTemplateId> Create(Guid value)
    {
        if (value == Guid.Empty)
        {
            return Result.Failure<TaskTemplateId>(Error.Validation("El identificador de la plantilla no puede estar vacío."));
        }

        return Result.Success(new TaskTemplateId(value));
    }

    public static TaskTemplateId CreateFromDatabase(Guid value) => new(value);
}
