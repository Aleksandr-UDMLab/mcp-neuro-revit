// [ai-assisted]
using Neuro.RevitMcp.Wire;
using NUnit.Framework;

namespace Neuro.RevitMcp.Tests;

public sealed class EndpointSelectorTests
{
    [Test]
    public void EmptyList_Rejects()
    {
        var selection = EndpointSelector.Select(Array.Empty<RevitEndpoint>(), null, null);

        Assert.That(selection.Endpoint, Is.Null);
        Assert.That(selection.Error, Does.Contain("Нет запущенного"));
    }

    [Test]
    public void SingleInstance_SelectsWithoutYear()
    {
        var only = new RevitEndpoint { ProcessId = 10, Year = 2024, Port = 5000 };

        var selection = EndpointSelector.Select(new[] { only }, null, null);

        Assert.That(selection.Endpoint, Is.SameAs(only));
    }

    [Test]
    public void TwoYears_RequiresChoice()
    {
        var endpoints = new[]
        {
            new RevitEndpoint { ProcessId = 10, Year = 2022, Port = 1 },
            new RevitEndpoint { ProcessId = 11, Year = 2024, Port = 2 }
        };

        var rejected = EndpointSelector.Select(endpoints, null, null);
        var chosen = EndpointSelector.Select(endpoints, 2022, null);

        Assert.That(rejected.Endpoint, Is.Null);
        Assert.That(chosen.Endpoint!.ProcessId, Is.EqualTo(10));
    }

    [Test]
    public void SameYear_RequiresProcessId()
    {
        var endpoints = new[]
        {
            new RevitEndpoint { ProcessId = 10, Year = 2024, Port = 1 },
            new RevitEndpoint { ProcessId = 11, Year = 2024, Port = 2 }
        };

        var rejected = EndpointSelector.Select(endpoints, 2024, null);
        var chosen = EndpointSelector.Select(endpoints, 2024, 11);

        Assert.That(rejected.Endpoint, Is.Null);
        Assert.That(chosen.Endpoint!.Port, Is.EqualTo(2));
    }
}
