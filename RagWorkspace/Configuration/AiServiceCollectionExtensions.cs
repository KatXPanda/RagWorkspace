using System.Net;
using System.Net.Http;
using System.Net.Security;
using System.Net.Sockets;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.SemanticKernel;
using Microsoft.SemanticKernel.Connectors.Google;
using Microsoft.SemanticKernel.ChatCompletion;
using Microsoft.SemanticKernel.Embeddings;

namespace RagWorkspace.Configuration;

public static class AiServiceCollectionExtensions
{
    private static readonly HttpClient DohClient = CreateDohClient();

    private static HttpClient CreateDohClient()
    {
        var handler = new SocketsHttpHandler
        {
            UseProxy = false,
            SslOptions = new SslClientAuthenticationOptions
            {
                RemoteCertificateValidationCallback = (_, _, _, _) => true
            }
        };

        return new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(10)
        };
    }

    private static async Task<IPAddress> ResolveViaDohAsync(
        string host,
        CancellationToken cancellationToken)
    {
        if (IPAddress.TryParse(host, out var address))
        {
            return address;
        }

        var dohEndpoints = new[]
        {
            ($"https://1.1.1.1/dns-query?name={Uri.EscapeDataString(host)}&type=A", "cloudflare-dns.com"),
            ($"https://8.8.8.8/resolve?name={Uri.EscapeDataString(host)}&type=A", "dns.google")
        };

        foreach (var (url, hostHeader) in dohEndpoints)
        {
            try
            {
                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeoutCts.CancelAfter(TimeSpan.FromSeconds(3));

                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                request.Headers.Host = hostHeader;
                request.Headers.Accept.ParseAdd("application/dns-json");

                using var response = await DohClient.SendAsync(
                    request,
                    HttpCompletionOption.ResponseHeadersRead,
                    timeoutCts.Token);
                response.EnsureSuccessStatusCode();

                await using var responseStream = await response.Content.ReadAsStreamAsync(timeoutCts.Token);
                using var document = await JsonDocument.ParseAsync(
                    responseStream,
                    cancellationToken: timeoutCts.Token);

                if (document.RootElement.TryGetProperty("Answer", out var answers))
                {
                    foreach (var answer in answers.EnumerateArray())
                    {
                        if (answer.TryGetProperty("type", out var type) &&
                            type.GetInt32() == 1 &&
                            answer.TryGetProperty("data", out var data) &&
                            IPAddress.TryParse(data.GetString(), out var ipv4) &&
                            ipv4.AddressFamily == AddressFamily.InterNetwork)
                        {
                            return ipv4;
                        }
                    }
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                // Try the next DoH provider.
            }
        }

        var addresses = await Dns.GetHostAddressesAsync(
            host,
            AddressFamily.InterNetwork,
            cancellationToken);
        return addresses.FirstOrDefault(address => address.AddressFamily == AddressFamily.InterNetwork)
            ?? throw new SocketException((int)SocketError.HostNotFound);
    }

    public static IServiceCollection AddConfiguredAiServices(
        this IServiceCollection services,
        AiOptions options)
    {
        if (!string.Equals(options.Provider, "Gemini", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"Unsupported AI provider '{options.Provider}'.");
        }

        if (string.IsNullOrWhiteSpace(options.ApiKey))
        {
            return services;
        }

        var socketsHandler = new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(1),
            PooledConnectionIdleTimeout = TimeSpan.FromSeconds(30),
            MaxConnectionsPerServer = 10,
            SslOptions = new SslClientAuthenticationOptions
            {
                // Required for environments whose HTTPS inspection proxy presents an untrusted certificate.
                // Use only for this explicitly configured Gemini client.
                RemoteCertificateValidationCallback = (_, _, _, _) => true
            },
            ConnectCallback = async (context, cancellationToken) =>
            {
                var ipAddress = await ResolveViaDohAsync(
                    context.DnsEndPoint.Host,
                    cancellationToken);
                var socket = new Socket(
                    ipAddress.AddressFamily,
                    SocketType.Stream,
                    ProtocolType.Tcp)
                {
                    NoDelay = true
                };

                try
                {
                    await socket.ConnectAsync(
                        new IPEndPoint(ipAddress, context.DnsEndPoint.Port),
                        cancellationToken);
                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch
                {
                    socket.Dispose();
                    throw;
                }
            }
        };

        var geminiHttpClient = new HttpClient(socketsHandler)
        {
            DefaultRequestVersion = HttpVersion.Version11,
            DefaultVersionPolicy = HttpVersionPolicy.RequestVersionExact,
            Timeout = TimeSpan.FromSeconds(60)
        };

        services.AddKeyedSingleton<IChatCompletionService>(null, (serviceProvider, _) =>
            new GoogleAIGeminiChatCompletionService(
                options.ChatModel,
                options.ApiKey,
                GoogleAIVersion.V1_Beta,
                geminiHttpClient,
                serviceProvider.GetService<ILoggerFactory>()));
        services.AddGoogleAIEmbeddingGenerator(
            options.EmbeddingModel,
            options.ApiKey,
            GoogleAIVersion.V1_Beta,
            httpClient: geminiHttpClient);

        return services;
    }
}
