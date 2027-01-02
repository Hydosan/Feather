/// <summary>Lets tests reach their own server, and nothing on the internet.</summary>
internal sealed class OnlyThisPc() : DelegatingHandler(new HttpClientHandler())
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel) =>
        request.RequestUri is { IsLoopback: true } ? base.SendAsync(request, cancel) : throw new InvalidOperationException($"This test tried to go online: {request.RequestUri}");
}
