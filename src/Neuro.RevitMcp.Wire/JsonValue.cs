// [ai-assisted]
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Neuro.RevitMcp.Wire
{
    /// <summary>
    /// Значение JSON без сторонних библиотек.
    /// </summary>
    public sealed class JsonValue
    {
        private JsonValue(
            JsonKind kind,
            string? text,
            double number,
            bool flag,
            List<JsonValue>? items,
            Dictionary<string, JsonValue>? members)
        {
            Kind = kind;
            Text = text;
            Number = number;
            Flag = flag;
            Items = items;
            Members = members;
        }

        /// <summary>
        /// Вид значения.
        /// </summary>
        public JsonKind Kind { get; }

        /// <summary>
        /// Текст, если значение — строка.
        /// </summary>
        public string? Text { get; }

        /// <summary>
        /// Число, если значение — число.
        /// </summary>
        public double Number { get; }

        /// <summary>
        /// Логическое значение.
        /// </summary>
        public bool Flag { get; }

        /// <summary>
        /// Элементы массива.
        /// </summary>
        public List<JsonValue>? Items { get; }

        /// <summary>
        /// Поля объекта.
        /// </summary>
        public Dictionary<string, JsonValue>? Members { get; }

        /// <summary>
        /// Создаёт пустой объект.
        /// </summary>
        public static JsonValue Object()
        {
            return new JsonValue(JsonKind.Object, null, 0, false, null, new Dictionary<string, JsonValue>());
        }

        /// <summary>
        /// Создаёт пустой массив.
        /// </summary>
        public static JsonValue Array()
        {
            return new JsonValue(JsonKind.Array, null, 0, false, new List<JsonValue>(), null);
        }

        /// <summary>
        /// Создаёт строку.
        /// </summary>
        public static JsonValue String(string text)
        {
            if (text is null)
            {
                throw new ArgumentNullException(nameof(text));
            }

            return new JsonValue(JsonKind.String, text, 0, false, null, null);
        }

        /// <summary>
        /// Создаёт число.
        /// </summary>
        public static JsonValue FromNumber(double number)
        {
            return new JsonValue(JsonKind.Number, null, number, false, null, null);
        }

        /// <summary>
        /// Создаёт логическое значение.
        /// </summary>
        public static JsonValue FromBoolean(bool flag)
        {
            return new JsonValue(JsonKind.Boolean, null, 0, flag, null, null);
        }

        /// <summary>
        /// Создаёт null.
        /// </summary>
        public static JsonValue Null()
        {
            return new JsonValue(JsonKind.Null, null, 0, false, null, null);
        }

        /// <summary>
        /// Разбирает один документ JSON.
        /// </summary>
        public static JsonValue Parse(string text)
        {
            if (text is null)
            {
                throw new ArgumentNullException(nameof(text));
            }

            var parser = new Parser(text);
            var value = parser.ReadValue();
            parser.SkipWhitespace();
            if (!parser.IsEnd)
            {
                throw new FormatException("После JSON есть лишний текст.");
            }

            return value;
        }

        /// <summary>
        /// Возвращает поле объекта или null, если поля нет.
        /// </summary>
        public JsonValue? Get(string name)
        {
            if (Members is null)
            {
                return null;
            }

            if (!Members.TryGetValue(name, out var value))
            {
                return null;
            }

            if (value.Kind == JsonKind.Null)
            {
                return null;
            }

            return value;
        }

        /// <summary>
        /// Записывает поле объекта.
        /// </summary>
        public void Set(string name, JsonValue value)
        {
            if (Members is null)
            {
                throw new InvalidOperationException("Значение не является объектом.");
            }

            if (value is null)
            {
                throw new ArgumentNullException(nameof(value));
            }

            Members[name] = value;
        }

        /// <summary>
        /// Добавляет элемент массива.
        /// </summary>
        public void Add(JsonValue value)
        {
            if (Items is null)
            {
                throw new InvalidOperationException("Значение не является массивом.");
            }

            if (value is null)
            {
                throw new ArgumentNullException(nameof(value));
            }

            Items.Add(value);
        }

        /// <summary>
        /// Возвращает строковое поле.
        /// </summary>
        public string? GetString(string name)
        {
            var value = Get(name);
            if (value is null)
            {
                return null;
            }

            if (value.Kind == JsonKind.String)
            {
                return value.Text;
            }

            if (value.Kind == JsonKind.Number)
            {
                return value.Number.ToString(CultureInfo.InvariantCulture);
            }

            return null;
        }

        /// <summary>
        /// Возвращает целое поле.
        /// </summary>
        public int? GetInt32(string name)
        {
            var number = GetDouble(name);
            if (number is null)
            {
                return null;
            }

            return (int)number.Value;
        }

        /// <summary>
        /// Возвращает числовое поле.
        /// </summary>
        public double? GetDouble(string name)
        {
            var value = Get(name);
            if (value is null)
            {
                return null;
            }

            if (value.Kind == JsonKind.Number)
            {
                return value.Number;
            }

            if (value.Kind == JsonKind.String &&
                double.TryParse(value.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed))
            {
                return parsed;
            }

            return null;
        }

        /// <summary>
        /// Возвращает логическое поле.
        /// </summary>
        public bool? GetBoolean(string name)
        {
            var value = Get(name);
            if (value is null || value.Kind != JsonKind.Boolean)
            {
                return null;
            }

            return value.Flag;
        }

        /// <summary>
        /// Сериализует значение в одну строку.
        /// </summary>
        public string ToJson()
        {
            var builder = new StringBuilder();
            Write(builder);
            return builder.ToString();
        }

        private void Write(StringBuilder builder)
        {
            switch (Kind)
            {
                case JsonKind.Null:
                    builder.Append("null");
                    return;
                case JsonKind.Boolean:
                    builder.Append(Flag ? "true" : "false");
                    return;
                case JsonKind.Number:
                    builder.Append(double.IsNaN(Number) || double.IsInfinity(Number) ? "null" : Number.ToString("G17", CultureInfo.InvariantCulture));
                    return;
                case JsonKind.String:
                    WriteString(builder, Text ?? string.Empty);
                    return;
                case JsonKind.Array:
                    builder.Append('[');
                    for (var index = 0; index < Items!.Count; index++)
                    {
                        if (index > 0)
                        {
                            builder.Append(',');
                        }

                        Items[index].Write(builder);
                    }

                    builder.Append(']');
                    return;
                case JsonKind.Object:
                    builder.Append('{');
                    var first = true;
                    foreach (var member in Members!)
                    {
                        if (!first)
                        {
                            builder.Append(',');
                        }

                        first = false;
                        WriteString(builder, member.Key);
                        builder.Append(':');
                        member.Value.Write(builder);
                    }

                    builder.Append('}');
                    return;
                default:
                    throw new InvalidOperationException("Неизвестный вид JSON.");
            }
        }

        private static void WriteString(StringBuilder builder, string text)
        {
            builder.Append('"');
            foreach (var character in text)
            {
                switch (character)
                {
                    case '"':
                        builder.Append("\\\"");
                        break;
                    case '\\':
                        builder.Append("\\\\");
                        break;
                    case '\n':
                        builder.Append("\\n");
                        break;
                    case '\r':
                        builder.Append("\\r");
                        break;
                    case '\t':
                        builder.Append("\\t");
                        break;
                    default:
                        if (character < ' ')
                        {
                            builder.Append("\\u");
                            builder.Append(((int)character).ToString("X4", CultureInfo.InvariantCulture));
                        }
                        else
                        {
                            builder.Append(character);
                        }

                        break;
                }
            }

            builder.Append('"');
        }

        private sealed class Parser
        {
            private readonly string _text;
            private int _index;

            public Parser(string text)
            {
                _text = text;
            }

            public bool IsEnd => _index >= _text.Length;

            public JsonValue ReadValue()
            {
                SkipWhitespace();
                if (IsEnd)
                {
                    throw new FormatException("Пустой JSON.");
                }

                var current = _text[_index];
                if (current == '{')
                {
                    return ReadObject();
                }

                if (current == '[')
                {
                    return ReadArray();
                }

                if (current == '"')
                {
                    return String(ReadString());
                }

                if (current == 't' || current == 'f')
                {
                    return FromBoolean(ReadBoolean());
                }

                if (current == 'n')
                {
                    ReadLiteral("null");
                    return Null();
                }

                return FromNumber(ReadNumber());
            }

            public void SkipWhitespace()
            {
                while (!IsEnd && char.IsWhiteSpace(_text[_index]))
                {
                    _index++;
                }
            }

            private JsonValue ReadObject()
            {
                Expect('{');
                var value = Object();
                SkipWhitespace();
                if (Peek('}'))
                {
                    _index++;
                    return value;
                }

                while (true)
                {
                    SkipWhitespace();
                    var name = ReadString();
                    SkipWhitespace();
                    Expect(':');
                    value.Set(name, ReadValue());
                    SkipWhitespace();
                    if (Peek('}'))
                    {
                        _index++;
                        return value;
                    }

                    Expect(',');
                }
            }

            private JsonValue ReadArray()
            {
                Expect('[');
                var value = Array();
                SkipWhitespace();
                if (Peek(']'))
                {
                    _index++;
                    return value;
                }

                while (true)
                {
                    value.Add(ReadValue());
                    SkipWhitespace();
                    if (Peek(']'))
                    {
                        _index++;
                        return value;
                    }

                    Expect(',');
                }
            }

            private string ReadString()
            {
                Expect('"');
                var builder = new StringBuilder();
                while (!IsEnd)
                {
                    var current = _text[_index++];
                    if (current == '"')
                    {
                        return builder.ToString();
                    }

                    if (current != '\\')
                    {
                        builder.Append(current);
                        continue;
                    }

                    if (IsEnd)
                    {
                        throw new FormatException("Обрезанная строка JSON.");
                    }

                    var escaped = _text[_index++];
                    switch (escaped)
                    {
                        case '"':
                        case '\\':
                        case '/':
                            builder.Append(escaped);
                            break;
                        case 'b':
                            builder.Append('\b');
                            break;
                        case 'f':
                            builder.Append('\f');
                            break;
                        case 'n':
                            builder.Append('\n');
                            break;
                        case 'r':
                            builder.Append('\r');
                            break;
                        case 't':
                            builder.Append('\t');
                            break;
                        case 'u':
                            if (_index + 4 > _text.Length)
                            {
                                throw new FormatException("Обрезанный код символа JSON.");
                            }

                            var hex = _text.Substring(_index, 4);
                            _index += 4;
                            builder.Append((char)int.Parse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture));
                            break;
                        default:
                            throw new FormatException("Неизвестная escape-последовательность JSON.");
                    }
                }

                throw new FormatException("Обрезанная строка JSON.");
            }

            private bool ReadBoolean()
            {
                if (Peek('t'))
                {
                    ReadLiteral("true");
                    return true;
                }

                ReadLiteral("false");
                return false;
            }

            private double ReadNumber()
            {
                var start = _index;
                if (Peek('-'))
                {
                    _index++;
                }

                while (!IsEnd && char.IsDigit(_text[_index]))
                {
                    _index++;
                }

                if (Peek('.'))
                {
                    _index++;
                    while (!IsEnd && char.IsDigit(_text[_index]))
                    {
                        _index++;
                    }
                }

                if (!IsEnd && (_text[_index] == 'e' || _text[_index] == 'E'))
                {
                    _index++;
                    if (!IsEnd && (_text[_index] == '+' || _text[_index] == '-'))
                    {
                        _index++;
                    }

                    while (!IsEnd && char.IsDigit(_text[_index]))
                    {
                        _index++;
                    }
                }

                var token = _text.Substring(start, _index - start);
                if (!double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
                {
                    throw new FormatException("Некорректное число JSON.");
                }

                return number;
            }

            private void ReadLiteral(string literal)
            {
                if (_index + literal.Length > _text.Length || _text.Substring(_index, literal.Length) != literal)
                {
                    throw new FormatException("Ожидался литерал JSON.");
                }

                _index += literal.Length;
            }

            private void Expect(char character)
            {
                SkipWhitespace();
                if (IsEnd || _text[_index] != character)
                {
                    throw new FormatException("Ожидался символ " + character + ".");
                }

                _index++;
            }

            private bool Peek(char character)
            {
                return !IsEnd && _text[_index] == character;
            }
        }
    }

    /// <summary>
    /// Вид значения JSON.
    /// </summary>
    public enum JsonKind
    {
        /// <summary>Null.</summary>
        Null,

        /// <summary>Логическое значение.</summary>
        Boolean,

        /// <summary>Число.</summary>
        Number,

        /// <summary>Строка.</summary>
        String,

        /// <summary>Массив.</summary>
        Array,

        /// <summary>Объект.</summary>
        Object
    }
}
