
namespace MyTransportAppWASM.Features.Fortune.Services
{
  public interface IBaziFlowService
  {
    Task<ProfileData?> GetProfileAsync(CancellationToken cancellationToken = default);
    Task<bool> CreateProfileAsync(CreateProfileRequest request, CancellationToken cancellationToken = default);
    Task<bool> SetupProfileAsync(string apiKey, CreateProfileRequest request, CancellationToken cancellationToken = default);
    Task<FortuneData?> GetDateFortuneAsync(string targetDate, CancellationToken cancellationToken = default);
    Task SaveApiKeyAsync(string apiKey, CancellationToken cancellationToken = default);
    Task<bool> HasApiKeyAsync(CancellationToken cancellationToken = default);
  }
}
