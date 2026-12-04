using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using HyperFetch.Infrastructure;

namespace HyperFetch.Infrastructure.Tests;

public sealed class OllamaLocalAiServiceTests
{
    [Fact]
    public async Task CompleteAsync_ReturnsOllamaMessage()
    {
        using var handler = new StubHttpMessageHandler(
            HttpStatusCode.OK,
            """{"message":{"role":"assistant","content":"Réponse locale"}}""");
        using var client = new HttpClient(handler);
        var service = new OllamaLocalAiService(client);

        var response = await service.CompleteAsync("Bonjour");

        Assert.Equal("Réponse locale", response);
    }

    [Fact]
    public async Task IsAvailableAsync_ReturnsFalseOnConnectionFailure()
    {
        using var handler = new StubHttpMessageHandler(HttpStatusCode.InternalServerError, "{}");
        using var client = new HttpClient(handler);
        var service = new OllamaLocalAiService(client);

        Assert.False(await service.IsAvailableAsync());
    }

    private sealed class StubHttpMessageHandler(
        HttpStatusCode statusCode,
        string body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            return Task.FromResult(new HttpResponseMessage(statusCode)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
                RequestMessage = request
            });
        }
    }
}
