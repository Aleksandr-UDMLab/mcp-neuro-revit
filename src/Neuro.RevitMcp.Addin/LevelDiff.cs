// [ai-assisted]
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Neuro.RevitMcp
{
    /// <summary>
    /// Канонизация и сравнение стабильных числовых id уровней без зависимости от Revit API.
    /// </summary>
    internal static class LevelDiff
    {
        private const long InvalidElementIdNumber = -1;

        public static string? NormalizeNumericId(long? numericId)
        {
            if (!numericId.HasValue || numericId.Value == InvalidElementIdNumber)
            {
                return null;
            }

            return numericId.Value.ToString(CultureInfo.InvariantCulture);
        }

        public static string? NormalizeStoredId(string? levelId)
        {
            if (string.IsNullOrWhiteSpace(levelId))
            {
                return null;
            }

            var trimmed = levelId.Trim();
            long numeric;
            if (long.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out numeric))
            {
                return NormalizeNumericId(numeric);
            }

            return trimmed;
        }

        public static string FingerprintPart(string? levelId)
        {
            var normalized = NormalizeStoredId(levelId);
            return normalized is null ? "level:null" : "level:id:" + normalized;
        }

        public static LevelIdChange Compare(string? before, string? after)
        {
            var normalizedBefore = NormalizeStoredId(before);
            var normalizedAfter = NormalizeStoredId(after);
            return new LevelIdChange(
                normalizedBefore,
                normalizedAfter,
                !string.Equals(normalizedBefore, normalizedAfter, StringComparison.Ordinal));
        }
    }

    internal readonly struct LevelIdChange
    {
        public LevelIdChange(string? before, string? after, bool changed)
        {
            Before = before;
            After = after;
            Changed = changed;
        }

        public string? Before { get; }
        public string? After { get; }
        public bool Changed { get; }
    }

    internal static class FrozenSelection
    {
        public static List<string> CaptureUniqueIds(IEnumerable<string?> uniqueIds)
        {
            var rows = new List<string>();
            foreach (var uniqueId in uniqueIds)
            {
                if (!string.IsNullOrEmpty(uniqueId))
                {
                    rows.Add(uniqueId);
                }
            }

            rows.Sort(StringComparer.Ordinal);
            return rows;
        }
    }

    internal static class StableText
    {
        public static StableTextValue Capture(string? value, int maximumLength)
        {
            if (maximumLength < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(maximumLength));
            }

            var isTruncated = value is not null && value.Length > maximumLength;
            var text = value is null ? null : isTruncated ? value.Substring(0, maximumLength) : value;
            return new StableTextValue(text, value is null, isTruncated, FullValueHash(value));
        }

        public static bool Same(StableTextValue before, StableTextValue after)
        {
            return before.IsNull == after.IsNull && string.Equals(before.Hash, after.Hash, StringComparison.Ordinal);
        }

        public static bool IsOutputTruncated(StableTextValue value, int maximumOutputLength)
        {
            return !value.IsNull && (value.IsTruncated || (value.Text?.Length ?? 0) > maximumOutputLength);
        }

        public static string Sha256(string text)
        {
            using (var hash = SHA256.Create())
            {
                var bytes = hash.ComputeHash(Encoding.UTF8.GetBytes(text));
                var builder = new StringBuilder(bytes.Length * 2);
                foreach (var value in bytes)
                {
                    builder.Append(value.ToString("x2", CultureInfo.InvariantCulture));
                }

                return builder.ToString();
            }
        }

        private static string FullValueHash(string? value)
        {
            if (value is null)
            {
                return Sha256("null");
            }

            return Sha256("text:" + value.Length.ToString(CultureInfo.InvariantCulture) + ":" + value);
        }
    }

    internal readonly struct StableTextValue
    {
        public StableTextValue(string? text, bool isNull, bool isTruncated, string hash)
        {
            Text = text;
            IsNull = isNull;
            IsTruncated = isTruncated;
            Hash = hash;
        }

        public string? Text { get; }
        public bool IsNull { get; }
        public bool IsTruncated { get; }
        public string Hash { get; }
    }
}
