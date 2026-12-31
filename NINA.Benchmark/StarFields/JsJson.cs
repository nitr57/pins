#region "copyright"

/*
    Copyright © 2026 Nico Trost <nico.trost57@gmail.com> and the PI.N.S. contributors

    This file is part of PI 'N' Stars.

    This Source Code Form is subject to the terms of the Mozilla Public
    License, v. 2.0. If a copy of the MPL was not distributed with this
    file, You can obtain one at http://mozilla.org/MPL/2.0/.
*/

#endregion "copyright"

using System.Collections;
using System.Text;

namespace NINA.Benchmark.StarFields {

    /// <summary>An ordered JSON object: keys are written in insertion order, as JSON.stringify does.</summary>
    internal sealed class JsonFields : List<KeyValuePair<string, object?>> {

        public void Add(string key, object? value) {
            Add(new KeyValuePair<string, object?>(key, value));
        }
    }

    /// <summary>
    /// Serialises <see cref="JsonFields"/>, sequences, strings, numbers, booleans and null like JSON.stringify without
    /// indentation, so the sidecars match the JavaScript generator byte for byte.
    /// </summary>
    internal static class JsJson {

        public static string Serialize(object? value) {
            var text = new StringBuilder();
            Write(text, value);

            return text.ToString();
        }

        private static void Write(StringBuilder text, object? value) {
            switch (value) {
                case null:
                    text.Append("null");
                    break;

                case string s:
                    WriteString(text, s);
                    break;

                case bool b:
                    text.Append(b ? "true" : "false");
                    break;

                case double d:
                    text.Append(double.IsFinite(d) ? JsMath.ToJsString(d) : "null");
                    break;

                case int or uint or long:
                    text.Append(JsMath.ToJsString(Convert.ToDouble(value, System.Globalization.CultureInfo.InvariantCulture)));
                    break;

                case JsonFields fields:
                    text.Append('{');

                    for (var i = 0; i < fields.Count; i++) {
                        if (i > 0) {
                            text.Append(',');
                        }

                        WriteString(text, fields[i].Key);
                        text.Append(':');
                        Write(text, fields[i].Value);
                    }

                    text.Append('}');
                    break;

                case IEnumerable items:
                    text.Append('[');

                    var first = true;

                    foreach (var item in items) {
                        if (!first) {
                            text.Append(',');
                        }

                        Write(text, item);
                        first = false;
                    }

                    text.Append(']');
                    break;

                default:
                    throw new ArgumentException($"No JSON form for {value.GetType()}.", nameof(value));
            }
        }

        private static void WriteString(StringBuilder text, string s) {
            text.Append('"');

            foreach (var c in s) {
                switch (c) {
                    case '"':
                        text.Append("\\\"");
                        break;

                    case '\\':
                        text.Append("\\\\");
                        break;

                    case '\b':
                        text.Append("\\b");
                        break;

                    case '\f':
                        text.Append("\\f");
                        break;

                    case '\n':
                        text.Append("\\n");
                        break;

                    case '\r':
                        text.Append("\\r");
                        break;

                    case '\t':
                        text.Append("\\t");
                        break;

                    case < ' ':
                        text.Append("\\u").Append(((int)c).ToString("x4", System.Globalization.CultureInfo.InvariantCulture));
                        break;

                    default:
                        text.Append(c);
                        break;
                }
            }

            text.Append('"');
        }
    }
}
