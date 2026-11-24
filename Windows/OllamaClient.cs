using System;
using System.IO;
using System.Net.Http;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace KeyboardTyper;

internal static class OllamaClient
{
    private const int MaxBytes = 512 * 1024;
    private static readonly HttpClient Client = new(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false })
    {
        BaseAddress = new Uri("http://127.0.0.1:11434"),
        MaxResponseContentBufferSize = MaxBytes,
    };

    internal static async Task<string> Generate(string model, string prompt, CancellationToken cancellation, Uri? testEndpoint = null)
    {
        using var request = new MemoryStream();
        new DataContractJsonSerializer(typeof(GenerateRequest))
            .WriteObject(request, new GenerateRequest { Model = model, Prompt = prompt });
        using var content = new StringContent(Encoding.UTF8.GetString(request.ToArray()), Encoding.UTF8, "application/json");
        using var response = await Client.PostAsync(testEndpoint ?? new Uri("/api/generate", UriKind.Relative),
            content, cancellation).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        using var result = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
        var parsed = (GenerateResponse?)new DataContractJsonSerializer(typeof(GenerateResponse)).ReadObject(result);
        if (parsed is not { Done: true, Response.Length: > 0 and <= 16000 })
            throw new InvalidDataException("Invalid Ollama response.");
        return parsed.Response!;
    }

    [DataContract]
    private sealed class GenerateRequest
    {
        [DataMember(Name = "model")] public string Model { get; set; } = "";
        [DataMember(Name = "prompt")] public string Prompt { get; set; } = "";
        [DataMember(Name = "stream")] public bool Stream { get; set; }
    }

    [DataContract]
    private sealed class GenerateResponse
    {
        [DataMember(Name = "done")] public bool Done { get; set; }
        [DataMember(Name = "response")] public string? Response { get; set; }
    }
}
