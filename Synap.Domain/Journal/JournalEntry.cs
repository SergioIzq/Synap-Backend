using SergioIzq.Domain.Kernel.Abstractions;
using SergioIzq.Domain.Kernel.Abstractions.Results;
using Synap.Shared.Domain.ValueObjects.Ids;
using System.ComponentModel.DataAnnotations.Schema;

namespace Synap.Domain;

/// <summary>Cómo fue el día, de peor a mejor (specs/diario «Una entrada por día»).</summary>
public enum JournalMood : short
{
    VeryBad = 1,
    Bad = 2,
    Neutral = 3,
    Good = 4,
    VeryGood = 5,
}

/// <summary>
/// La entrada de diario de un usuario en un día local suyo (specs/diario). Hay como mucho una por
/// día, y ese día es su clave en la API; el índice único lo garantiza (diario design.md D1 y D2).
/// </summary>
[Table("journal_entries")]
public sealed class JournalEntry : AbsEntity<JournalEntryId>
{
    public const int MaxTextLength = 20_000;

    public static readonly Error EmptyText = Error.Validation("Escribe algo antes de guardar la entrada.");
    public static readonly Error TextTooLong = Error.Validation($"La entrada no puede superar los {MaxTextLength} caracteres.");
    public static readonly Error FutureDay = Error.Validation("No puedes escribir en el diario de un día que aún no ha llegado.");

    private JournalEntry() : base(JournalEntryId.Create(Guid.NewGuid()).Value)
    {
    }

    public UserId UserId { get; private set; }
    public DateOnly Day { get; private set; }
    public string Text { get; private set; } = string.Empty;
    public JournalMood? Mood { get; private set; }
    public DateTime UpdatedAt { get; private set; }

    /// <param name="today">El día local de hoy del usuario.</param>
    public static Result<JournalEntry> Write(UserId userId, DateOnly day, string? text, JournalMood? mood, DateOnly today)
    {
        var trimmed = text?.Trim() ?? string.Empty;
        if (day > today) return Result.Failure<JournalEntry>(FutureDay);
        if (trimmed.Length == 0) return Result.Failure<JournalEntry>(EmptyText);
        if (trimmed.Length > MaxTextLength) return Result.Failure<JournalEntry>(TextTooLong);

        return Result.Success(new JournalEntry { UserId = userId, Day = day, Text = trimmed, Mood = mood });
    }
}
