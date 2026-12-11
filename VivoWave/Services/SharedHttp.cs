using System.Net;
using System.Net.Http;

namespace VivoWave.Services;

/// <summary>
/// Fornece um único SocketsHttpHandler preguiçoso com tempo curto de retenção de conexões
/// para reduzir alocações e buffers TLS/HTTP entre serviços.
/// </summary>
internal static class SharedHttp
{
    private static readonly Lazy<SocketsHttpHandler> LazyHandler = new(() => new SocketsHttpHandler
    {
        AutomaticDecompression = DecompressionMethods.All,
        PooledConnectionIdleTimeout = TimeSpan.FromSeconds(15),
        PooledConnectionLifetime = TimeSpan.FromMinutes(2),
        MaxConnectionsPerServer = 2
    });

    public static HttpClient CreateClient(TimeSpan timeout) =>
        new(LazyHandler.Value, disposeHandler: false) { Timeout = timeout };
}
