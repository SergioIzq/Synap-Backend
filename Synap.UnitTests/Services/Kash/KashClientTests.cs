using Microsoft.EntityFrameworkCore;
using Npgsql;
using Synap.Application.Features.Kash;
using Synap.Domain;
using Synap.Infrastructure.Persistence.Command;
using Synap.Infrastructure.Persistence.Data.Kash;
using Synap.Infrastructure.Services.Kash;
using Synap.UnitTests.Services.Ai;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Synap.UnitTests.Services.Kash;

/// <summary>conexion-y-avisos-kash 1.2 y 1.3: el cliente HTTP y la tabla, sin red externa ni base de datos.</summary>
public class KashClientTests
{
    private const string Token = "kash_token_de_prueba_a1B2";
    private static readonly DateOnly Today = new(2026, 12, 23);

    /// <summary>
    /// Ejemplo anonimizado con la forma de GET /api/notificaciones de Kash (NotificacionesDatosDto,
    /// dentro del sobre del kernel). Kash omite los campos nulos: el segundo cargo no trae concepto.
    /// </summary>
    private const string Example = """
        {"value":{
          "presupuestos":[{"id":"5d1c0f0e-0000-0000-0000-000000000001","categoriaId":"5d1c0f0e-0000-0000-0000-0000000000c1","categoriaNombre":"Ocio","importeMensual":100.00}],
          "gastadoMes":[{"categoriaId":"5d1c0f0e-0000-0000-0000-0000000000c1","categoriaNombre":"Ocio","gastado":120.50}],
          "cargos":[{"fecha":"2026-12-24T09:30:00","tipo":"gasto","concepto":"Seguro","importe":340.00,"inversion":false},
                    {"fecha":"2026-12-24T00:00:00","tipo":"gasto","importe":5,"inversion":false}],
          "saldos":[{"cuentaId":"5d1c0f0e-0000-0000-0000-0000000000a1","nombre":"Nómina","saldoActual":300.00,"minimo":-40.00,"primerNegativo":"2026-12-24T00:00:00"}],
          "subidas":[{"clave":"x:14.99","conceptoNombre":"Streaming","importeAnterior":12.99,"importeNuevo":14.99,"variacion":0.154}]
        },"isSuccess":true,"isFailure":false}
        """;

    private static KashClient Client(HttpMessageHandler handler, string baseUrl = "https://kash.test/")
        => new(new HttpClient(handler) { BaseAddress = new Uri(baseUrl) });

    private static async Task<string> CauseAsync(HttpMessageHandler handler)
        => Assert.IsType<KashReadResult.Unavailable>(await Client(handler).ReadNoticesAsync(Token, Today)).Cause;

    [Fact]
    public async Task It_reads_the_example_with_the_token_and_the_local_day()
    {
        var handler = FakeHttpMessageHandler.ReturningJson(HttpStatusCode.OK, Example);

        var data = Assert.IsType<KashReadResult.Ok<KashNotificaciones>>(await Client(handler).ReadNoticesAsync(Token, Today)).Data;

        Assert.Equal(HttpMethod.Get, handler.LastRequest!.Method);
        Assert.Equal("https://kash.test/api/notificaciones?hoy=2026-12-23", handler.LastRequest.RequestUri!.ToString());
        Assert.Equal($"Bearer {Token}", handler.LastRequest.Headers.Authorization!.ToString());
        Assert.Equal(new KashCargo(new DateTime(2026, 12, 24, 9, 30, 0), 340m, "Seguro"), data.Cargos[0]);
        Assert.Null(data.Cargos[1].Concepto);
        Assert.Equal((100m, 120.5m), (data.Presupuestos[0].ImporteMensual, data.GastadoMes[0].Gastado));
        Assert.Equal(-40m, data.Saldos[0].Minimo);
        Assert.Equal(14.99m, data.Subidas[0].ImporteNuevo);
    }

    /// <summary>
    /// finanzas-en-asistente 2.2: ejemplo anonimizado con la forma de GET /api/dashboard/completo
    /// (DashboardCompletoDto), con campos que Synap no usa y sin los nulos, que Kash omite.
    /// </summary>
    private const string OverviewExample = """
        {"value":{
          "resumen":{"balanceTotal":3000.00,"ingresosMesActual":1800.00,"gastosMesActual":600.00,"balanceMesActual":1200.00,"totalCuentas":1,"ultimosMovimientos":[{"concepto":"No se usa","importe":1.00}],"alertas":[]},
          "programados":[{"fecha":"2026-12-24T09:30:00","tipo":"gasto","concepto":"Seguro","importe":340.00,"inversion":false}],
          "ritmo":{"totalMes":560.00,"mediaMismoPeriodo":500.00,"variacion":0.12,"subidas":[{"categoriaNombre":"Ocio","actual":120.50,"media":60.00,"variacion":1.0083}]},
          "presupuestos":[{"id":"5d1c0f0e-0000-0000-0000-000000000001","categoriaId":"5d1c0f0e-0000-0000-0000-0000000000c1","categoriaNombre":"Ocio","importeMensual":100.00}],
          "gastadoMes":[{"categoriaId":"5d1c0f0e-0000-0000-0000-0000000000c1","categoriaNombre":"Ocio","gastado":120.50}],
          "objetivos":[{"id":"5d1c0f0e-0000-0000-0000-0000000000b1","nombre":"Viaje","importeObjetivo":2000.00,"importeAhorrado":750.00,"fechaCreacion":"2026-01-01T00:00:00"}],
          "gastosCategoria":[],
          "prevision":[{"cuentaId":"5d1c0f0e-0000-0000-0000-0000000000a1","nombre":"Nómina","saldoActual":3000.00,"saldoPrevisto":2500.00,"saldoMinimo":-40.00,"fechaMinimo":"2027-01-02T00:00:00","fechaNegativo":"2027-01-02T00:00:00","entradas":0,"salidas":340.00,"gastoVariable":160.00}]
        },"isSuccess":true,"isFailure":false}
        """;

