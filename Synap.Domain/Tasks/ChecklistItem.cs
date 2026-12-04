using SergioIzq.Domain.Kernel.Abstractions;
using SergioIzq.Domain.Kernel.Abstractions.Results;
using Synap.Shared.Domain.ValueObjects.Ids;
using System.ComponentModel.DataAnnotations.Schema;

namespace Synap.Domain;

/// <summary>Un paso de la checklist de una tarea; solo se cambia a través de <see cref="WorkTask"/>.</summary>
[Table("task_checklist_items")]
public sealed class ChecklistItem : AbsEntity<ChecklistItemId>
{
    public const int MaxTextLength = 200;

    public static readonly Error EmptyText = Error.Validation("El ítem de la checklist no puede estar vacío.");
    public static readonly Error TextTooLong = Error.Validation($"El ítem de la checklist no puede superar los {MaxTextLength} caracteres.");

    private ChecklistItem() : base(ChecklistItemId.Create(Guid.NewGuid()).Value)
    {
    }

    private ChecklistItem(ChecklistItemId id, WorkTaskId taskId, string text, int position) : base(id)
    {
        TaskId = taskId;
        Text = text;
        Position = position;
    }

    public WorkTaskId TaskId { get; private set; }
    public string Text { get; private set; } = null!;
    public bool Done { get; private set; }
    public int Position { get; private set; }

    internal static Result<ChecklistItem> Create(WorkTaskId taskId, string? text, int position)
    {
        var validated = Validate(text);
        return validated.IsFailure
            ? Result.Failure<ChecklistItem>(validated.Error)
            : Result.Success(new ChecklistItem(ChecklistItemId.Create(Guid.NewGuid()).Value, taskId, validated.Value, position));
    }

    internal Result Rename(string? text)
    {
        var validated = Validate(text);
        if (validated.IsFailure)
        {
            return validated;
        }

        Text = validated.Value;
        return Result.Success();
    }

    internal void SetDone(bool done) => Done = done;

    internal void MoveTo(int position) => Position = position;

    private static Result<string> Validate(string? text)
    {
        var trimmed = text?.Trim() ?? string.Empty;
        if (trimmed.Length == 0)
        {
            return Result.Failure<string>(EmptyText);
        }

        return trimmed.Length > MaxTextLength ? Result.Failure<string>(TextTooLong) : Result.Success(trimmed);
    }
}
