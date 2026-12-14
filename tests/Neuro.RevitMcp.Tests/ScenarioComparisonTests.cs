// [ai-assisted]
using Neuro.RevitMcp.Wire;
using NUnit.Framework;

namespace Neuro.RevitMcp.Tests;

public sealed class ScenarioComparisonTests
{
    [Test]
    public void TextEquals_IgnoresCaseLikeUiSelectors()
    {
        Assert.That(ScenarioComparison.TextMatches("ControlType.Button", "controltype.button", "equals"), Is.True);
        Assert.That(ScenarioComparison.TextMatches("Кнопка", "кнопка", "equals"), Is.True);
        Assert.That(ScenarioComparison.TextMatches("Кнопка", "Другая", "equals"), Is.False);
    }

    [Test]
    public void TextContains_UsesOrdinalIgnoreCaseAndRejectsNullActual()
    {
        Assert.That(ScenarioComparison.TextMatches("Готово: 12 элементов", "12 элементов", "contains"), Is.True);
        Assert.That(ScenarioComparison.TextMatches(null, "12", "contains"), Is.False);
    }

    [Test]
    public void NumberEquals_HonorsTolerance()
    {
        var expectation = new ScenarioNumericExpectation { Operator = "equals", Value = 10, Tolerance = 0.5 };

        Assert.That(ScenarioComparison.NumberMatches(10.49, expectation, out var inside), Is.True, inside);
        Assert.That(ScenarioComparison.NumberMatches(10.51, expectation, out var outside), Is.False);
        Assert.That(outside, Does.Contain("10.51"));
    }

    [Test]
    public void NumberBetween_IsInclusive()
    {
        var expectation = new ScenarioNumericExpectation { Operator = "between", Value = 2, SecondValue = 4 };

        Assert.That(ScenarioComparison.NumberMatches(2, expectation, out _), Is.True);
        Assert.That(ScenarioComparison.NumberMatches(4, expectation, out _), Is.True);
        Assert.That(ScenarioComparison.NumberMatches(4.01, expectation, out _), Is.False);
    }

    [Test]
    public void NumberComparison_RejectsNonFiniteExpectation()
    {
        var expectation = new ScenarioNumericExpectation { Operator = "equals", Value = double.NaN };

        Assert.That(ScenarioComparison.NumberMatches(1, expectation, out var reason), Is.False);
        Assert.That(reason, Does.Contain("NaN"));
    }

    [Test]
    public void NumericOperatorAliases_NormalizeToCanonicalNames()
    {
        Assert.That(ScenarioComparison.NormalizeNumericOperator("gte"), Is.EqualTo("greaterorequal"));
        Assert.That(ScenarioComparison.NormalizeNumericOperator("less-than"), Is.EqualTo("lessthan"));
        Assert.That(ScenarioComparison.NormalizeNumericOperator(null), Is.EqualTo("equals"));
    }
}
