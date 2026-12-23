using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using SergioIzq.AspNetCore.Kernel.DependencyInjection;
using SergioIzq.Domain.Kernel.Interfaces;
using Synap.Domain;
using Synap.Infrastructure.BackgroundJobs;
using Synap.Infrastructure.Persistence;
using Synap.Infrastructure.Persistence.Command;
using Synap.Infrastructure.Persistence.Data.Memory;
using Synap.Infrastructure.Persistence.Data.Notes;
using Synap.Infrastructure.Persistence.Data.Reminders;
using Synap.Infrastructure.Persistence.Data.Habits;
using Synap.Infrastructure.Persistence.Data.Tags;
using Synap.Infrastructure.Persistence.Data.Users;
using Synap.Infrastructure.Services.Ai;
using Synap.Infrastructure.Services.Auth;
using Synap.Infrastructure.Services.Bookmarks;
using Synap.Infrastructure.Services.Calendar;
using Synap.Infrastructure.Services.Email;
using Synap.Application.Features.Briefing;
using Synap.Application.Features.Calendar;
using Synap.Application.Features.Kash;
using Synap.Application.Features.Reminders;
using Synap.Infrastructure.Services.Kash;
using Synap.Infrastructure.Services.Secrets;
using Synap.Infrastructure.Services.Telegram;
using Synap.Shared.Application.BackgroundJobs;
using Synap.Shared.Application.Interfaces;

