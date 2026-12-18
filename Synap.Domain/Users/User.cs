using SergioIzq.Domain.Kernel.Abstractions;
using Synap.Shared.Domain.ValueObjects;
using Synap.Shared.Domain.ValueObjects.Ids;
using System.ComponentModel.DataAnnotations.Schema;

namespace Synap.Domain;

[Table("users")]
public sealed class User : AbsEntity<UserId>
{
    // Private constructor for EF Core materialization.
    private User() : base(UserId.Create(Guid.NewGuid()).Value)
    {
    }

    private User(UserId id, Email email, PasswordHash passwordHash) : base(id)
    {
        Email = email;
        PasswordHash = passwordHash;
        SecurityStamp = NewSecurityStamp();
    }

    public Email Email { get; private set; }
    public PasswordHash PasswordHash { get; private set; }
    // Creation timestamp is the inherited AbsEntity<TId>.FechaCreacion - no need to duplicate it.
    public string? ApiTokenHash { get; private set; }
    public DateTime? ApiTokenCreatedAt { get; private set; }

    // The user's own Groq API key (byok-groq-and-settings) - only ever stored encrypted; the
    // last four characters are kept apart so the UI can show a masked form without decrypting.
    public string? GroqApiKeyEncrypted { get; private set; }
    public string? GroqApiKeyLast4 { get; private set; }
    public DateTime? GroqApiKeyUpdatedAt { get; private set; }
    // Null means "use the server's default model".
    public string? GroqModel { get; private set; }

    public bool HasGroqApiKey => GroqApiKeyEncrypted is not null;

    // Password recovery (password-recovery design.md Decision 1): only the SHA-256 of the
    // emailed token is stored, so a leaked database can't be used to take over accounts.
    public string? PasswordResetTokenHash { get; private set; }
    public DateTime? PasswordResetExpiresAt { get; private set; }

    /// <summary>
    /// Travels in every session JWT; changing it ends all sessions issued before (specs/identity
    /// "Password changes end other sessions"). Not used by the personal access token.
    /// </summary>
    public string SecurityStamp { get; private set; } = string.Empty;

    // Reminder delivery over Telegram (assistant-reminders). The chat id is what the bot sends to;
    // the link token is the single-use code the user forwards to the bot to prove the chat is
    // theirs (design.md Decision 5). Unlike the password-reset token this one is stored as-is: it
    // only ever links a chat, never authenticates, and is shown on screen anyway.
    public string? TelegramChatId { get; private set; }
    public string? TelegramLinkToken { get; private set; }
    public DateTime? TelegramLinkTokenExpiresAt { get; private set; }

    /// <summary>
    /// The user's IANA timezone as last sent by the frontend (design.md Context). Stored because a
    /// snooze is pressed from Telegram, where no frontend can send it; null resolves in UTC.
    /// </summary>
    public string? Timezone { get; private set; }

    public bool HasTelegram => TelegramChatId is not null;

    // The morning briefing (daily-briefing design.md Decision 3). Off until asked for, so a null
    // hour is the same as off; the date is the last local day a briefing was *resolved* for this
    // user - sent, or found to have nothing to report - which is what stops a second one that day.
    public bool BriefingEnabled { get; private set; }
    public int? BriefingHour { get; private set; }
    public DateOnly? BriefingLastResolvedOn { get; private set; }

    // El aviso de la revisión semanal (bandeja-y-revision-semanal D5). Como el briefing, apagado
    // hasta que se pide; la semana resuelta es el lunes de la última semana local en que el aviso
    // se envió o se omitió porque la revisión ya estaba hecha.
    public bool WeeklyReviewReminderEnabled { get; private set; }
    public DayOfWeek? WeeklyReviewReminderDay { get; private set; }
    public int? WeeklyReviewReminderHour { get; private set; }
    public DateOnly? WeeklyReviewReminderLastResolvedWeek { get; private set; }

    /// <summary>Cuándo completó el usuario su última revisión semanal (UTC); null si nunca.</summary>
    public DateTime? WeeklyReviewLastCompletedAt { get; private set; }

    public static User Create(Email email, PasswordHash passwordHash)
        => new(UserId.Create(Guid.NewGuid()).Value, email, passwordHash);

    /// <summary>
    /// Sets (or replaces) the user's personal access token hash - see specs/identity for the
    /// non-interactive-auth use case (the iOS Shortcut quick-capture call). Overwriting the
    /// previous hash is the only revocation mechanism: the old plaintext token stops matching.
    /// </summary>
    public void SetApiToken(string hash)
    {
        ApiTokenHash = hash;
        ApiTokenCreatedAt = DateTime.UtcNow;
    }

