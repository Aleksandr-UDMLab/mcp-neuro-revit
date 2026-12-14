// [ai-assisted]
using Neuro.RevitMcp.Wire;
using NUnit.Framework;

namespace Neuro.RevitMcp.Tests;

public sealed class ScenarioValidationTests
{
    [Test]
    public void ValidReadOnlyPlan_PassesBeforeAnyLiveCall()
    {
        var validation = Validate(
            new ScenarioStep { Name = "контекст", Kind = "context", ViewType = "FloorPlan" },
            new ScenarioStep
            {
                Name = "кнопка видна",
                Kind = "uiAssert",
                Selector = new ScenarioUiSelector { WindowTitle = "Плагин", AutomationId = "RunButton" },
                Expect = new ScenarioUiExpectation { IsEnabled = true, ControlTypeEquals = "Button" }
            },
            new ScenarioStep
            {
                Name = "стены есть",
                Kind = "elementCount",
                Category = "OST_Walls",
                Count = new ScenarioNumericExpectation { Operator = "greaterOrEqual", Value = 1 }
            },
            new ScenarioStep
            {
                Name = "ровно две стены",
                Kind = "categoryCount",
                Category = "OST_Walls",
                Count = new ScenarioNumericExpectation { Operator = "equals", Value = 2 }
            });

        Assert.That(validation.IsValid, Is.True, string.Join("; ", validation.Errors));
    }

    [Test]
    public void InvalidTargetAndMissingSteps_FailClosed()
    {
        var validation = ScenarioValidator.Validate(0, 2019, "model.rvt", null, false, 120, "bad");

        Assert.That(validation.IsValid, Is.False);
        Assert.That(ErrorText(validation), Does.Contain("processId"));
        Assert.That(ErrorText(validation), Does.Contain("expectedYear"));
        Assert.That(ErrorText(validation), Does.Contain("expectedDocumentPath"));
        Assert.That(ErrorText(validation), Does.Contain("steps"));
    }

    [Test]
    public void UnknownKindAndForeignFields_AreRejected()
    {
        var validation = Validate(
            new ScenarioStep { Name = "опасно", Kind = "sendCode" },
            new ScenarioStep
            {
                Name = "не тот контекст",
                Kind = "context",
                Actions = new[] { new ScenarioUiAction { Action = "delay", Milliseconds = 1 } }
            });

        Assert.That(validation.IsValid, Is.False);
        Assert.That(ErrorText(validation), Does.Contain("неизвестный kind"));
        Assert.That(ErrorText(validation), Does.Contain("UI-поля"));
    }

    [Test]
    public void UiActions_RequireExplicitOptInEvenWhenReadOnly()
    {
        var step = new ScenarioStep
        {
            Name = "пакет",
            Kind = "uiActions",
            Actions = new[] { new ScenarioUiAction { Action = "find", AutomationId = "RunButton" } }
        };

        var rejected = Validate(new[] { step }, allowUiActions: false);
        var allowed = Validate(new[] { step }, allowUiActions: true);

        Assert.That(rejected.IsValid, Is.False);
        Assert.That(ErrorText(rejected), Does.Contain("allowUiActions=true"));
        Assert.That(allowed.IsValid, Is.True, string.Join("; ", allowed.Errors));
    }

    [Test]
    public void MutatingUiAction_IsAllowedOnlyInsideOptedInBatch()
    {
        var step = new ScenarioStep
        {
            Name = "нажать",
            Kind = "uiActions",
            Actions = new[] { new ScenarioUiAction { Action = "click", AutomationId = "RunButton" } }
        };

        Assert.That(Validate(new[] { step }, allowUiActions: false).IsValid, Is.False);
        Assert.That(Validate(new[] { step }, allowUiActions: true).IsValid, Is.True);
    }

    [Test]
    public void Screenshot_IsRejectedEvenWithOptIn()
    {
        var validation = Validate(new[]
        {
            new ScenarioStep
            {
                Name = "файл",
                Kind = "uiActions",
                Actions = new[] { new ScenarioUiAction { Action = "screenshot", AutomationId = "RunButton" } }
            }
        }, allowUiActions: true);

        Assert.That(validation.IsValid, Is.False);
        Assert.That(ErrorText(validation), Does.Contain("screenshot"));
    }

