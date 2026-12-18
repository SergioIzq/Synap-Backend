namespace Synap.Domain;

/// <summary>
/// Por dónde llegó una nota o tarea que sigue en la bandeja de entrada (specs/bandeja «Qué entra
/// en la bandeja»). Null en la entidad = fuera de la bandeja (bandeja-y-revision-semanal D1).
/// </summary>
public enum InboxOrigin
{
    Telegram,
    Atajo,
}
