using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Synap.Application.Features.Kash;

namespace Synap.Infrastructure.Services.Kash;

/// <summary>
/// La API de Kash (conexion-y-avisos-kash design.md D2). No lanza por un fallo de Kash: lo devuelve
/// con una causa que no lleva nada de la respuesta, porque la respuesta son las finanzas del usuario.
/// </summary>
public sealed class KashClient : IKashClient
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
    };

    private readonly HttpClient _http;

    public KashClient(HttpClient http) => _http = http;

    /// <summary>Sin redirecciones: el token no puede acabar en otro sitio.</summary>
    public static HttpMessageHandler CreateHandler() => new SocketsHttpHandler { AllowAutoRedirect = false };

    public Task<KashReadResult> ReadNoticesAsync(string token, DateOnly today, CancellationToken cancellationToken = default)
        => GetAsync<KashNotificaciones>(token, $"api/notificaciones?hoy={Day(today)}", cancellationToken);

    public Task<KashReadResult> ReadOverviewAsync(string token, DateOnly today, CancellationToken cancellationToken = default)
        => GetAsync<KashPanorama>(token, $"api/dashboard/completo?hoy={Day(today)}", cancellationToken);

    public Task<KashReadResult> ReadSpendingAsync(string token, DateOnly from, DateOnly to, CancellationToken cancellationToken = default)
        => GetAsync<IReadOnlyList<KashGastoCategoria>>(
            token, $"api/dashboard/gastos-categoria?desde={Day(from)}&hasta={Day(to)}", cancellationToken);

    public Task<KashReadResult> ReadGoalsAsync(string token, CancellationToken cancellationToken = default)
        => GetAsync<IReadOnlyList<KashAhorro>>(token, "api/objetivos", cancellationToken);

    private static string Day(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private async Task<KashReadResult> GetAsync<T>(string token, string path, CancellationToken cancellationToken)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, path);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

            using var response = await _http.SendAsync(request, cancellationToken);
            if (response.StatusCode == HttpStatusCode.Unauthorized)
            {
                return new KashReadResult.TokenRejected();
            }

            // Una redirección tampoco es un 2xx: cuenta como no disponible.
            if (!response.IsSuccessStatusCode)
            {
                return new KashReadResult.Unavailable($"HTTP {(int)response.StatusCode}");
            }

            var body = await response.Content.ReadFromJsonAsync<Envelope<T>>(Json, cancellationToken);
            return body is null || body.Value is null
                ? new KashReadResult.Unavailable("respuesta no reconocida")
                : new KashReadResult.Ok<T>(body.Value);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new KashReadResult.Unavailable("tiempo agotado");
        }
        catch (HttpRequestException exception)
        {
            return new KashReadResult.Unavailable($"red: {exception.HttpRequestError}");
        }
        catch (Exception exception) when (exception is JsonException or NotSupportedException)
        {
            // Sin el mensaje: el de JsonException puede citar la respuesta.
            return new KashReadResult.Unavailable("respuesta no reconocida");
        }
    }

    /// <summary>El sobre con el que responden las API del kernel.</summary>
    private sealed record Envelope<T>(T? Value);
}