    [Test]
    public void StoreAsReference_MustPointBackwards()
    {
        var forward = Validate(new[]
        {
            new ScenarioStep
            {
                Name = "вперёд",
                Kind = "uiActions",
                Actions = new[]
                {
                    new ScenarioUiAction { Action = "state", Handle = "@later" },
                    new ScenarioUiAction { Action = "find", AutomationId = "RunButton", StoreAs = "later" }
                }
            }
        }, allowUiActions: true);
        var backward = Validate(new[]
        {
            new ScenarioStep
            {
                Name = "назад",
                Kind = "uiActions",
                Actions = new[]
                {
                    new ScenarioUiAction { Action = "find", AutomationId = "RunButton", StoreAs = "button" },
                    new ScenarioUiAction { Action = "state", Handle = "@button" }
                }
            }
        }, allowUiActions: true);

        Assert.That(forward.IsValid, Is.False);
        Assert.That(ErrorText(forward), Does.Contain("не был создан раньше"));
        Assert.That(backward.IsValid, Is.True, string.Join("; ", backward.Errors));
    }

    [Test]
    public void ExistsFalse_RejectsStateExpectations()
    {
        var validation = Validate(new ScenarioStep
        {
            Name = "окно закрылось",
            Kind = "uiAssert",
            Selector = new ScenarioUiSelector { AutomationId = "Dialog" },
            Expect = new ScenarioUiExpectation { Exists = false, IsEnabled = true }
        });

        Assert.That(validation.IsValid, Is.False);
        Assert.That(ErrorText(validation), Does.Contain("exists=false"));
    }

    [Test]
    public void NumericExpectation_ValidatesOperatorAndBounds()
    {
        var invalid = Validate(new ScenarioStep
        {
            Name = "число",
            Kind = "categoryCount",
            Category = "OST_Walls",
            Count = new ScenarioNumericExpectation { Operator = "between", Value = 2 }
        });
        var valid = Validate(new ScenarioStep
        {
            Name = "число",
            Kind = "categoryCount",
            Category = "OST_Walls",
            Count = new ScenarioNumericExpectation { Operator = "between", Value = 1, SecondValue = 3 }
        });

        Assert.That(invalid.IsValid, Is.False);
        Assert.That(ErrorText(invalid), Does.Contain("secondValue"));
        Assert.That(valid.IsValid, Is.True, string.Join("; ", valid.Errors));
    }

    [Test]
    public void WaitsBeyondScenarioBudget_AreRejectedUpfront()
    {
        var validation = Validate(new[]
        {
            new ScenarioStep
            {
                Name = "долго",
                Kind = "uiAssert",
                TimeoutMilliseconds = 9000,
                Selector = new ScenarioUiSelector { AutomationId = "RunButton" }
            }
        }, allowUiActions: false, maxDurationSeconds: 5);

        Assert.That(validation.IsValid, Is.False);
        Assert.That(ErrorText(validation), Does.Contain("maxDurationSeconds"));
    }

    [Test]
    public void StepNames_MustBeUnique()
    {
        var validation = Validate(
            new ScenarioStep { Name = "одинаково", Kind = "context" },
            new ScenarioStep { Name = "ОДИНАКОВО", Kind = "context" });

        Assert.That(validation.IsValid, Is.False);
        Assert.That(ErrorText(validation), Does.Contain("повторяется"));
    }

    private static string ErrorText(ScenarioValidationResult validation)
    {
        return string.Join("\n", validation.Errors);
    }

    private static ScenarioValidationResult Validate(params ScenarioStep[] steps)
    {
        return Validate(steps, allowUiActions: false, maxDurationSeconds: 120);
    }

    private static ScenarioValidationResult Validate(
        ScenarioStep[] steps,
        bool allowUiActions,
        int? maxDurationSeconds = 120)
    {
        return ScenarioValidator.Validate(
            1234,
            2024,
            "C:\\Models\\Scenario.rvt",
            steps,
            allowUiActions,
            maxDurationSeconds,
            "unit");
    }
}
