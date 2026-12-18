using System.Text.Json;

namespace Niobium.Messaging.Dapr
{
    internal static class DaprJson
    {
        internal static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
        {
            AllowDuplicateProperties = false,
            PropertyNameCaseInsensitive = false,
            RespectNullableAnnotations = true,
            RespectRequiredConstructorParameters = true
        };
    }
}
