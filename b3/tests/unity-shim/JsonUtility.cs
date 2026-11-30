using System.Text.Json;

namespace UnityEngine
{
    // Replaces only Unity's JSON API for local SDK verification.
    public static class JsonUtility
    {
        private static readonly JsonSerializerOptions Options = new JsonSerializerOptions { IncludeFields = true };
        public static T? FromJson<T>(string json) where T : class => JsonSerializer.Deserialize<T>(json, Options);
    }
}
