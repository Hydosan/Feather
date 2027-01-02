using System.Collections.Concurrent;

/// <summary>Lets tests reach their own server and answers they made up, and nothing on the internet.</summary>
internal sealed class OnlyThisPc() : DelegatingHandler(new HttpClientHandler())
{
    /// <summary>What a test says for an address. Each uses project names of its own, because they run side by side.</summary>
    public static ConcurrentDictionary<string, Func<HttpRequestMessage, HttpResponseMessage>> Answers { get; } = [];

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
    {
        if (Answers.TryGetValue(request.RequestUri!.AbsoluteUri, out var answer)) return Task.FromResult(answer(request));
        return request.RequestUri.IsLoopback ? base.SendAsync(request, cancel) : throw new InvalidOperationException($"This test tried to go online: {request.RequestUri}");
    }
}
