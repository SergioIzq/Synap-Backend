using Synap.Application.Features.Assistant.Agent;
using Synap.Domain;

namespace Synap.UnitTests.Features.Assistant;

/// <summary>optimizar-asistente 1.1: qué frases merecen gastar una petición en comprobar la respuesta.</summary>
public class AgentClaimSignalsTests
{
    private static readonly AssistantAction NoteDone = new(AssistantActionType.NoteCreated, Guid.NewGuid(), "Nota");
    private static readonly AssistantAction ReminderDone = new(AssistantActionType.ReminderCreated, Text: "algo");
    private static readonly AssistantAction MemoryDone = new(AssistantActionType.MemorySaved, Text: "algo");
    private static readonly AssistantAction CalendarRead = new(AssistantActionType.CalendarRead, Text: "hoy");
    private static readonly AssistantAction JournalRead = new(AssistantActionType.JournalRead, Text: "hoy");

    private static UnbackedSignals Of(string question, string answer, params AssistantAction[] actions)
        => AgentClaimSignals.Unbacked(question, answer, actions);

    [Theory]
    [InlineData("Apúntame que el martes renuevo el SSL")]
    [InlineData("apunta que el martes renuevo el SSL")]
    [InlineData("¿Puedes anotar esto?")]
    [InlineData("Quiero que me guardes esta idea")]
    [InlineData("Crea una nota con la receta")]
    [InlineData("añade leche a la lista")]
    [InlineData("anade leche a la lista")]
    [InlineData("Ponme un recordatorio para el lunes")]
    [InlineData("Recuérdame llamar a Ana")]
    [InlineData("recuerdame llamar a Ana")]
    [InlineData("¿Me avisas el viernes?")]
    [InlineData("AVÍSAME a las ocho")]
    [InlineData("Recuerda que uso Ubuntu")]
    [InlineData("Ten en cuenta que soy vegetariano")]
    [InlineData("No olvides que mañana tengo dentista")]
    [InlineData("Etiqueta mi nota de Docker como #infra")]
    [InlineData("Busca mi nota de Docker y etiquétala")]
    [InlineData("Sí")]
    [InlineData("Vale, hazlo")]
    [InlineData("Remind me to call Ana")]
    [InlineData("Write this down: buy milk")]
    [InlineData("Save a note about nginx")]
    [InlineData("Remember that I use Ubuntu")]
    [InlineData("Please tag my Docker note")]
    public void A_question_that_asks_for_an_action_is_a_signal(string question)
        => Assert.True(Of(question, "De acuerdo.").InQuestion);

    [Theory]
    // La frase del fallo original (observable-failures).
    [InlineData("Listo, te recuerdo hoy a las 20:20.")]
    [InlineData("He creado la nota.")]
    [InlineData("He **creado** la nota.")]
    [InlineData("Te lo he apuntado.")]
    [InlineData("Ya te he puesto el recordatorio.")]
    [InlineData("Se ha añadido la etiqueta #infra a tu nota.")]
    [InlineData("La nota ha sido creada correctamente.")]
    [InlineData("Queda guardado.")]
    [InlineData("Apuntado.")]
    [InlineData("¡Hecho!")]
    [InlineData("Perfecto. Anotado, que descanses.")]
    [InlineData("Creé la nota que pedías.")]
    [InlineData("cree la nota que pedias")]
    [InlineData("Lo apunto.")]
    [InlineData("Lo tendré en cuenta.")]
    [InlineData("Te avisaré el lunes a las nueve.")]
    [InlineData("te avisare el lunes")]
    [InlineData("Voy a recordarte la cita mañana.")]
    [InlineData("Recibirás un aviso a las ocho.")]
    [InlineData("Recordatorio puesto para el lunes.")]
    [InlineData("Ya tienes el recordatorio para el lunes.")]
    [InlineData("I've created the note.")]
    [InlineData("I’ve just saved it.")]
    [InlineData("Your reminder is set.")]
    [InlineData("The note has been created.")]
    [InlineData("I'll remind you on Monday.")]
    [InlineData("Done.")]
    public void An_answer_that_announces_an_action_is_a_signal(string answer)
        => Assert.True(Of("¿y el lunes?", answer).InAnswer);