    public void ChangePassword(PasswordHash newPasswordHash)
    {
        PasswordHash = newPasswordHash;
        RotateSecurityStamp();
    }

    /// <summary>Replaces any previous pending reset - only the most recent emailed link works.</summary>
    public void StartPasswordReset(string tokenHash, DateTime expiresAtUtc)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tokenHash);

        PasswordResetTokenHash = tokenHash;
        PasswordResetExpiresAt = expiresAtUtc;
    }

    public bool HasValidPasswordReset(DateTime nowUtc)
        => PasswordResetTokenHash is not null && PasswordResetExpiresAt is { } expiresAt && nowUtc <= expiresAt;

    /// <summary>
    /// Sets the new password through a reset link: single use (the token is cleared) and every
    /// existing session ends. The caller has already matched the token hash and checked expiry.
    /// </summary>
    public void CompletePasswordReset(PasswordHash newPasswordHash)
    {
        ClearPasswordReset();
        ChangePassword(newPasswordHash);
    }

    public void ClearPasswordReset()
    {
        PasswordResetTokenHash = null;
        PasswordResetExpiresAt = null;
    }

    public void RotateSecurityStamp() => SecurityStamp = NewSecurityStamp();

    private static string NewSecurityStamp() => Guid.NewGuid().ToString("N");

    /// <summary>
    /// Sets (or replaces) the user's own Groq API key. Takes the already-encrypted value: the
    /// domain never sees the plaintext key, only the caller that validated and encrypted it.
    /// </summary>
    public void SetGroqApiKey(string encryptedKey, string last4)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(encryptedKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(last4);

        GroqApiKeyEncrypted = encryptedKey;
        GroqApiKeyLast4 = last4;
        GroqApiKeyUpdatedAt = DateTime.UtcNow;
    }

    /// <summary>Removes the key and the model chosen for it - a new key may not offer that model.</summary>
    public void ClearGroqApiKey()
    {
        GroqApiKeyEncrypted = null;
        GroqApiKeyLast4 = null;
        GroqApiKeyUpdatedAt = null;
        GroqModel = null;
    }

    /// <summary>Null resets to the server's default model.</summary>
    public void SetGroqModel(string? model)
    {
        GroqModel = string.IsNullOrWhiteSpace(model) ? null : model.Trim();
    }

    /// <summary>
    /// Stores the timezone the frontend sent with the request, ignoring anything that isn't an id
    /// this machine knows: a bad value would otherwise silently shift every future reminder.
    /// Returns whether it was stored.
    /// </summary>
    public bool SetTimezone(string? timezone)
    {
        var trimmed = timezone?.Trim();
        if (string.IsNullOrEmpty(trimmed) || !TimeZoneInfo.TryFindSystemTimeZoneById(trimmed, out _))
        {
            return false;
        }

        Timezone = trimmed;
        return true;
    }

    /// <summary>
    /// Turns the morning briefing on at a local hour of the user's day, or off. An hour outside
    /// 0-23 is refused rather than clamped: it can only come from a caller that got it wrong, and
    /// a silently moved hour is a briefing that arrives when the user did not ask for it.
    /// Turning it off keeps the hour, so turning it back on does not lose the choice.
    /// </summary>
    public bool SetBriefing(bool enabled, int? hour)
    {
        if (!enabled)
        {
            BriefingEnabled = false;
            return true;
        }

        var chosen = hour ?? BriefingHour;
        if (chosen is not { } value || value < 0 || value > 23)
        {
            return false;
        }

        BriefingEnabled = true;
        BriefingHour = value;
        return true;
    }

    /// <summary>
    /// Records that this user's briefing is settled for that local day, whether a message went out
    /// or there was nothing to report (specs/briefing "Nothing to report means nothing is sent").
    /// A day that fails to deliver is deliberately not passed here: it stays unresolved so the
    /// next sweep tries again while the day lasts.
    /// </summary>
    public void MarkBriefingResolved(DateOnly localDay) => BriefingLastResolvedOn = localDay;

    /// <summary>
    /// Whether a briefing is owed at this instant: turned on, the chosen hour reached in the
    /// user's own day, and that day not settled yet. A day already past is never caught up
    /// ("The day is over") because the comparison is against today's local date, not a backlog.
    /// </summary>
    public bool IsBriefingDue(DateTime nowUtc)
    {
        if (!BriefingEnabled || BriefingHour is not { } hour)
        {
            return false;
        }

        var local = UserClock.ToLocal(nowUtc, Timezone);
        return local.Hour >= hour && BriefingLastResolvedOn != DateOnly.FromDateTime(local);
    }

    /// <summary>
    /// Activa el aviso semanal en un día y una hora local, o lo apaga. Como <see cref="SetBriefing"/>,
    /// rechaza una hora fuera de 0-23 y apagarlo conserva el día y la hora elegidos.
    /// </summary>
    public bool SetWeeklyReviewReminder(bool enabled, DayOfWeek? day, int? hour)
    {
        if (!enabled)
        {
            WeeklyReviewReminderEnabled = false;
            return true;
        }

        var chosenDay = day ?? WeeklyReviewReminderDay;
        var chosenHour = hour ?? WeeklyReviewReminderHour;
        if (chosenDay is not { } d || !Enum.IsDefined(d) || chosenHour is not { } h || h < 0 || h > 23)
        {
            return false;
        }

        WeeklyReviewReminderEnabled = true;
        WeeklyReviewReminderDay = d;
        WeeklyReviewReminderHour = h;
        return true;
    }

    /// <summary>Registra que la revisión semanal se completó en <paramref name="nowUtc"/>.</summary>
    public void CompleteWeeklyReview(DateTime nowUtc) => WeeklyReviewLastCompletedAt = nowUtc;

    /// <summary>
    /// Si toca resolver el aviso semanal: activado, hoy es el día elegido en la zona del usuario, ya
    /// llegó la hora y esta semana local aún no se resolvió. Un día pasado no se recupera.
    /// </summary>
    public bool IsWeeklyReviewReminderDue(DateTime nowUtc)
    {
        if (!WeeklyReviewReminderEnabled || WeeklyReviewReminderDay is not { } day || WeeklyReviewReminderHour is not { } hour)
        {
            return false;
        }

        var local = UserClock.ToLocal(nowUtc, Timezone);
        return local.DayOfWeek == day
            && local.Hour >= hour
            && WeeklyReviewReminderLastResolvedWeek != WeekStart(DateOnly.FromDateTime(local));
    }

    /// <summary>Si completó una revisión desde el lunes de su semana local actual.</summary>
    public bool WeeklyReviewDoneThisWeek(DateTime nowUtc)
        => WeeklyReviewLastCompletedAt is { } done
            && DateOnly.FromDateTime(UserClock.ToLocal(done, Timezone)) >= WeekStart(DateOnly.FromDateTime(UserClock.ToLocal(nowUtc, Timezone)));

    /// <summary>
    /// Da por resuelta la semana local de <paramref name="nowUtc"/>: enviado o no hacía falta. Un
    /// envío fallido no llega aquí, para reintentarlo en el siguiente barrido.
    /// </summary>
    public void MarkWeeklyReviewReminderResolved(DateTime nowUtc)
        => WeeklyReviewReminderLastResolvedWeek = WeekStart(DateOnly.FromDateTime(UserClock.ToLocal(nowUtc, Timezone)));

    /// <summary>El lunes de la semana (lunes a domingo) de <paramref name="date"/>.</summary>
    public static DateOnly WeekStart(DateOnly date) => date.AddDays(-(((int)date.DayOfWeek + 6) % 7));

    /// <summary>Replaces any previous code - only the most recently issued one works.</summary>
    public void StartTelegramLink(string token, DateTime expiresAtUtc)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(token);

        TelegramLinkToken = token;
        TelegramLinkTokenExpiresAt = expiresAtUtc;
    }

    public bool HasValidTelegramLink(DateTime nowUtc)
        => TelegramLinkToken is not null && TelegramLinkTokenExpiresAt is { } expiresAt && nowUtc <= expiresAt;

    /// <summary>
    /// Links the chat that sent the code. Single use: the code is cleared, so sending it again -
    /// from this chat or another - links nothing. The caller has already matched and checked expiry.
    /// </summary>
    public void CompleteTelegramLink(string chatId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(chatId);

        TelegramChatId = chatId;
        ClearTelegramLink();
    }

    public void ClearTelegramLink()
    {
        TelegramLinkToken = null;
        TelegramLinkTokenExpiresAt = null;
    }

    /// <summary>
    /// Disconnects Telegram: nothing is delivered any more and buttons on messages already sent
    /// stop matching this user (specs/reminders "Disconnecting a Telegram account"). Reminders are
    /// left alone - they stay pending for whenever a chat is linked again.
    /// </summary>
    public void DisconnectTelegram()
    {
        TelegramChatId = null;
        ClearTelegramLink();
    }

}