namespace Synap.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("DefaultConnection");

        services.AddDbContext<SynapDbContext>(options =>
        {
            options.UseNpgsql(connectionString, npgsqlOptions =>
            {
                npgsqlOptions.EnableRetryOnFailure(3, TimeSpan.FromSeconds(5), null);
            });

            if (Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT") == "Development")
            {
                options.EnableSensitiveDataLogging();
                options.EnableDetailedErrors();
            }
            else
            {
                options.UseQueryTrackingBehavior(QueryTrackingBehavior.NoTracking);
            }
        });

        services.AddScoped<IUnitOfWork, UnitOfWork>();
        services.AddScoped<IDbConnectionFactory, NpgsqlConnectionFactory>();

        services.AddScoped<IUserReadRepository, UserReadRepository>();
        services.AddScoped<IUserWriteRepository, UserWriteRepository>();

        services.AddScoped<INoteReadRepository, NoteReadRepository>();
        services.AddScoped<INoteWriteRepository, NoteWriteRepository>();
        services.AddScoped<ITagWriteRepository, TagWriteRepository>();

        services.AddScoped<IMemoryEntryWriteRepository, MemoryEntryWriteRepository>();
        services.AddScoped<IMemoryEntryReadRepository, MemoryEntryReadRepository>();
        services.AddScoped<ICalendarConnectionWriteRepository, Persistence.Data.Calendar.CalendarConnectionWriteRepository>();
        services.AddScoped<ICalendarConnectionReadRepository, Persistence.Data.Calendar.CalendarConnectionReadRepository>();

        services.AddScoped<IReminderWriteRepository, ReminderWriteRepository>();
        services.AddScoped<IHabitWriteRepository, HabitWriteRepository>();
        services.AddScoped<IGoalRepository, Persistence.Data.Goals.GoalRepository>();
        services.AddScoped<IJournalRepository, Persistence.Data.Journal.JournalRepository>();
        services.AddScoped<IAiUsageRepository, Persistence.Data.Assistant.AiUsageRepository>();
        services.AddScoped<ITaskTemplateRepository, Persistence.Data.Tasks.TaskTemplateRepository>();
        services.AddScoped<IReminderReadRepository, ReminderReadRepository>();
        services.AddScoped<ITaskReminderRepository, TaskReminderRepository>();

        services.AddScoped<IAreaWriteRepository, Persistence.Data.Areas.AreaWriteRepository>();
        services.AddScoped<IAreaReadRepository, Persistence.Data.Areas.AreaReadRepository>();
        services.AddScoped<Synap.Domain.Capture.ITelegramCaptureRepository, Persistence.Data.Capture.TelegramCaptureRepository>();
        services.AddScoped<IWorkTaskWriteRepository, Persistence.Data.Tasks.WorkTaskWriteRepository>();
        services.AddScoped<IWorkTaskReadRepository, Persistence.Data.Tasks.WorkTaskReadRepository>();
        services.AddScoped<IBriefingReadRepository, Persistence.Data.Briefing.BriefingReadRepository>();
        services.AddScoped<IInboxReadRepository, Persistence.Data.Inbox.InboxReadRepository>();
        services.AddScoped<IReviewReadRepository, Persistence.Data.Inbox.ReviewReadRepository>();

        // Built eagerly: a missing or too-short JWT_SECRET_KEY stops the API at startup with a
        // clear message instead of failing every login with a 500.
        services.AddSingleton<IJwtTokenGenerator>(new JwtTokenGenerator(configuration));
        services.AddScoped<IApiTokenHasher, ApiTokenHasher>();
        services.AddMemoryCache();

        services.Configure<EmailSettings>(configuration.GetSection(EmailSettings.SectionName));
        services.Configure<TelegramSettings>(configuration.GetSection(TelegramSettings.SectionName));
        services.AddSingleton<ISmtpTransport, MailKitSmtpTransport>();
        services.AddSingleton<IEmailSender, BackgroundEmailSender>();
        services.AddSingleton<IRecoveryRequestLimiter, MemoryRecoveryRequestLimiter>();
        services.AddSingleton<IUserSessionCache, UserSessionCache>();

        // Built eagerly (not in a factory lambda) so a missing/invalid SECRETS_ENCRYPTION_KEY
        // stops the API at startup instead of on the first user saving a Groq key.
        services.AddSingleton<ISecretProtector>(AesGcmSecretProtector.FromBase64(configuration["Secrets:EncryptionKey"]));

        // In-process background queue (design.md Decision 8) - singleton so the hosted service
        // and every request-scoped IBackgroundJobQueue consumer share the same channel.
        services.AddSingleton<BackgroundJobQueue>();
        services.AddSingleton<IBackgroundJobQueue>(sp => sp.GetRequiredService<BackgroundJobQueue>());
        services.AddHostedService<QueuedJobHostedService>();

        // Reminder delivery (assistant-reminders design.md Decision 1): the service is scoped
        // (it uses the DbContext); the poller resolves one per tick in its own scope.
        services.AddScoped<ReminderDeliveryService>();
        services.AddScoped<Synap.Application.Features.Capture.TelegramCaptureService>();
        // Singleton: the delivery service is built per tick, and what it remembers - which
        // reminders it has already reported as undeliverable - has to outlive the tick.
        services.AddSingleton<WithheldReminderRecorder>();
        services.AddHostedService<ReminderPollerHostedService>();

        // The morning briefing (daily-briefing design.md Decision 2): same shape, its own job, so
        // a briefing that fails cannot cost anyone a reminder.
        services.AddScoped<BriefingDispatcher>();
        services.AddScoped<BriefingDeliveryService>();
        services.AddSingleton<WithheldBriefingRecorder>();
        services.AddHostedService<BriefingSweepHostedService>();

        // La revisión semanal y su aviso, que va en el mismo barrido (bandeja-y-revision-semanal D5).
        services.AddScoped<Synap.Application.Features.Inbox.ReviewReader>();
        services.AddScoped<Synap.Application.Features.Habits.HabitClock>();
        services.AddScoped<Synap.Application.Features.Inbox.WeeklyReviewReminderService>();

        // El calendario (calendar-integration design.md Decisión 1).
        services.AddSingleton<CalendarCredentialsProtector>();
        // La URL CalDAV la escribe el usuario: el handler rechaza la red interna.
        services.AddSingleton<CalDavNetworkGuard>();
        services.AddHttpClient<CalDavCalendarClient>(client => client.Timeout = TimeSpan.FromSeconds(15))
            .ConfigurePrimaryHttpMessageHandler(sp => sp.GetRequiredService<CalDavNetworkGuard>().CreateHandler());
        services.AddTransient<ICalDavSyncClient>(sp => sp.GetRequiredService<CalDavCalendarClient>());
        services.AddTransient<ICalDavWriteClient>(sp => sp.GetRequiredService<CalDavCalendarClient>());
        services.AddTransient<ICalDavDiscovery>(sp => sp.GetRequiredService<CalDavCalendarClient>());
        services.AddScoped<ICalendarReader, CalendarReader>();

        // La copia de los calendarios (calendar-store-and-view design.md Decisiones 3 y 4).
        services.AddScoped<ICalendarStore, Persistence.Data.Calendar.CalendarStore>();
        services.AddSingleton<ICalendarSyncLock, PostgresCalendarSyncLock>();
        services.AddScoped<ICalendarSynchronizer, CalendarSynchronizer>();
        services.AddScoped<ITimeBlockRepository, Persistence.Data.Calendar.TimeBlockRepository>();
        services.AddScoped<ITimeBlockCalendar, TimeBlockCalendar>();
        services.Configure<CalendarSyncSettings>(configuration.GetSection(CalendarSyncSettings.SectionName));
        services.AddSingleton<CalendarSyncSweep>();
        services.AddHostedService<CalendarSyncHostedService>();
        services.AddSingleton<IManualSyncRateLimit, InMemoryManualSyncRateLimit>();

        // Kash (conexion-y-avisos-kash design.md D2). Sin dirección, la integración no se ofrece; una
        // mal escrita detiene el arranque en lugar de fallar en cada lectura.
        services.Configure<KashOptions>(configuration.GetSection(KashOptions.SectionName));
        services.AddScoped<IKashConnectionRepository, Persistence.Data.Kash.KashConnectionRepository>();
        var kashBaseUrl = KashUrl(configuration, nameof(KashOptions.BaseUrl));
        KashUrl(configuration, nameof(KashOptions.WebUrl));
        services.AddHttpClient<IKashClient, KashClient>(client =>
        {
            client.BaseAddress = kashBaseUrl;
            client.Timeout = TimeSpan.FromSeconds(15);
            client.MaxResponseContentBufferSize = 1024 * 1024;
        }).ConfigurePrimaryHttpMessageHandler(KashClient.CreateHandler);

        services.AddHttpClient<ITelegramSender, TelegramSender>(client =>
        {
            client.BaseAddress = new Uri("https://api.telegram.org/");
            client.Timeout = TimeSpan.FromSeconds(15);
        });

        services.AddHttpClient<IBookmarkMetadataScraper, BookmarkMetadataScraper>(client =>
        {
            client.Timeout = TimeSpan.FromSeconds(10);
            client.DefaultRequestHeaders.UserAgent.ParseAdd("SynapBot/1.0 (+https://synap.sergioizq.com)");
        });

        services.AddHttpClient<IAiServiceClient, AiServiceClient>(client =>
        {
            var baseUrl = configuration["AiService:BaseUrl"]
                ?? throw new InvalidOperationException("Missing 'AiService:BaseUrl' configuration.");
            var internalApiKey = configuration["AiService:InternalApiKey"]
                ?? throw new InvalidOperationException("Missing 'AiService:InternalApiKey' configuration.");

            client.BaseAddress = new Uri(baseUrl);
            client.Timeout = TimeSpan.FromSeconds(25); // generous: a Groq round trip can take a few seconds.
            client.DefaultRequestHeaders.Add("X-Internal-Api-Key", internalApiKey);
        });

        // Clasificación y transcripción de capturas de Telegram (captura-por-telegram D1 y D5):
        // más margen que el resto porque un audio de 5 minutos tarda en transcribirse.
        services.AddHttpClient<ICaptureAiClient, CaptureAiClient>(client =>
        {
            var baseUrl = configuration["AiService:BaseUrl"]
                ?? throw new InvalidOperationException("Missing 'AiService:BaseUrl' configuration.");
            var internalApiKey = configuration["AiService:InternalApiKey"]
                ?? throw new InvalidOperationException("Missing 'AiService:InternalApiKey' configuration.");

            client.BaseAddress = new Uri(baseUrl);
            client.Timeout = TimeSpan.FromSeconds(60);
            client.DefaultRequestHeaders.Add("X-Internal-Api-Key", internalApiKey);
        });

        // Web-layer kernel services that are provider-agnostic (unlike
        // SergioIzq.Infrastructure.Kernel's cache/email/Hangfire helpers, which are MySQL-only
        // and not used here - see design.md Decision 7).
        services.AddKernelPasswordHasher();
        services.AddKernelUserContext();

        return services;
    }

    private static Uri? KashUrl(IConfiguration configuration, string key)
    {
        var value = configuration[$"{KashOptions.SectionName}:{key}"];
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        return Uri.TryCreate(value.Trim().TrimEnd('/') + "/", UriKind.Absolute, out var url)
            && (url.Scheme == Uri.UriSchemeHttps || url.Scheme == Uri.UriSchemeHttp)
            ? url
            : throw new InvalidOperationException($"'{KashOptions.SectionName}:{key}' no es una dirección http(s) válida.");
    }
}
