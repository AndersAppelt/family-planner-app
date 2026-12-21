using System.Net.Sockets;
using System.Text.Json;
using Family.Core;

namespace Family.Host;

/// <summary>
/// The models a chat-completions endpoint offers, such as LM Studio's server, for the assistant chat to pick from.
/// </summary>
public static class AssistantModels
{
    private sealed record ModelList(List<Model>? Data);

    private sealed record Model(string? Id);

    /// <summary>
    /// The chat models at the endpoint, by id. Fails with <c>assistant.not_running</c> when nothing answers there,
    /// <c>assistant.unreachable</c> when the machine can't be reached, <c>assistant.unexpected_response</c> for an answer
    /// that isn't a model list, and <c>assistant.no_models</c> when it lists none.
    /// </summary>
    public static async Task<Result<List<string>>> ListAsync(HttpClient http, Uri endpoint, CancellationToken cancellationToken)
    {
        Uri models = new(endpoint.ToString().TrimEnd('/') + "/models");
        ModelList? list;
        try
        {
            using HttpResponseMessage response = await http.GetAsync(models, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                return new Error("assistant.unexpected_response", $"{models} answered {(int)response.StatusCode} {response.ReasonPhrase}.");
            }

            list = await response.Content.ReadFromJsonAsync<ModelList>(JsonSerializerOptions.Web, cancellationToken);
        }
        catch (HttpRequestException exception) when (exception.InnerException is SocketException { SocketErrorCode: SocketError.ConnectionRefused })
        {
            return new Error("assistant.not_running",
                $"Nothing answers at {endpoint}. Start LM Studio and its server, or check the address.");
        }
        catch (HttpRequestException exception)
        {
            return new Error("assistant.unreachable", $"Could not reach {endpoint}: {exception.Message}");
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new Error("assistant.unreachable", $"{endpoint} did not answer in time.");
        }
        catch (Exception exception) when (exception is JsonException or NotSupportedException)
        {
            return new Error("assistant.unexpected_response", $"{models} did not answer with a model list: {exception.Message}");
        }

        // shortcut: embedding models are told apart by name, as the standard model list has no type; read LM Studio's
        // own model types if a chat model's name ever contains "embed".
        List<string> ids = [.. (list?.Data ?? [])
            .Select(model => model.Id)
            .OfType<string>()
            .Where(id => !id.Contains("embed", StringComparison.OrdinalIgnoreCase))];
        return ids.Count == 0
            ? new Error("assistant.no_models", $"{endpoint} has no chat models. Download one in LM Studio.")
            : ids;
    }
}
