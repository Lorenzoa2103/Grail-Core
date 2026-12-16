using System.Text;
using System.Text.Json;

namespace GeminiForWindows.Core.Elevated;

/// <summary>
/// Newline-delimited JSON framing with a hard size cap. The helper parses requests with a
/// closed schema: unknown fields, wrong types, oversized payloads, unknown operations and
/// services outside the allowlist are all rejected before anything executes.
/// </summary>
public static class ElevatedHelperProtocol
{
    public const int MaxMessageBytes = 8192;
    public const string PipeNamePrefix = "GeminiForWindows.ElevatedHelper.";

    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    public static string BuildPipeName(string requestId) => PipeNamePrefix + requestId;

    public static byte[] SerializeRequest(ElevatedHelperRequest request) =>
        Encoding.UTF8.GetBytes(JsonSerializer.Serialize(request, JsonOptions) + "\n");

    public static byte[] SerializeResponse(ElevatedHelperResponse response) =>
        Encoding.UTF8.GetBytes(JsonSerializer.Serialize(response, JsonOptions) + "\n");

    public static bool TryParseRequest(string? json, out ElevatedHelperRequest? request, out string error)
    {
        request = null;
        error = string.Empty;
        if (string.IsNullOrWhiteSpace(json) || Encoding.UTF8.GetByteCount(json) > MaxMessageBytes)
        {
            error = "Richiesta vuota o oltre il limite di dimensione.";
            return false;
        }

        try
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            JsonElement root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                error = "Richiesta non valida.";
                return false;
            }

            string? requestId = null;
            string? operation = null;
            string? serviceId = null;
            foreach (JsonProperty property in root.EnumerateObject())
            {
                switch (property.Name)
                {
                    case "request_id" when property.Value.ValueKind == JsonValueKind.String:
                        requestId = property.Value.GetString();
                        break;
                    case "operation" when property.Value.ValueKind == JsonValueKind.String:
                        operation = property.Value.GetString();
                        break;
                    case "service_id" when property.Value.ValueKind is JsonValueKind.String or JsonValueKind.Null:
                        serviceId = property.Value.ValueKind == JsonValueKind.String ? property.Value.GetString() : null;
                        break;
                    default:
                        error = "Campo non consentito nella richiesta.";
                        return false;
                }
            }

            if (!IsValidRequestId(requestId))
            {
                error = "Identificativo richiesta non valido.";
                return false;
            }

            if (!ElevatedHelperCatalog.TryParseOperation(operation, out ElevatedOperation parsed))
            {
                error = "Operazione non presente nella lista chiusa.";
                return false;
            }

            if (ElevatedHelperCatalog.RequiresService(parsed))
            {
                if (!ElevatedHelperCatalog.TryGetService(serviceId, out _))
                {
                    error = "Servizio non presente nella lista chiusa.";
                    return false;
                }
            }
            else if (!string.IsNullOrWhiteSpace(serviceId))
            {
                error = "Questa operazione non accetta un servizio.";
                return false;
            }

            request = new ElevatedHelperRequest(requestId!, parsed.ToString(), serviceId?.Trim().ToLowerInvariant());
            return true;
        }
        catch (JsonException)
        {
            error = "JSON non valido.";
            return false;
        }
    }

    public static bool TryParseResponse(string? json, string expectedRequestId, out ElevatedHelperResponse? response)
    {
        response = null;
        if (string.IsNullOrWhiteSpace(json) || Encoding.UTF8.GetByteCount(json) > MaxMessageBytes)
        {
            return false;
        }

        try
        {
            response = JsonSerializer.Deserialize<ElevatedHelperResponse>(json, JsonOptions);
            return response is not null &&
                   string.Equals(response.RequestId, expectedRequestId, StringComparison.Ordinal) &&
                   response.Message.Length <= 512;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    public static bool IsValidRequestId(string? value) =>
        !string.IsNullOrWhiteSpace(value) &&
        value.Length is >= 16 and <= 64 &&
        value.All(c => char.IsAsciiLetterOrDigit(c) || c == '-');
}
