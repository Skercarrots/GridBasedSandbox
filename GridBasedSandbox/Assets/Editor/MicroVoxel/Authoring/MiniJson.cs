using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

// ─────────────────────────────────────────────────────────────────────────────
//  MiniJson — Zero-dependency, strict RFC-8259 JSON parser, serializer, and
//  unknown-key validator for Micro-Voxel declarative recipes & build reports.
//
//  Unlike UnityEngine.JsonUtility:
//   • Supports arbitrary string-keyed maps (named color palettes).
//   • Supports polymorphic op arrays without flat union structs.
//   • Reports exact line:column syntax errors and rejects duplicate keys.
//   • Tracks read object properties via JsonObjectReader so misspelled keys
//     produce explicit path-based validation errors instead of silent defaults.
// ─────────────────────────────────────────────────────────────────────────────

namespace MicroVoxelAuthoring
{
    public enum JsonKind
    {
        Null,
        Bool,
        Number,
        String,
        Array,
        Object
    }

    public sealed class JsonValue
    {
        public JsonKind Kind { get; }
        public bool BoolValue { get; }
        public double NumberValue { get; }
        public string StringValue { get; }
        public List<JsonValue> ArrayValue { get; }
        public Dictionary<string, JsonValue> ObjectValue { get; }

        public static readonly JsonValue Null = new JsonValue(JsonKind.Null);

        private JsonValue(JsonKind kind) => Kind = kind;
        public JsonValue(bool b) { Kind = JsonKind.Bool; BoolValue = b; }
        public JsonValue(double n) { Kind = JsonKind.Number; NumberValue = n; }
        public JsonValue(string s) { Kind = s == null ? JsonKind.Null : JsonKind.String; StringValue = s; }
        public JsonValue(List<JsonValue> a) { Kind = JsonKind.Array; ArrayValue = a ?? new List<JsonValue>(); }
        public JsonValue(Dictionary<string, JsonValue> o) { Kind = JsonKind.Object; ObjectValue = o ?? new Dictionary<string, JsonValue>(StringComparer.Ordinal); }

        public bool IsNull   => Kind == JsonKind.Null;
        public bool IsBool   => Kind == JsonKind.Bool;
        public bool IsNumber => Kind == JsonKind.Number;
        public bool IsString => Kind == JsonKind.String;
        public bool IsArray  => Kind == JsonKind.Array;
        public bool IsObject => Kind == JsonKind.Object;
    }

    /// <summary>
    /// Strict object reader that tracks every key accessed so unknown/misspelled
    /// JSON fields can be flagged with exact path diagnostics.
    /// </summary>
    public sealed class JsonObjectReader
    {
        private readonly Dictionary<string, JsonValue> _obj;
        private readonly string _path;
        private readonly List<string> _errors;
        private readonly HashSet<string> _consumed = new HashSet<string>(StringComparer.Ordinal);

        public JsonObjectReader(Dictionary<string, JsonValue> obj, string path, List<string> errors)
        {
            _obj    = obj ?? new Dictionary<string, JsonValue>(StringComparer.Ordinal);
            _path   = string.IsNullOrEmpty(path) ? "$" : path;
            _errors = errors;
        }

        public bool HasKey(string key) => _obj.ContainsKey(key);

        public bool TryGetRaw(string key, out JsonValue val)
        {
            _consumed.Add(key);
            return _obj.TryGetValue(key, out val);
        }

        public void AllowKey(string key) => _consumed.Add(key);

        public string GetString(string key, string defaultValue = null, bool required = false)
        {
            _consumed.Add(key);
            if (!_obj.TryGetValue(key, out JsonValue v))
            {
                if (required) _errors.Add($"{_path}.{key}: Missing required string field.");
                return defaultValue;
            }
            if (v.IsNull)
            {
                if (required) _errors.Add($"{_path}.{key}: Expected string, got null.");
                return defaultValue;
            }
            if (!v.IsString)
            {
                _errors.Add($"{_path}.{key}: Expected string, got {v.Kind}.");
                return defaultValue;
            }
            return v.StringValue;
        }

        public bool GetBool(string key, bool defaultValue = false, bool required = false)
        {
            _consumed.Add(key);
            if (!_obj.TryGetValue(key, out JsonValue v))
            {
                if (required) _errors.Add($"{_path}.{key}: Missing required boolean field.");
                return defaultValue;
            }
            if (!v.IsBool)
            {
                _errors.Add($"{_path}.{key}: Expected boolean, got {v.Kind}.");
                return defaultValue;
            }
            return v.BoolValue;
        }