    [Theory]
    [InlineData("hola", "¡Hola! ¿En qué puedo ayudarte?")]
    [InlineData("gracias", "¡De nada!")]
    [InlineData("¿Qué tengo apuntado sobre Docker?", "Según tus notas, `docker compose down -v` borra los volúmenes.")]
    [InlineData("¿Qué tengo apuntado sobre Docker?", "Tienes una nota sobre volúmenes y otra sobre redes.")]
    [InlineData("que tengo apuntado sobre docker", "No tienes nada apuntado sobre Docker.")]
    [InlineData("¿Qué nota habla de nginx?", "Tu apunte de nginx explica cómo configurar el proxy.")]
    [InlineData("¿Qué dice mi nota de CORS?", "Que lo arreglaste reiniciando la API.")]
    [InlineData("¿Qué tengo mañana?", "Mañana tienes dentista a las 10:00 y una reunión a las 16:00.")]
    [InlineData("¿Cómo estuve la semana pasada?", "Dormiste mal el martes, pero el jueves estabas contento.")]
    [InlineData("What do I know about Docker?", "Your notes say that volumes persist after a restart.")]
    [InlineData("Si uso Ubuntu, ¿qué versión de nginx me conviene?", "La 1.26, según tu nota del servidor.")]
    public void A_normal_exchange_has_no_signal(string question, string answer)
        => Assert.False(Of(question, answer).Any);

    [Theory]
    [InlineData("He creado la nota.")]
    [InlineData("Apuntado.")]
    [InlineData("Hecho: ya tienes la nota.")]
    public void An_action_of_that_type_backs_the_claim(string answer)
        => Assert.False(Of("Apúntame esto", answer, NoteDone).Any);

    [Fact]
    public void A_note_created_with_tags_backs_the_tags_too()
    {
        var tagged = NoteDone with { Tags = ["infra"] };

        Assert.False(Of("Apunta esto y ponle la etiqueta infra", "He creado la nota con la etiqueta #infra.", tagged).Any);
        Assert.True(Of("Apunta esto", "He creado la nota con la etiqueta #infra.", NoteDone).InAnswer);
    }

    [Theory]
    [InlineData("He etiquetado la nota como #docker.")]
    [InlineData("He añadido la etiqueta #docker a tu nota.")]
    [InlineData("Hecho: la etiqueta #docker ya está puesta en la nota.")]
    public void Tagging_an_existing_note_does_not_claim_a_new_one(string answer)
    {
        Assert.False(Of("Etiqueta mi nota de Docker", answer, new AssistantAction(AssistantActionType.TagsAdded, Guid.NewGuid())).Any);
        Assert.True(Of("Etiqueta mi nota de Docker", answer).InAnswer);
    }

    [Fact]
    public void A_saved_fact_backs_an_ambiguous_verb()
        => Assert.False(Of("Recuerda que uso Ubuntu", "Guardado, lo tendré en cuenta.", MemoryDone).Any);

    [Theory]
    [InlineData("He creado la nota y el recordatorio.")]
    [InlineData("He creado la nota. Te avisaré el lunes.")]
    [InlineData("He creado la nota y te aviso el lunes.")]
    public void An_action_of_one_type_does_not_back_another(string answer)
    {
        Assert.True(Of("¿?", answer, NoteDone).InAnswer);
        Assert.False(Of("¿?", answer, NoteDone, ReminderDone).InAnswer);
    }

    [Fact]
    public void Reading_the_calendar_or_the_journal_backs_nothing()
    {
        Assert.True(Of("¿qué tengo hoy?", "Tienes dentista. Te he puesto un recordatorio.", CalendarRead, JournalRead).InAnswer);
        Assert.Empty(AgentClaimSignals.Written([CalendarRead, JournalRead]));
    }

    /// <summary>Un texto largo pegado no puede dejar el asistente pensando: los patrones son lineales o casi.</summary>
    [Fact]
    public void A_long_text_is_checked_quickly()
    {
        var text = string.Concat(Enumerable.Repeat("he ya queda en la lista que el lunes ponme algo ", 3_000));

        var watch = System.Diagnostics.Stopwatch.StartNew();
        Of(text, text);

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(3), $"ha tardado {watch.Elapsed}");
    }
}
