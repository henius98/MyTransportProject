using System.Net.Http.Headers;
using Microsoft.Extensions.Configuration;

namespace MyTransportAppWASM.Features.Fortune.Services
{
  public sealed class BaziFlowAuthHandler : DelegatingHandler
  {
    private readonly IBrowserStorageService _localStorage;
    private readonly Uri? _expectedOrigin;

    public BaziFlowAuthHandler(IBrowserStorageService localStorage, IConfiguration? configuration = null)
    {
      _localStorage = localStorage;
      _expectedOrigin = configuration?["BaziFlow:BaseUrl"] is { } url && Uri.TryCreate(url, UriKind.Absolute, out var uri)
          ? uri
          : null;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
      var isTargetOrigin = _expectedOrigin is not null
          && request.RequestUri is { IsAbsoluteUri: true } target
          && string.Equals(target.Scheme, _expectedOrigin.Scheme, StringComparison.OrdinalIgnoreCase)
          && string.Equals(target.Host, _expectedOrigin.Host, StringComparison.OrdinalIgnoreCase)
          && target.Port == _expectedOrigin.Port;

      if (isTargetOrigin)
      {
        var apiKey = await _localStorage.GetStringAsync(BaziFlowService.ApiKeyStorageKey, cancellationToken);
        if (!string.IsNullOrEmpty(apiKey))
        {
          request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        }
      }

      return await base.SendAsync(request, cancellationToken);
    }
  }
}
