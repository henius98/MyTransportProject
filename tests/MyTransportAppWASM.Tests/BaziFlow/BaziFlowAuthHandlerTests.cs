using Moq;
using Moq.Protected;
using System.Net;
using System.Net.Http.Headers;
using Microsoft.Extensions.Configuration;
using Xunit;
// Will be created in GREEN step

namespace MyTransportAppWASM.Tests
{
  public class BaziFlowAuthHandlerTests
  {
    [Fact]
    public async Task SendAsync_AddsBearerToken_WhenApiKeyExists()
    {
      // Arrange
      var mockLocalStorage = new Mock<IBrowserStorageService>();
      mockLocalStorage.Setup(x => x.GetStringAsync("baziflow_api_key", It.IsAny<CancellationToken>()))
          .ReturnsAsync("test_api_key");

      var config = new ConfigurationBuilder()
          .AddInMemoryCollection(new Dictionary<string, string?> { ["BaziFlow:BaseUrl"] = "https://baziflow.example.com" })
          .Build();

      var handler = new BaziFlowAuthHandler(mockLocalStorage.Object, config)
      {
        InnerHandler = new Mock<HttpMessageHandler>().Object
      };

      var mockInnerHandler = Mock.Get(handler.InnerHandler);
      mockInnerHandler.Protected()
          .Setup<Task<HttpResponseMessage>>(
              "SendAsync",
              ItExpr.IsAny<HttpRequestMessage>(),
              ItExpr.IsAny<CancellationToken>()
          )
          .ReturnsAsync(new HttpResponseMessage(HttpStatusCode.OK))
          .Callback<HttpRequestMessage, CancellationToken>((req, _) =>
          {
            Assert.NotNull(req.Headers.Authorization);
            Assert.Equal("Bearer", req.Headers.Authorization.Scheme);
            Assert.Equal("test_api_key", req.Headers.Authorization.Parameter);
          })
          .Verifiable();

      var client = new HttpClient(handler);
      var request = new HttpRequestMessage(HttpMethod.Get, "https://baziflow.example.com/test");

      // Act
      await client.SendAsync(request);

      // Assert
      mockInnerHandler.Verify();
    }

    [Theory]
    [InlineData(null, "https://baziflow.example.com/api")]
    [InlineData("", "https://baziflow.example.com/api")]
    [InlineData("https://baziflow.example.com", "https://thirdparty.example.com/api")]
    [InlineData("https://baziflow.example.com", "http://baziflow.example.com/api")]
    [InlineData("https://baziflow.example.com:8443", "https://baziflow.example.com:443/api")]
    public async Task SendAsync_DoesNotAddBearerToken_WhenOriginUnconfiguredOrMismatched(string? configuredBaseUrl, string requestUrl)
    {
      var mockLocalStorage = new Mock<IBrowserStorageService>();
      mockLocalStorage.Setup(x => x.GetStringAsync("baziflow_api_key", It.IsAny<CancellationToken>()))
          .ReturnsAsync("test_api_key");

      var config = new ConfigurationBuilder()
          .AddInMemoryCollection(new Dictionary<string, string?> { ["BaziFlow:BaseUrl"] = configuredBaseUrl })
          .Build();

      var handler = new BaziFlowAuthHandler(mockLocalStorage.Object, config)
      {
        InnerHandler = new Mock<HttpMessageHandler>().Object
      };

      var mockInnerHandler = Mock.Get(handler.InnerHandler);
      mockInnerHandler.Protected()
          .Setup<Task<HttpResponseMessage>>(
              "SendAsync",
              ItExpr.IsAny<HttpRequestMessage>(),
              ItExpr.IsAny<CancellationToken>()
          )
          .ReturnsAsync(new HttpResponseMessage(HttpStatusCode.OK))
          .Callback<HttpRequestMessage, CancellationToken>((req, _) =>
          {
            Assert.Null(req.Headers.Authorization);
          })
          .Verifiable();

      var client = new HttpClient(handler);
      var request = new HttpRequestMessage(HttpMethod.Get, requestUrl);

      await client.SendAsync(request);

      mockInnerHandler.Verify();
    }
  }
}
