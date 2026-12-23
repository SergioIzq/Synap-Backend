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

        var data = Assert.IsType<KashReadResult.Ok>(await Client(handler).ReadNoticesAsync(Token, Today)).Data;

        Assert.Equal(HttpMethod.Get, handler.LastRequest!.Method);
        Assert.Equal("https://kash.test/api/notificaciones?hoy=2026-12-23", handler.LastRequest.RequestUri!.ToString());
        Assert.Equal($"Bearer {Token}", handler.LastRequest.Headers.Authorization!.ToString());
        Assert.Equal(new KashCargo(new DateTime(2026, 12, 24, 9, 30, 0), 340m, "Seguro"), data.Cargos[0]);
        Assert.Null(data.Cargos[1].Concepto);
        Assert.Equal((100m, 120.5m), (data.Presupuestos[0].ImporteMensual, data.GastadoMes[0].Gastado));
        Assert.Equal(-40m, data.Saldos[0].Minimo);
        Assert.Equal(14.99m, data.Subidas[0].ImporteNuevo);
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
}
