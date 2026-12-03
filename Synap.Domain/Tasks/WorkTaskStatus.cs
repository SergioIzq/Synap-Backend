namespace Synap.Domain;

/// <summary>Se guarda como smallint (ambitos-y-tareas design.md D4); el orden importa a los contadores.</summary>
public enum WorkTaskStatus : short
{
    Todo = 0,
    InProgress = 1,
    Done = 2,
}

public enum WorkTaskPriority : short
{
    Low = 0,
    Medium = 1,
    High = 2,
}

/// <summary>
/// Los nombres con los que viajan estado y prioridad por la API: el mismo estilo que los estados de
/// nota (`inProgress`), y un valor desconocido se responde con un mensaje en español en vez de un
/// 400 genérico de deserialización.
/// </summary>
public static class WorkTaskWire
{
    public static readonly IReadOnlyList<string> StatusValues = ["todo", "inProgress", "done"];
    public static readonly IReadOnlyList<string> PriorityValues = ["low", "medium", "high"];

    public static string ToWire(WorkTaskStatus status) => status switch
    {
        WorkTaskStatus.Todo => "todo",
        WorkTaskStatus.InProgress => "inProgress",
        _ => "done",
    };

    public static string ToWire(WorkTaskPriority priority) => priority switch
    {
        WorkTaskPriority.Low => "low",
        WorkTaskPriority.Medium => "medium",
        _ => "high",
    };

    public static WorkTaskStatus? ParseStatus(string? value) => value switch
    {
        "todo" => WorkTaskStatus.Todo,
        "inProgress" => WorkTaskStatus.InProgress,
        "done" => WorkTaskStatus.Done,
        _ => null,
    };

    public static WorkTaskPriority? ParsePriority(string? value) => value switch
    {
        "low" => WorkTaskPriority.Low,
        "medium" => WorkTaskPriority.Medium,
        "high" => WorkTaskPriority.High,
        _ => null,
    };
}