        public int GetInt(string key, int defaultValue = 0, bool required = false)
        {
            _consumed.Add(key);
            if (!_obj.TryGetValue(key, out JsonValue v))
            {
                if (required) _errors.Add($"{_path}.{key}: Missing required integer field.");
                return defaultValue;
            }
            if (!v.IsNumber || Math.Abs(v.NumberValue - Math.Round(v.NumberValue)) > 1e-6)
            {
                _errors.Add($"{_path}.{key}: Expected integer, got {v.Kind}.");
                return defaultValue;
            }
            return (int)Math.Round(v.NumberValue);
        }

        public float GetFloat(string key, float defaultValue = 0f, bool required = false)
        {
            _consumed.Add(key);
            if (!_obj.TryGetValue(key, out JsonValue v))
            {
                if (required) _errors.Add($"{_path}.{key}: Missing required number field.");
                return defaultValue;
            }
            if (!v.IsNumber)
            {
                _errors.Add($"{_path}.{key}: Expected number, got {v.Kind}.");
                return defaultValue;
            }
            return (float)v.NumberValue;
        }

        public Dictionary<string, JsonValue> GetObject(string key, bool required = false)
        {
            _consumed.Add(key);
            if (!_obj.TryGetValue(key, out JsonValue v))
            {
                if (required) _errors.Add($"{_path}.{key}: Missing required object field.");
                return null;
            }
            if (v.IsNull)
            {
                if (required) _errors.Add($"{_path}.{key}: Expected object, got null.");
                return null;
            }
            if (!v.IsObject)
            {
                _errors.Add($"{_path}.{key}: Expected object, got {v.Kind}.");
                return null;
            }
            return v.ObjectValue;
        }

        public List<JsonValue> GetArray(string key, bool required = false)
        {
            _consumed.Add(key);
            if (!_obj.TryGetValue(key, out JsonValue v))
            {
                if (required) _errors.Add($"{_path}.{key}: Missing required array field.");
                return null;
            }
            if (v.IsNull)
            {
                if (required) _errors.Add($"{_path}.{key}: Expected array, got null.");
                return null;
            }
            if (!v.IsArray)
            {
                _errors.Add($"{_path}.{key}: Expected array, got {v.Kind}.");
                return null;
            }
            return v.ArrayValue;
        }

        public void ValidateNoUnknownKeys()
        {
            foreach (var kvp in _obj)
            {
                if (!_consumed.Contains(kvp.Key))
                    _errors.Add($"{_path}.{kvp.Key}: Unknown property '{kvp.Key}'.");
            }
        }
    }

    public static class MiniJson
    {
        public static bool TryParse(string text, out JsonValue root, out string error)
        {
            root  = null;
            error = null;
            if (text == null)
            {
                error = "Input JSON is null.";
                return false;
            }

            var parser = new Parser(text);
            try
            {
                root = parser.ParseRoot();
                return true;
            }
            catch (FormatException ex)
            {
                error = ex.Message;
                return false;
            }
        }

        public static string Serialize(JsonValue value, bool indented = true)
        {
            var sb = new StringBuilder(512);
            WriteValue(value ?? JsonValue.Null, sb, indented, 0);
            return sb.ToString();
        }

        // ── Serializer Helpers ───────────────────────────────────────────────

        private static void WriteValue(JsonValue v, StringBuilder sb, bool indented, int depth)
        {
            switch (v.Kind)
            {
                case JsonKind.Null:
                    sb.Append("null");
                    break;
                case JsonKind.Bool:
                    sb.Append(v.BoolValue ? "true" : "false");
                    break;
                case JsonKind.Number:
                    if (double.IsNaN(v.NumberValue) || double.IsInfinity(v.NumberValue))
                        sb.Append("0");
                    else if (Math.Abs(v.NumberValue - Math.Truncate(v.NumberValue)) < 1e-12 &&
                             v.NumberValue >= long.MinValue && v.NumberValue <= long.MaxValue)
                        sb.Append(((long)v.NumberValue).ToString(CultureInfo.InvariantCulture));
                    else
                        sb.Append(v.NumberValue.ToString("0.######", CultureInfo.InvariantCulture));
                    break;
                case JsonKind.String:
                    WriteEscapedString(v.StringValue, sb);
                    break;
                case JsonKind.Array:
                    WriteArray(v.ArrayValue, sb, indented, depth);
                    break;
                case JsonKind.Object:
                    WriteObject(v.ObjectValue, sb, indented, depth);
                    break;
            }
        }

