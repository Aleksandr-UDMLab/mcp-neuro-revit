// [ai-assisted]
using Neuro.RevitMcp;
using NUnit.Framework;

namespace Neuro.RevitMcp.Tests;

public sealed class LevelDiffTests
{
    [Test]
    public void NormalizeNumericId_NullAndInvalid_AreAbsent()
    {
        Assert.That(LevelDiff.NormalizeNumericId(null), Is.Null);
        Assert.That(LevelDiff.NormalizeNumericId(-1), Is.Null);
    }

    [Test]
    public void NormalizeNumericId_Keeps64BitValuesAsInvariantDecimalText()
    {
        Assert.That(LevelDiff.NormalizeNumericId(2147495992L), Is.EqualTo("2147495992"));
        Assert.That(LevelDiff.NormalizeNumericId(long.MaxValue), Is.EqualTo("9223372036854775807"));
    }

    [Test]
    public void Compare_NullAndInvalidRepresentations_DoNotCreateFalseChange()
    {
        var change = LevelDiff.Compare(null, "-1");

        Assert.That(change.Changed, Is.False);
        Assert.That(change.Before, Is.Null);
        Assert.That(change.After, Is.Null);
    }

    [Test]
    public void Compare_CanonicalEquivalentIds_DoNotCreateFalseChange()
    {
        var change = LevelDiff.Compare("00042", "42");

        Assert.That(change.Changed, Is.False);
        Assert.That(change.Before, Is.EqualTo("42"));
        Assert.That(change.After, Is.EqualTo("42"));
    }

    [Test]
    public void Compare_LevelOnlyMove_ReportsBeforeAndAfterIds()
    {
        var change = LevelDiff.Compare("101", "202");

        Assert.That(change.Changed, Is.True);
        Assert.That(change.Before, Is.EqualTo("101"));
        Assert.That(change.After, Is.EqualTo("202"));
    }

    [Test]
    public void Compare_NullToValidLevel_ReportsNullBeforeAndStableIdAfter()
    {
        var change = LevelDiff.Compare(null, "9223372036854775807");

        Assert.That(change.Changed, Is.True);
        Assert.That(change.Before, Is.Null);
        Assert.That(change.After, Is.EqualTo("9223372036854775807"));
    }

    [Test]
    public void FingerprintPart_DependsOnlyOnCanonicalStableId()
    {
        Assert.That(LevelDiff.FingerprintPart("00042"), Is.EqualTo(LevelDiff.FingerprintPart("42")));
        Assert.That(LevelDiff.FingerprintPart("42"), Is.Not.EqualTo(LevelDiff.FingerprintPart("43")));
        Assert.That(LevelDiff.FingerprintPart(null), Is.EqualTo(LevelDiff.FingerprintPart("-1")));
    }

    [Test]
    public void FrozenSelectionCapture_KeepsOnlyCapturedNonEmptyIdsInStableOrder()
    {
        var frozen = FrozenSelection.CaptureUniqueIds(new string?[] { "b", null, string.Empty, "a", "c" });

        Assert.That(frozen, Is.EqualTo(new[] { "a", "b", "c" }));
    }

    [Test]
    public void StableTextChangeAfterCaptureLimit_IsDetectedEvenWhenStoredTextMatches()
    {
        var prefix = new string('x', 512);
        var before = StableText.Capture(prefix + "before", 512);
        var after = StableText.Capture(prefix + "after", 512);

        Assert.That(before.Text, Is.EqualTo(after.Text));
        Assert.That(before.Text!.Length, Is.EqualTo(512));
        Assert.That(before.IsTruncated, Is.True);
        Assert.That(StableText.Same(before, after), Is.False);
    }

    [Test]
    public void StableTextSameCompleteValue_AvoidsFalseChange()
    {
        var before = StableText.Capture(new string('x', 700), 512);
        var after = StableText.Capture(new string('x', 700), 512);

        Assert.That(StableText.Same(before, after), Is.True);
    }

    [Test]
    public void StableTextNullAndEmpty_AreDistinctValues()
    {
        var nullValue = StableText.Capture(null, 512);
        var emptyValue = StableText.Capture(string.Empty, 512);

        Assert.That(nullValue.Text, Is.Null);
        Assert.That(emptyValue.Text, Is.EqualTo(string.Empty));
        Assert.That(StableText.Same(nullValue, emptyValue), Is.False);
    }

    [Test]
    public void StableTextOutputTruncation_CoversCaptureAndResponseLimits()
    {
        var beyondCapture = StableText.Capture(new string('x', 513), 512);
        var beyondResponseOnly = StableText.Capture(new string('x', 200), 512);
        var visible = StableText.Capture(new string('x', 160), 512);

        Assert.That(StableText.IsOutputTruncated(beyondCapture, 160), Is.True);
        Assert.That(StableText.IsOutputTruncated(beyondResponseOnly, 160), Is.True);
        Assert.That(StableText.IsOutputTruncated(visible, 160), Is.False);
    }
}
