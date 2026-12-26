using Bunit;
using Microsoft.AspNetCore.Components;
using MyTransportAppWASM.Features.Transit.Components;

namespace MyTransportAppWASM.Tests;

public sealed class StaticRoutePanelBusynessTests : BunitContext
{
  [Fact]
  public void RendersBusynessToggleDirectionSelectorAndFiresCallbacks()
  {
    var providers = new List<TransportProvider>
    {
      new(
        "Rapid Rail KL",
        "",
        3.139,
        101.6869,
        60,
        "Rail",
        new TransportStaticData("https://worker.example/rapid-rail-kl", "/data/routes", "/map", "/data/frequencies", "/busyness"))
    };
    var routes = new List<StaticRoute> { new("KJ", "KJL", "Kelana Jaya Line") };
    var directions = new List<BusynessDirectionOption>
    {
      new(0, "From Putra Heights to Gombak"),
      new(1, "From Gombak to Putra Heights")
    };

    object? toggledValue = null;
    object? selectedDirection = null;

    var cut = Render<StaticRoutePanel>(parameters => parameters
      .Add(p => p.TransportProviders, providers)
      .Add(p => p.SelectedProviderIndex, 0)
      .Add(p => p.HasSelectedStaticData, true)
      .Add(p => p.SelectedRouteId, "KJ")
      .Add(p => p.SelectedDate, "2026-12-07")
      .Add(p => p.Routes, routes)
      .Add(p => p.Busyness, new BusynessPanelState(HasFeed: true, ShowOverlay: true, DirectionOptions: directions))
      .Add(p => p.OnBusynessOverlayChanged, EventCallback.Factory.Create<ChangeEventArgs>(this, e => toggledValue = e.Value))
      .Add(p => p.OnBusynessDirectionChanged, EventCallback.Factory.Create<ChangeEventArgs>(this, e => selectedDirection = e.Value)));

    var toggle = cut.Find("#static-busyness-toggle");
    Assert.True(toggle.HasAttribute("checked"));
    toggle.Change(false);
    Assert.Equal(false, toggledValue);

    var directionSelect = cut.Find("#static-busyness-direction-select");
    Assert.Contains("Both (peak)", directionSelect.InnerHtml);
    Assert.Contains("From Putra Heights to Gombak", directionSelect.InnerHtml);
    Assert.Contains("From Gombak to Putra Heights", directionSelect.InnerHtml);
    directionSelect.Change("1");
    Assert.Equal("1", selectedDirection);
  }

  [Fact]
  public void RendersUnavailableNoteOnlyWhenBusynessFeedIsEnabledAndUnavailable()
  {
    var providers = new List<TransportProvider>
    {
      new(
        "Rapid Rail KL",
        "",
        3.139,
        101.6869,
        60,
        "Rail",
        new TransportStaticData("https://worker.example/rapid-rail-kl", "/data/routes", "/map", "/data/frequencies", "/busyness"))
    };

    var cut = Render<StaticRoutePanel>(parameters => parameters
      .Add(p => p.TransportProviders, providers)
      .Add(p => p.SelectedProviderIndex, 0)
      .Add(p => p.HasSelectedStaticData, true)
      .Add(p => p.Busyness, new BusynessPanelState(HasFeed: true, ShowOverlay: true, IsUnavailable: true)));

    Assert.Contains("Busyness data unavailable", cut.Find(".static-busyness-note").TextContent);

    var withoutFeed = Render<StaticRoutePanel>(parameters => parameters
      .Add(p => p.TransportProviders, providers)
      .Add(p => p.SelectedProviderIndex, 0)
      .Add(p => p.HasSelectedStaticData, true)
      .Add(p => p.Busyness, new BusynessPanelState(HasFeed: false)));

    Assert.Empty(withoutFeed.FindAll("#static-busyness-toggle"));
  }
}
