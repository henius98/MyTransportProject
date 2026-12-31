namespace MyTransportAppWASM.Core.Services
{
  public sealed class AppStateService
  {
    public string? ReturnUrl { get; set; }

    public bool IsLoginRequested { get; private set; }

    public event Action? OnShowLoginRequested;

    public bool IsApiKeysModalRequested { get; private set; }

    public ApiKeyProvider? RequestedApiKeyProvider { get; private set; }

    public event Action? OnShowApiKeysRequested;

    public void RequestShowApiKeys(ApiKeyProvider? provider = null)
    {
      RequestedApiKeyProvider = provider;
      IsApiKeysModalRequested = true;
      OnShowApiKeysRequested?.Invoke();
    }

    public void DismissApiKeysRequest()
    {
      IsApiKeysModalRequested = false;
      RequestedApiKeyProvider = null;
    }

    public void RequestShowLogin()
    {
      IsLoginRequested = true;
      OnShowLoginRequested?.Invoke();
    }

    public void RequestShowLogin(string? returnUrl)
    {
      ReturnUrl = returnUrl;
      RequestShowLogin();
    }

    public void ClearLoginRequest()
    {
      IsLoginRequested = false;
    }

    public string? TakeReturnUrl()
    {
      var returnUrl = ReturnUrl;
      ReturnUrl = null;
      return returnUrl;
    }

    public void ClearReturnUrl()
    {
      ReturnUrl = null;
    }

    public void DismissLoginRequest()
    {
      IsLoginRequested = false;
      ReturnUrl = null;
    }
  }
}
