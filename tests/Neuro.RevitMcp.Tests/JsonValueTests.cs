// [ai-assisted]
using Neuro.RevitMcp.Wire;
using NUnit.Framework;

namespace Neuro.RevitMcp.Tests;

public sealed class JsonValueTests
{
    [Test]
    public void RoundTrip_KeepsNestedText()
    {
        var root = JsonValue.Object();
        root.Set("tool", JsonValue.String("ai_element_filter"));
        var data = JsonValue.Object();
        data.Set("filterCategory", JsonValue.String("OST_Walls"));
        data.Set("boundingBoxMin", Lengths());
        root.Set("data", data);

        var parsed = JsonValue.Parse(root.ToJson());

        Assert.That(parsed.Get("data")!.GetString("filterCategory"), Is.EqualTo("OST_Walls"));
        Assert.That(parsed.Get("data")!.Get("boundingBoxMin")!.GetDouble("x"), Is.EqualTo(10));
    }

    [Test]
    public void Parse_ReadsEscapedQuote()
    {
        var parsed = JsonValue.Parse("{\"code\":\"return \\\"ok\\\";\"}");

        Assert.That(parsed.GetString("code"), Is.EqualTo("return \"ok\";"));
    }

    [Test]
    public void ToJson_WritesNonFiniteNumbersAsNull()
    {
        var root = JsonValue.Object();
        root.Set("positive", JsonValue.FromNumber(double.PositiveInfinity));
        root.Set("negative", JsonValue.FromNumber(double.NegativeInfinity));
        root.Set("nan", JsonValue.FromNumber(double.NaN));

        var json = root.ToJson();

        Assert.That(json, Does.Contain("\"positive\":null"));
        Assert.That(json, Does.Contain("\"negative\":null"));
        Assert.That(json, Does.Contain("\"nan\":null"));
        Assert.DoesNotThrow(() => JsonValue.Parse(json));
    }

    private static JsonValue Lengths()
    {
        var point = JsonValue.Object();
        point.Set("x", JsonValue.FromNumber(10));
        point.Set("y", JsonValue.FromNumber(0));
        point.Set("z", JsonValue.FromNumber(-5));
        return point;
    }
}
