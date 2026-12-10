using System.Net.Http.Json;
using System.Text.Json;
using FlappyServer;

// Test clients pin the same build as the game page for the lifetime of the tab.
internal sealed class GameTestClient(HttpMessageHandler handler) : HttpClient(new BuildHandler(handler))
{
    public GameTestClient() : this(new HttpClientHandler()) { }

    internal static async Task<string> ReadBuild(Uri address)
    {
        var endpoint = new UriBuilder(address)
        {
            Scheme = address.Scheme is "ws" or "http" ? "http" : "https",
            Path = "/api/version", Query = "",
        };
        using var client = new HttpClient();
        var data = await client.GetFromJsonAsync<JsonElement>(endpoint.Uri);
        return data.GetProperty("build").GetString()!;
    }

    private sealed class BuildHandler(HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        private string? build;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            build ??= await ReadBuild(request.RequestUri!);
            request.Headers.Add(ClientBuild.Header, build);
            return await base.SendAsync(request, token);
        }
    }
}
