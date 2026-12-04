using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Synap.Application.Features.Reminders;
using Synap.Api.Telegram;
using Synap.Application.Features.Reminders.Commands;
using System.Text.Json;

namespace Synap.Api.Controllers;

/// <summary>
/// The Telegram bot's webhook (assistant-reminders design.md Decision 4). Anonymous - Telegram
/// can't hold a Synap session - so the shared secret Telegram echoes in a header is what proves the
/// call came from Telegram.
///
/// Always answers 200, even for an update it ignores or one that fails: a non-2xx makes Telegram
/// retry the same update for hours.
/// </summary>
[ApiController]
[Route("api/telegram")]
[AllowAnonymous]
public class TelegramController : ControllerBase
{
    /// <summary>The header Telegram sends when the webhook was registered with a secret_token.</summary>
    private const string SecretHeader = "X-Telegram-Bot-Api-Secret-Token";

    private readonly ISender _sender;
    private readonly TelegramSettings _settings;
    private readonly WebhookRejectionRecorder _rejections;
    private readonly ILogger<TelegramController> _logger;

    public TelegramController(
        ISender sender,
        IOptions<TelegramSettings> settings,
        WebhookRejectionRecorder rejections,
        ILogger<TelegramController> logger)
    {
        _sender = sender;
        _settings = settings.Value;
        _rejections = rejections;
        _logger = logger;
    }

    [HttpPost("webhook")]
    public async Task<IActionResult> Webhook([FromBody] JsonElement update)
    {
        if (!IsFromTelegram())
        {
            // 401 rather than 200: this is not Telegram, so there is no retry to worry about.
            return Unauthorized();
        }

        var parsed = Parse(update);
        if (parsed is not null)
        {
            await _sender.Send(new ProcessTelegramUpdateCommand(parsed));
        }

        return Ok();
    }

    /// <summary>
    /// A configured secret must match exactly. With delivery turned off the endpoint accepts
    /// nothing at all: there is no bot, so any call is noise.
    ///
    /// The reason is recorded, the answer is not: the caller still gets a bare 401 that reveals
    /// nothing about the configuration, while whoever operates Synap can tell "delivery is off"
    /// from "the secret does not match" - two identical silences that cost an afternoon.
    /// </summary>
    private bool IsFromTelegram()
    {
        if (!_settings.Enabled || string.IsNullOrWhiteSpace(_settings.WebhookSecret))
        {
            Record("delivery-off", "A Telegram webhook call was rejected: delivery is turned off or no webhook secret is configured");
            return false;
        }

        if (Request.Headers.TryGetValue(SecretHeader, out var sent)
            && CryptographicEquals(sent.ToString(), _settings.WebhookSecret))
        {
            return true;
        }

        Record("secret-mismatch", "A Telegram webhook call was rejected: the secret it carried does not match the configured one");
        return false;
    }

    private void Record(string reason, string message)
    {
        if (_rejections.ShouldRecord(reason, DateTime.UtcNow))
        {
            _logger.LogWarning("{Message}", message);
        }
    }

    private static bool CryptographicEquals(string sent, string expected)
        => System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(
            System.Text.Encoding.UTF8.GetBytes(sent), System.Text.Encoding.UTF8.GetBytes(expected));

    /// <summary>
    /// Only the shapes Synap acts on, out of Telegram's much larger update object: a message (text,
    /// voice, or anything else marked as unsupported) or a press on an inline button. Null for
    /// anything that is neither (a channel post, an edited message...).
    /// </summary>
    private static TelegramUpdate? Parse(JsonElement update)
    {
        if (update.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        if (update.TryGetProperty("callback_query", out var callback) && callback.ValueKind == JsonValueKind.Object)
        {
            var message = Property(callback, "message");
            var chatId = ChatIdOf(message);
            var id = String(callback, "id");
            if (chatId is null || id is null || message is null || !message.Value.TryGetProperty("message_id", out var messageId))
            {
                return null;
            }

            return new TelegramUpdate(null, new TelegramCallback(id, chatId, messageId.GetInt64(), String(callback, "data")));
        }

        if (update.TryGetProperty("message", out var incoming) && incoming.ValueKind == JsonValueKind.Object)
        {
            var chatId = ChatIdOf(incoming);
            if (chatId is null)
            {
                return null;
            }

            var text = String(incoming, "text");
            var messageId = incoming.TryGetProperty("message_id", out var id) && id.ValueKind == JsonValueKind.Number ? id.GetInt64() : 0;
            var voice = Property(incoming, "voice") is { } v && String(v, "file_id") is { } fileId
                ? new TelegramVoice(fileId, v.TryGetProperty("duration", out var d) && d.ValueKind == JsonValueKind.Number ? d.GetInt32() : 0)
                : null;

            // Ni texto ni voz: una foto, un documento, una ubicación... (captura-por-telegram «Adjuntos no admitidos»).
            return new TelegramUpdate(new TelegramIncomingMessage(chatId, text, messageId, voice, text is null && voice is null), null);
        }

        return null;
    }

    /// <summary>Chat ids are numbers on the wire but only ever compared and echoed back as text.</summary>
    private static string? ChatIdOf(JsonElement? message)
    {
        if (Property(message ?? default, "chat") is not { } chat || !chat.TryGetProperty("id", out var id))
        {
            return null;
        }

        return id.ValueKind switch
        {
            JsonValueKind.Number => id.GetInt64().ToString(),
            JsonValueKind.String => id.GetString(),
            _ => null,
        };
    }

    private static JsonElement? Property(JsonElement element, string name)
        => element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Object
            ? value
            : null;

    private static string? String(JsonElement element, string name)
        => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
