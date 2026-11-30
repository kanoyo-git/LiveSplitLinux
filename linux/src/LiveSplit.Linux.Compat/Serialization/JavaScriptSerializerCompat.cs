using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace System.Web.Script.Serialization
{
    public abstract class JavaScriptConverter
    {
        public abstract IEnumerable<Type> SupportedTypes { get; }
        public abstract object Deserialize(IDictionary<string, object> dictionary, Type type, JavaScriptSerializer serializer);
        public abstract IDictionary<string, object> Serialize(object obj, JavaScriptSerializer serializer);
    }

    public sealed class JavaScriptSerializer
    {
        private readonly List<JavaScriptConverter> _converters = [];
        public int MaxJsonLength { get; set; } = int.MaxValue;
        public int RecursionLimit { get; set; } = 100;

        public void RegisterConverters(IEnumerable<JavaScriptConverter> converters)
        {
            if (converters != null)
            {
                _converters.AddRange(converters);
            }
        }

        public string Serialize(object obj) => JsonSerializer.Serialize(obj);

        public T Deserialize<T>(string input)
        {
            if (string.IsNullOrWhiteSpace(input)) return default;

            if (typeof(T) == typeof(object))
            {
                using var doc = JsonDocument.Parse(input);
                object raw = ConvertElement(doc.RootElement);
                if (raw is IDictionary<string, object> dict)
                {
                    foreach (var conv in _converters)
                    {
                        if (conv.SupportedTypes.Contains(typeof(object)))
                        {
                            object converted = conv.Deserialize(dict, typeof(object), this);
                            if (converted != null) return (T)converted;
                        }
                    }
                }
                return (T)raw;
            }

            return JsonSerializer.Deserialize<T>(input);
        }

        private static object ConvertElement(JsonElement el) => el.ValueKind switch
        {
            JsonValueKind.Object => ConvertObject(el),
            JsonValueKind.Array => ConvertArray(el),
            JsonValueKind.String => el.GetString(),
            JsonValueKind.Number => el.TryGetInt32(out int i) ? i
                                  : el.TryGetInt64(out long l) ? l
                                  : el.TryGetDecimal(out decimal d) ? d
                                  : el.GetDouble(),
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => null
        };

        private static Dictionary<string, object> ConvertObject(JsonElement el)
        {
            var dict = new Dictionary<string, object>(StringComparer.Ordinal);
            foreach (var prop in el.EnumerateObject())
            {
                dict[prop.Name] = ConvertElement(prop.Value);
            }
            return dict;
        }

        private static ArrayList ConvertArray(JsonElement el)
        {
            var list = new ArrayList();
            foreach (var item in el.EnumerateArray())
            {
                list.Add(ConvertElement(item));
            }
            return list;
        }
    }
}