        private static void WriteArray(List<JsonValue> arr, StringBuilder sb, bool indented, int depth)
        {
            if (arr.Count == 0) { sb.Append("[]"); return; }

            // Compact one-line arrays when all elements are primitives (e.g., [1, 2, 3])
            bool allPrimitive = arr.Count <= 8;
            if (allPrimitive)
            {
                for (int i = 0; i < arr.Count; i++)
                {
                    if (arr[i].IsArray || arr[i].IsObject) { allPrimitive = false; break; }
                }
            }

            sb.Append('[');
            for (int i = 0; i < arr.Count; i++)
            {
                if (i > 0) sb.Append(allPrimitive ? ", " : ",");
                if (!allPrimitive && indented)
                {
                    sb.Append('\n');
                    AppendIndent(sb, depth + 1);
                }
                WriteValue(arr[i], sb, indented, depth + 1);
            }
            if (!allPrimitive && indented)
            {
                sb.Append('\n');
                AppendIndent(sb, depth);
            }
            sb.Append(']');
        }

        private static void WriteObject(Dictionary<string, JsonValue> obj, StringBuilder sb, bool indented, int depth)
        {
            if (obj.Count == 0) { sb.Append("{}"); return; }
            sb.Append('{');
            int idx = 0;
            foreach (var kvp in obj)
            {
                if (idx++ > 0) sb.Append(',');
                if (indented)
                {
                    sb.Append('\n');
                    AppendIndent(sb, depth + 1);
                }
                WriteEscapedString(kvp.Key, sb);
                sb.Append(indented ? ": " : ":");
                WriteValue(kvp.Value ?? JsonValue.Null, sb, indented, depth + 1);
            }
            if (indented)
            {
                sb.Append('\n');
                AppendIndent(sb, depth);
            }
            sb.Append('}');
        }

        private static void AppendIndent(StringBuilder sb, int depth)
        {
            for (int i = 0; i < depth; i++) sb.Append("  ");
        }

        private static void WriteEscapedString(string s, StringBuilder sb)
        {
            sb.Append('"');
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                switch (c)
                {
                    case '"':  sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\b': sb.Append("\\b");  break;
                    case '\f': sb.Append("\\f");  break;
                    case '\n': sb.Append("\\n");  break;
                    case '\r': sb.Append("\\r");  break;
                    case '\t': sb.Append("\\t");  break;
                    default:
                        if (c < 0x20)
                            sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        else
                            sb.Append(c);
                        break;
                }
            }
            sb.Append('"');
        }

        // ── Recursive-Descent Strict Parser ──────────────────────────────────

        private sealed class Parser
        {
            private readonly string _s;
            private int _pos;
            private int _line = 1;
            private int _col  = 1;

            public Parser(string s)
            {
                _s = s;
                // Skip UTF-8 BOM if present
                if (_s.Length > 0 && _s[0] == '\uFEFF') _pos = 1;
            }

            public JsonValue ParseRoot()
            {
                SkipWhitespace();
                JsonValue val = ParseValue();
                SkipWhitespace();
                if (_pos < _s.Length)
                    throw Error($"Unexpected trailing character '{_s[_pos]}'");
                return val;
            }

            private JsonValue ParseValue()
            {
                SkipWhitespace();
                if (_pos >= _s.Length) throw Error("Unexpected end of JSON input");

                char c = _s[_pos];
                return c switch
                {
                    '{' => ParseObject(),
                    '[' => ParseArray(),
                    '"' => new JsonValue(ParseString()),
                    't' => ParseLiteral("true", new JsonValue(true)),
                    'f' => ParseLiteral("false", new JsonValue(false)),
                    'n' => ParseLiteral("null", JsonValue.Null),
                    _ when c == '-' || (c >= '0' && c <= '9') => ParseNumber(),
                    _ => throw Error($"Unexpected token '{c}'")
                };
            }

            private JsonValue ParseObject()
            {
                Advance(); // '{'
                SkipWhitespace();
                var dict = new Dictionary<string, JsonValue>(StringComparer.Ordinal);

                if (_pos < _s.Length && _s[_pos] == '}')
                {
                    Advance();
                    return new JsonValue(dict);
                }

                while (true)
                {
                    SkipWhitespace();
                    if (_pos >= _s.Length || _s[_pos] != '"')
                        throw Error("Expected string property name in object");

                    string key = ParseString();
                    if (dict.ContainsKey(key))
                        throw Error($"Duplicate property key '{key}'");

                    SkipWhitespace();
                    if (_pos >= _s.Length || _s[_pos] != ':')
                        throw Error($"Expected ':' after property '{key}'");
                    Advance();

                    dict[key] = ParseValue();
                    SkipWhitespace();

                    if (_pos >= _s.Length) throw Error("Unterminated object");
                    if (_s[_pos] == '}') { Advance(); break; }
                    if (_s[_pos] == ',') { Advance(); continue; }
                    throw Error($"Expected ',' or '}}' in object, got '{_s[_pos]}'");
                }

                return new JsonValue(dict);
            }

