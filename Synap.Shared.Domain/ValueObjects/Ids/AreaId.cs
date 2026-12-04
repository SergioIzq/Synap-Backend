using SergioIzq.Domain.Kernel.Abstractions.Results;
using SergioIzq.Domain.Kernel.Interfaces;

namespace Synap.Shared.Domain.ValueObjects.Ids;

public readonly record struct AreaId : IGuidValueObject
{
    public Guid Value { get; init; }

    [Obsolete("Use AreaId.Create() for validation or AreaId.CreateFromDatabase() from infrastructure.", error: true)]
    public AreaId()
    {
        Value = Guid.Empty;
    }

    public AreaId(Guid value)
    {
        Value = value;
    }

    public static Result<AreaId> Create(Guid value)
    {
        if (value == Guid.Empty)
        {
            return Result.Failure<AreaId>(Error.Validation("El identificador del elemento no puede estar vacío."));
        }

        return Result.Success(new AreaId(value));
    }

    public static AreaId CreateFromDatabase(Guid value) => new(value);
}