    [Fact]
    public async Task It_reads_the_overview_and_the_spending_of_a_period()
    {
        var handler = FakeHttpMessageHandler.ReturningJson(HttpStatusCode.OK, OverviewExample);
        var overview = Assert.IsType<KashReadResult.Ok<KashPanorama>>(await Client(handler).ReadOverviewAsync(Token, Today)).Data;

        Assert.Equal("https://kash.test/api/dashboard/completo?hoy=2026-12-23", handler.LastRequest!.RequestUri!.ToString());
        Assert.Equal(new KashResumen(3000m, 1800m, 600m), overview.Resumen);
        Assert.Equal(new KashSubidaCategoria(120.5m, 60m, "Ocio"), Assert.Single(overview.Ritmo.Subidas));
        Assert.Equal(new KashObjetivo(2000m, 750m, "Viaje"), Assert.Single(overview.Objetivos));
        Assert.Equal(new DateTime(2027, 1, 2), Assert.Single(overview.Prevision).FechaNegativo);

        handler = FakeHttpMessageHandler.ReturningJson(
            HttpStatusCode.OK, """{"value":[{"categoriaNombre":"Ocio","etiquetas":"ana,viaje","total":12.5,"n":2}],"isSuccess":true}""");
        var rows = Assert.IsType<KashReadResult.Ok<IReadOnlyList<KashGastoCategoria>>>(
            await Client(handler).ReadSpendingAsync(Token, new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 30))).Data;

