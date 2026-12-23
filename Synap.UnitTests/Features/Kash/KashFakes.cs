using Microsoft.Extensions.Options;
using Synap.Application.Features.Kash;
using Synap.Domain;
using Synap.UnitTests.Features.Settings;

namespace Synap.UnitTests.Features.Kash;

internal sealed class FakeKashConnections : IKashConnectionRepository
{
    private readonly Dictionary<Guid, KashConnection> _all = [];
    private readonly Dictionary<Guid, DateTime?> _marks = [];

    /// <summary>Lo que se ha guardado en la marca de reconexión de un usuario.</summary>
    public bool Marked(Guid userId) => _marks.GetValueOrDefault(userId) is not null;

    public Task<KashConnection?> FindAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var connection = _all.GetValueOrDefault(userId);
        if (connection is not null)
        {
            // Lo mismo que haría la fila: la marca se escribe aparte de la entidad.
            typeof(KashConnection).GetProperty(nameof(KashConnection.NeedsReconnectSince))!
                .SetValue(connection, _marks.GetValueOrDefault(userId));
        }

        return Task.FromResult(connection);
    }

    public Task SetNeedsReconnectAsync(
        Guid userId, string tokenEncrypted, DateTime? sinceUtc, CancellationToken cancellationToken = default)
    {
        if (_all.GetValueOrDefault(userId)?.TokenEncrypted == tokenEncrypted)
        {
            _marks[userId] = sinceUtc;
        }

        return Task.CompletedTask;
    }

    public Task<KashConnection?> GetByIdAsync(Guid id, CancellationToken cancellationToken) => FindAsync(id, cancellationToken);

    public void Add(KashConnection entity) => _all[entity.Id.Value] = entity;

    public Task CreateAsync(KashConnection entity, CancellationToken cancellationToken)
    {
        Add(entity);
        return Task.CompletedTask;
    }

    public void Update(KashConnection entity) => _marks[entity.Id.Value] = entity.NeedsReconnectSince;

    public void Delete(KashConnection entity) => _all.Remove(entity.Id.Value);
}

internal sealed class FakeKashClient : IKashClient
{
    public static readonly KashNotificaciones NothingToSay = new([], [], [], [], []);

    public List<(string Token, DateOnly Today)> Calls { get; } = [];

    public KashReadResult Result { get; set; } = new KashReadResult.Ok<KashNotificaciones>(NothingToSay);

    public bool HangsForever { get; set; }

    public async Task<KashReadResult> ReadNoticesAsync(string token, DateOnly today, CancellationToken cancellationToken = default)
    {
        Calls.Add((token, today));
        if (HangsForever)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
        }

        return Result;
    }

    /// <summary>Las lecturas del asistente: «completo» o «desde..hasta».</summary>
    public List<string> FinanceCalls { get; } = [];

    public KashReadResult Overview { get; set; } = new KashReadResult.Unavailable("sin preparar");

    public Func<DateOnly, DateOnly, KashReadResult> Spending { get; set; } = (_, _) => new KashReadResult.Unavailable("sin preparar");

    public Task<KashReadResult> ReadOverviewAsync(string token, DateOnly today, CancellationToken cancellationToken = default)
    {
        FinanceCalls.Add($"completo {today:yyyy-MM-dd}");
        return Task.FromResult(Overview);
    }

    public Task<KashReadResult> ReadSpendingAsync(string token, DateOnly from, DateOnly to, CancellationToken cancellationToken = default)
    {
        FinanceCalls.Add($"{from:yyyy-MM-dd}..{to:yyyy-MM-dd}");
        return Task.FromResult(Spending(from, to));
    }

    public int GoalCalls { get; private set; }

    public KashReadResult Goals { get; set; } = new KashReadResult.Unavailable("sin preparar");

    public Task<KashReadResult> ReadGoalsAsync(string token, CancellationToken cancellationToken = default)
    {
        GoalCalls++;
        return Task.FromResult(Goals);
    }
}

/// <summary>Un Kash de pruebas entero: conexiones, cliente y lector.</summary>
internal sealed class KashWorld
{
    public const string Token = "kash_token_de_prueba_a1B2";

    public FakeKashConnections Connections { get; } = new();
    public FakeKashClient Client { get; } = new();
    public FakeSecretProtector Protector { get; } = new();
    public RecordingLogger<KashNoticesReader> Logger { get; } = new();
    public IOptions<KashOptions> Options { get; set; } =
        Microsoft.Extensions.Options.Options.Create(new KashOptions { BaseUrl = "https://kash.test", WebUrl = "https://web.kash.test" });

    public RecordingLogger<KashFinancesReader> FinancesLogger { get; } = new();

    public RecordingLogger<KashWeekReader> WeekLogger { get; } = new();

    public KashWeekReader Week() => new(Connections, Client, Protector, Options, WeekLogger);

    public KashGoalsReader Goals() => new(Connections, Client, Protector, Options, new RecordingLogger<KashGoalsReader>());

    public void Saves(params KashAhorro[] goals) => Client.Goals = new KashReadResult.Ok<IReadOnlyList<KashAhorro>>(goals);

    public KashNoticesReader Reader() => new(Connections, Client, Protector, Options, Logger);

    public KashFinancesReader Finances() => new(Connections, Client, Protector, Options, FinancesLogger);

    public void Connect(Guid userId, bool inBriefing = false, string token = Token, bool inAssistant = false)
    {
        var connection = KashConnection.Create(userId, Protector.Protect(token), token[^4..], DateTime.UtcNow);
        connection.IncludeInBriefing(inBriefing);
        connection.AllowInAssistant(inAssistant);
        Connections.Add(connection);
    }

    /// <summary>Panorama y gastos sin nada que contar, para probar solo los avisos.</summary>
    public void WeekIsQuiet()
    {
        Client.Overview = new KashReadResult.Ok<KashPanorama>(
            new KashPanorama(new KashResumen(0, 0, 0), [], new KashRitmo(0, 0, []), [], [], [], []));
        Client.Spending = (_, _) => new KashReadResult.Ok<IReadOnlyList<KashGastoCategoria>>([]);
    }

    public void Says(
        KashCargo[]? charges = null, KashSaldo[]? accounts = null, KashPresupuesto[]? budgets = null,
        KashGastado[]? spent = null, KashSubida[]? increases = null)
        => Client.Result = new KashReadResult.Ok<KashNotificaciones>(
            new KashNotificaciones(budgets ?? [], spent ?? [], charges ?? [], accounts ?? [], increases ?? []));
}
