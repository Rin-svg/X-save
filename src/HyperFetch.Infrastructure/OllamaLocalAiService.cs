using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json.Serialization;
using HyperFetch.Core.AI;

namespace HyperFetch.Infrastructure;

public sealed class OllamaLocalAiService : ILocalAiService
{
    private readonly HttpClient _httpClient;
    private readonly Uri _baseUri;
    private readonly string _model;

    public OllamaLocalAiService(
        HttpClient httpClient,
        Uri? baseUri = null,
        string model = "llama3.2:1b")
    {
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        _baseUri = baseUri ?? new Uri("http://127.0.0.1:11434");
        _model = string.IsNullOrWhiteSpace(model) ? "llama3.2:1b" : model;
        if (_baseUri.Scheme != Uri.UriSchemeHttp && _baseUri.Scheme != Uri.UriSchemeHttps)
        {
            throw new ArgumentException("L’adresse Ollama doit utiliser HTTP ou HTTPS.", nameof(baseUri));
        }
    }

    public async Task<bool> IsAvailableAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            using var response = await _httpClient.GetAsync(
                new Uri(_baseUri, "/api/tags"),
                cancellationToken).ConfigureAwait(false);
            return response.IsSuccessStatusCode;
        }
        catch (HttpRequestException)
        {
            return false;
        }
        catch (TaskCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (TaskCanceledException)
        {
            return false;
        }
    }

    public async Task<string> CompleteAsync(
        string prompt,
        string? systemPrompt = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(prompt);

        var messages = new List<OllamaChatMessage>();
        if (!string.IsNullOrWhiteSpace(systemPrompt))
        {
            messages.Add(new OllamaChatMessage("system", systemPrompt));
        }
        messages.Add(new OllamaChatMessage("user", prompt));

        using var response = await _httpClient.PostAsJsonAsync(
            new Uri(_baseUri, "/api/chat"),
            new OllamaChatRequest(_model, messages, Stream: false),
            cancellationToken).ConfigureAwait(false);
        var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException(
                $"Ollama a répondu avec le statut {(int)response.StatusCode}.");
        }

        var result = System.Text.Json.JsonSerializer.Deserialize<OllamaChatResponse>(
            body,
            OllamaJsonOptions.Json);
        var content = result?.Message?.Content?.Trim();
        if (string.IsNullOrWhiteSpace(content))
        {
            throw new InvalidDataException("Ollama n’a renvoyé aucun texte.");
        }
        return content;
    }

    private sealed record OllamaChatRequest(
        [property: JsonPropertyName("model")] string Model,
        [property: JsonPropertyName("messages")] IReadOnlyList<OllamaChatMessage> Messages,
        [property: JsonPropertyName("stream")] bool Stream);

    private sealed record OllamaChatMessage(
        [property: JsonPropertyName("role")] string Role,
        [property: JsonPropertyName("content")] string Content);

    private sealed record OllamaChatResponse(
        [property: JsonPropertyName("message")] OllamaChatMessage? Message);

    private static class OllamaJsonOptions
    {
        public static readonly System.Text.Json.JsonSerializerOptions Json = new()
        {
            PropertyNameCaseInsensitive = true
        };
    }
}