            private JsonValue ParseArray()
            {
                Advance(); // '['
                SkipWhitespace();
                var list = new List<JsonValue>();

                if (_pos < _s.Length && _s[_pos] == ']')
                {
                    Advance();
                    return new JsonValue(list);
                }

                while (true)
                {
                    list.Add(ParseValue());
                    SkipWhitespace();

                    if (_pos >= _s.Length) throw Error("Unterminated array");
                    if (_s[_pos] == ']') { Advance(); break; }
                    if (_s[_pos] == ',') { Advance(); continue; }
                    throw Error($"Expected ',' or ']' in array, got '{_s[_pos]}'");
                }

                return new JsonValue(list);
            }

            private string ParseString()
            {
                Advance(); // '"'
                var sb = new StringBuilder();
                while (_pos < _s.Length)
                {
                    char c = Advance();
                    if (c == '"') return sb.ToString();
                    if (c < 0x20) throw Error("Unescaped control character in string");
                    if (c == '\\')
                    {
                        if (_pos >= _s.Length) throw Error("Unterminated escape sequence");
                        char esc = Advance();
                        switch (esc)
                        {
                            case '"':  sb.Append('"');  break;
                            case '\\': sb.Append('\\'); break;
                            case '/':  sb.Append('/');  break;
                            case 'b':  sb.Append('\b'); break;
                            case 'f':  sb.Append('\f'); break;
                            case 'n':  sb.Append('\n'); break;
                            case 'r':  sb.Append('\r'); break;
                            case 't':  sb.Append('\t'); break;
                            case 'u':
                                if (_pos + 4 > _s.Length) throw Error("Incomplete \\u escape");
                                string hex = _s.Substring(_pos, 4);
                                if (!int.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int cp))
                                    throw Error($"Invalid \\u escape '\\u{hex}'");
                                for (int i = 0; i < 4; i++) Advance();
                                sb.Append((char)cp);
                                break;
                            default:
                                throw Error($"Invalid escape character '\\{esc}'");
                        }
                    }
                    else
                    {
                        sb.Append(c);
                    }
                }
                throw Error("Unterminated string literal");
            }

            private JsonValue ParseNumber()
            {
                int start = _pos;
                if (_s[_pos] == '-') Advance();
                if (_pos >= _s.Length || _s[_pos] < '0' || _s[_pos] > '9')
                    throw Error("Invalid number");

                if (_s[_pos] == '0')
                {
                    Advance();
                }
                else
                {
                    while (_pos < _s.Length && _s[_pos] >= '0' && _s[_pos] <= '9') Advance();
                }

                if (_pos < _s.Length && _s[_pos] == '.')
                {
                    Advance();
                    if (_pos >= _s.Length || _s[_pos] < '0' || _s[_pos] > '9')
                        throw Error("Expected digit after decimal point");
                    while (_pos < _s.Length && _s[_pos] >= '0' && _s[_pos] <= '9') Advance();
                }

                if (_pos < _s.Length && (_s[_pos] == 'e' || _s[_pos] == 'E'))
                {
                    Advance();
                    if (_pos < _s.Length && (_s[_pos] == '+' || _s[_pos] == '-')) Advance();
                    if (_pos >= _s.Length || _s[_pos] < '0' || _s[_pos] > '9')
                        throw Error("Expected digit in exponent");
                    while (_pos < _s.Length && _s[_pos] >= '0' && _s[_pos] <= '9') Advance();
                }

                string raw = _s.Substring(start, _pos - start);
                if (!double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out double num))
                    throw Error($"Failed to parse number '{raw}'");
                return new JsonValue(num);
            }

            private JsonValue ParseLiteral(string literal, JsonValue result)
            {
                for (int i = 0; i < literal.Length; i++)
                {
                    if (_pos >= _s.Length || _s[_pos] != literal[i])
                        throw Error($"Expected '{literal}'");
                    Advance();
                }
                return result;
            }

            private void SkipWhitespace()
            {
                while (_pos < _s.Length)
                {
                    char c = _s[_pos];
                    if (c == ' ' || c == '\t' || c == '\r' || c == '\n') Advance();
                    else break;
                }
            }

            private char Advance()
            {
                char c = _s[_pos++];
                if (c == '\n') { _line++; _col = 1; }
                else _col++;
                return c;
            }

            private FormatException Error(string msg) => new FormatException($"JSON syntax error at line {_line}, col {_col}: {msg}");
        }
    }
}
