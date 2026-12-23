using MediatR;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using SergioIzq.AspNetCore.Kernel.Controllers;
using Synap.Application.Features.Reminders.Commands;
using Synap.Application.Features.Briefing.Commands;
using Synap.Application.Features.Calendar.Commands;
using Synap.Application.Features.Kash;

using Synap.Application.Features.Settings.Commands;
using Synap.Application.Features.Settings.Queries;

namespace Synap.Api.Controllers;

/// <summary>
/// The user's own settings (specs/user-settings). Authenticated through the global
/// FallbackPolicy like every other controller. The routes that reach Groq (saving a key,
/// listing or choosing a model) share the AI-heavy rate limit, since each one is an outbound
/// call made with the user's key. The personal access token keeps its existing
/// /api/auth/api-token routes.
/// </summary>
[ApiController]
[Route("api/settings")]
public class SettingsController : AbsController
{
    public SettingsController(ISender sender) : base(sender)
    {
    }

    [HttpGet]
    public async Task<IActionResult> Get()
        => await SendAndHandleAsync(new GetSettingsQuery());

    [HttpPut("ai/groq-key")]
    [EnableRateLimiting(RateLimitPolicies.AiHeavy)]
    public async Task<IActionResult> SaveGroqKey([FromBody] SaveGroqKeyRequest request)
        => await SendAndHandleAsync(new SaveGroqApiKeyCommand(request.ApiKey));

    [HttpDelete("ai/groq-key")]
    public async Task<IActionResult> DeleteGroqKey()
        => await SendAndHandleAsync(new DeleteGroqApiKeyCommand());

    [HttpGet("ai/models")]
    [EnableRateLimiting(RateLimitPolicies.AiHeavy)]
    public async Task<IActionResult> ListModels()
        => await SendAndHandleAsync(new ListGroqModelsQuery());

    [HttpPut("ai/model")]
    [EnableRateLimiting(RateLimitPolicies.AiHeavy)]
    public async Task<IActionResult> SetModel([FromBody] SetModelRequest request)
        => await SendAndHandleAsync(new SetGroqModelCommand(request.Model));

    /// <summary>Lo que ha gastado hoy el asistente y lo que queda; no contacta con Groq.</summary>
    [HttpGet("ai-usage")]
    public async Task<IActionResult> AiUsage()
        => await SendAndHandleAsync(new GetAiUsageQuery());

    // ---- The morning briefing (specs/briefing) ----

    /// <summary>Turns it on or off and sets the local hour; the hour is kept when turning it off.</summary>
    [HttpPut("briefing")]
    public async Task<IActionResult> SetBriefing([FromBody] SetBriefingRequest request)
        => await SendAndHandleAsync(new SetBriefingCommand(request.Enabled, request.Hour));

    /// <summary>
    /// Sends the briefing now, without waiting for the chosen hour and without consuming the day's
    /// automatic one (specs/briefing "A briefing can be asked for at any moment").
    /// </summary>
    /// <summary>El aviso de la revisión semanal: día de 0 (domingo) a 6 (sábado) y hora local.</summary>
    [HttpPut("weekly-review")]
    public async Task<IActionResult> SetWeeklyReview([FromBody] SetWeeklyReviewRequest request)
        => await SendAndHandleAsync(new SetWeeklyReviewReminderCommand(request.Enabled, request.Day, request.Hour));

    [HttpPost("briefing/send")]
    public async Task<IActionResult> SendBriefingNow()
        => await SendAndHandleAsync(new SendBriefingNowCommand());

    // ---- Telegram, for reminder delivery (specs/reminders) ----

    [HttpGet("telegram")]
    public async Task<IActionResult> TelegramStatus()
        => await SendAndHandleAsync(new GetTelegramStatusQuery());

    /// <summary>Issues the single-use code the user forwards to the bot; it is returned only here.</summary>
    [HttpPost("telegram/link")]
    public async Task<IActionResult> StartTelegramLink()
        => await SendAndHandleAsync(new StartTelegramLinkCommand());

    [HttpDelete("telegram")]
    public async Task<IActionResult> DisconnectTelegram()
        => await SendAndHandleAsync(new DisconnectTelegramCommand());

    // ---- El calendario (specs/calendar-integration) ----

    /// <summary>Conecta un CalDAV tras comprobarlo contra el servidor; un fallo conserva la conexión anterior.</summary>
    [HttpPut("calendar/caldav")]
    public async Task<IActionResult> ConnectCalDavCalendar([FromBody] ConnectCalDavRequest request)
        => await SendAndHandleAsync(new ConnectCalDavCalendarCommand(request.Url, request.Username, request.Password));

    /// <summary>Borra la conexión; en Google, además pide la revocación sin depender de ella.</summary>
    [HttpDelete("calendar")]
    public async Task<IActionResult> DisconnectCalendar()
        => await SendAndHandleAsync(new DisconnectCalendarCommand());

    // ---- Kash (specs/conexion-kash) ----

    /// <summary>Conecta Kash tras comprobar el token con Kash; un fallo conserva la conexión anterior.</summary>
    [HttpPut("kash")]
    public async Task<IActionResult> ConnectKash([FromBody] ConnectKashRequest request)
        => await SendAndHandleAsync(new ConnectKashCommand(request.Token));

    /// <summary>Si el briefing incluye los avisos de Kash; entonces los importes van por Telegram.</summary>
    [HttpPut("kash/briefing")]
    public async Task<IActionResult> SetKashBriefing([FromBody] SetKashBriefingRequest request)
        => await SendAndHandleAsync(new SetKashBriefingCommand(request.Include));

    /// <summary>Si el asistente puede leer las finanzas; entonces lo que lea pasa por Groq.</summary>
    [HttpPut("kash/assistant")]
    public async Task<IActionResult> SetKashAssistant([FromBody] SetKashAssistantRequest request)
        => await SendAndHandleAsync(new SetKashAssistantCommand(request.Allow));

    [HttpDelete("kash")]
    public async Task<IActionResult> DisconnectKash()
        => await SendAndHandleAsync(new DisconnectKashCommand());

    public sealed record ConnectKashRequest(string? Token);

    public sealed record SetKashBriefingRequest(bool Include);

    public sealed record SetKashAssistantRequest(bool Allow);

    public sealed record SaveGroqKeyRequest(string ApiKey);

    public sealed record ConnectCalDavRequest(string? Url, string? Username, string? Password);

    public sealed record SetModelRequest(string? Model);

    /// <summary>Hour is the local hour of the user's own day, 0-23; ignored when turning it off.</summary>
    public sealed record SetBriefingRequest(bool Enabled, int? Hour);

    public sealed record SetWeeklyReviewRequest(bool Enabled, int? Day, int? Hour);
}
