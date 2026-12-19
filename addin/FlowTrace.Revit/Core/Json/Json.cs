using System;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FlowTrace.Core.Json
{
    /// <summary>
    /// One place for JSON settings so config files, preview files and decision files stay in sync.
    /// Uses System.Text.Json (in box on .NET 8, NuGet on .NET Framework 4.8).
    /// </summary>
    public static class Json
    {
        public static readonly JsonSerializerOptions Options = CreateOptions();

        private static JsonSerializerOptions CreateOptions()
        {
            JsonSerializerOptions options = new JsonSerializerOptions
            {
                WriteIndented = true,
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                PropertyNameCaseInsensitive = true,
                ReadCommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true,
                DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
                NumberHandling = JsonNumberHandling.AllowReadingFromString,
                IncludeFields = true
            };
            options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, true));
            return options;
        }

        public static T Read<T>(string json)
        {
            if (string.IsNullOrWhiteSpace(json))
            {
                return default(T);
            }
            return JsonSerializer.Deserialize<T>(json, Options);
        }

        public static T ReadFile<T>(string path)
        {
            return Read<T>(File.ReadAllText(path, Encoding.UTF8));
        }

        public static string Write(object value)
        {
            return JsonSerializer.Serialize(value, value == null ? typeof(object) : value.GetType(), Options);
        }

        public static void WriteFile(string path, object value)
        {
            string folder = Path.GetDirectoryName(path);
            if (!string.IsNullOrWhiteSpace(folder) && !Directory.Exists(folder))
            {
                Directory.CreateDirectory(folder);
            }
            File.WriteAllText(path, Write(value), new UTF8Encoding(false));
        }
    }
}