        Assert.Equal(
            "https://kash.test/api/dashboard/gastos-categoria?desde=2026-11-01&hasta=2026-11-30", handler.LastRequest!.RequestUri!.ToString());
        Assert.Equal(new KashGastoCategoria(12.5m, "Ocio", "ana,viaje"), Assert.Single(rows));
    }

    /// <summary>Un importe que falta no puede acabar siendo un cero en una respuesta.</summary>
    [Fact]
    public async Task Finances_with_a_missing_amount_or_a_failure_are_an_outage()
    {
        var broken = OverviewExample.Replace("\"saldoMinimo\":-40.00,", string.Empty);
        Assert.IsType<KashReadResult.Unavailable>(
            await Client(FakeHttpMessageHandler.ReturningJson(HttpStatusCode.OK, broken)).ReadOverviewAsync(Token, Today));
        Assert.IsType<KashReadResult.Unavailable>(await Client(
            FakeHttpMessageHandler.ReturningJson(HttpStatusCode.OK, """{"value":[{"categoriaNombre":"Ocio"}]}""")).ReadSpendingAsync(Token, Today, Today));
        Assert.IsType<KashReadResult.Unavailable>(await Client(
            FakeHttpMessageHandler.ReturningJson(HttpStatusCode.BadRequest, "{}")).ReadSpendingAsync(Token, Today, Today));
    }

    [Fact]
    public async Task Only_a_401_means_the_token_was_rejected()
    {
        Assert.IsType<KashReadResult.TokenRejected>(
            await Client(FakeHttpMessageHandler.ReturningJson(HttpStatusCode.Unauthorized, "{}")).ReadNoticesAsync(Token, Today));

        Assert.Equal("HTTP 500", await CauseAsync(FakeHttpMessageHandler.ReturningJson(HttpStatusCode.InternalServerError, Example)));
        Assert.Equal("HTTP 403", await CauseAsync(FakeHttpMessageHandler.ReturningJson(HttpStatusCode.Forbidden, "{}")));
    }

    [Fact]
    public async Task A_timeout_or_a_network_failure_is_an_outage()
    {
        Assert.Equal("tiempo agotado", await CauseAsync(FakeHttpMessageHandler.Throwing(new TaskCanceledException())));
        Assert.StartsWith("red:", await CauseAsync(FakeHttpMessageHandler.Throwing(new HttpRequestException("caído"))));
    }

    /// <summary>La causa va al registro: no puede citar la respuesta.</summary>
    [Theory]
    [InlineData("null")]
    [InlineData("<html>Seguro 340</html>")]
    [InlineData("{\"value\":null}")]
    [InlineData("{\"value\":{\"cargos\":[]}}")]
    [InlineData("{\"value\":{\"presupuestos\":[],\"gastadoMes\":[],\"cargos\":[{\"fecha\":\"Seguro 340\",\"importe\":340}],\"saldos\":[],\"subidas\":[]}}")]
    [InlineData("{\"value\":{\"presupuestos\":[],\"gastadoMes\":[],\"cargos\":[{\"fecha\":\"2026-12-24T00:00:00\"}],\"saldos\":[],\"subidas\":[]}}")]
    public async Task A_shape_it_does_not_know_is_an_outage_and_never_zeros(string body)
        => Assert.Equal("respuesta no reconocida", await CauseAsync(FakeHttpMessageHandler.ReturningJson(HttpStatusCode.OK, body)));

    [Fact]
    public async Task Cancelling_is_not_an_outage()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Client(FakeHttpMessageHandler.Throwing(new TaskCanceledException())).ReadNoticesAsync(Token, Today, cts.Token));
    }

    /// <summary>Con el handler real y un servidor local que redirige: la segunda petición no llega a hacerse.</summary>
    [Fact]
    public async Task A_redirect_is_not_followed()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var server = Task.Run(async () =>
        {
            using var connection = await listener.AcceptTcpClientAsync();
            var stream = connection.GetStream();
            _ = await stream.ReadAsync(new byte[4096]);
            await stream.WriteAsync(Encoding.ASCII.GetBytes(
                $"HTTP/1.1 302 Found\r\nLocation: http://127.0.0.1:{port}/otro\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"));
        });

        var result = await Client(KashClient.CreateHandler(), $"http://127.0.0.1:{port}/").ReadNoticesAsync(Token, Today);
        await server;

        Assert.Equal("HTTP 302", Assert.IsType<KashReadResult.Unavailable>(result).Cause);
        Assert.False(listener.Pending());
    }

    // ---- La tabla ----

    private static SynapDbContext Context()
        => new(new DbContextOptionsBuilder<SynapDbContext>().UseNpgsql("Host=127.0.0.1;Port=1;Database=x;Timeout=1").Options);

    [Fact]
    public void There_is_one_connection_per_user_and_it_goes_with_the_user()
    {
        using var context = Context();
        var entity = context.Model.FindEntityType(typeof(KashConnection))!;

        Assert.Equal("user_id", Assert.Single(entity.FindPrimaryKey()!.Properties).GetColumnName());
        var owner = Assert.Single(entity.GetForeignKeys());
        Assert.Equal((typeof(User), DeleteBehavior.Cascade), (owner.PrincipalEntityType.ClrType, owner.DeleteBehavior));
    }

    /// <summary>Sin base de datos, una consulta que EF sabe traducir llega hasta el intento de conexión.</summary>
    [Fact]
    public async Task The_queries_are_translated_to_sql()
    {
        await using var context = Context();
        var repository = new KashConnectionRepository(context);

        foreach (var query in new Func<Task>[]
        {
            () => repository.FindAsync(Guid.NewGuid()),
            () => repository.SetNeedsReconnectAsync(Guid.NewGuid(), "x", DateTime.UtcNow),
            () => repository.SetNeedsReconnectAsync(Guid.NewGuid(), "x", null),
        })
        {
            var failure = await Assert.ThrowsAnyAsync<Exception>(query);
            Assert.True(failure is NpgsqlException || failure.InnerException is NpgsqlException, failure.ToString());
        }
    }

    [Fact]
    public async Task Goals_are_read_from_their_own_address()
    {
        var id = Guid.NewGuid();
        var handler = FakeHttpMessageHandler.ReturningJson(HttpStatusCode.OK,
            $$"""{"value":[{"id":"{{id}}","nombre":"Japón","importeObjetivo":3000.00,"importeAhorrado":750.5,"fechaLimite":"2027-04-01T00:00:00","fechaCreacion":"2026-12-01T10:00:00","cuentaId":null}]}""");

        var goals = Assert.IsType<KashReadResult.Ok<IReadOnlyList<KashAhorro>>>(await Client(handler).ReadGoalsAsync(Token)).Data;

        Assert.Equal(new KashAhorro(id, 3000m, 750.5m, "Japón", new DateTime(2027, 4, 1)), Assert.Single(goals));
        Assert.EndsWith("/api/objetivos", handler.LastRequest!.RequestUri!.AbsolutePath);

        // Sin id no se puede saber cuál es: mejor no disponible que uno a ceros.
        Assert.IsType<KashReadResult.Unavailable>(await Client(
            FakeHttpMessageHandler.ReturningJson(HttpStatusCode.OK, """{"value":[{"nombre":"Japón","importeObjetivo":1,"importeAhorrado":1}]}""")).ReadGoalsAsync(Token));
    }
}
