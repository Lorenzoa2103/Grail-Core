using System.Text.Json;
using Grail.Core.Gemini;
using Grail.Core.Tools;

namespace Grail.Core.Voice;

public sealed record LiveServerMessage(
    bool IsSetupComplete,
    bool IsTurnComplete,
    bool IsInterrupted,
    IReadOnlyList<byte[]> AudioChunks,
    IReadOnlyList<string> TextParts,
    IReadOnlyList<GeminiFunctionCall> ToolCalls);

/// <summary>
/// Serialization and parsing for Gemini Live API (BidiGenerateContent) JSON frames.
/// </summary>
public static class GeminiLiveProtocol
{
    public static readonly Uri LiveEndpoint =
        new("wss://generativelanguage.googleapis.com/ws/google.ai.generativelanguage.v1beta.GenerativeService.BidiGenerateContent");

    private static readonly JsonElement EmptyArguments = ParseEmptyObject();

    public static string BuildSetupMessage(string model, IReadOnlyList<ToolDefinition>? tools = null)
    {
        string normalizedModel = model.StartsWith("models/", StringComparison.Ordinal)
            ? model
            : $"models/{model}";

        var setup = new Dictionary<string, object>
        {
            ["model"] = normalizedModel,
            ["generationConfig"] = new
            {
                responseModalities = new[] { "AUDIO" }
            },
            ["systemInstruction"] = new
            {
                parts = new[]
                {
                    new
                    {
                        text = "Sei Grail, assistente personale sul PC dell'utente. Rispondi in italiano, breve e naturale, come in una conversazione in cuffia. Usa gli strumenti disponibili quando l'utente chiede un'azione sul PC; non inventare esiti."
                    }
                }
            },
            ["inputAudioTranscription"] = new { },
            ["outputAudioTranscription"] = new { }
        };

        if (tools is { Count: > 0 })
        {
            setup["tools"] = new[]
            {
                new
                {
                    functionDeclarations = tools.Select(t => new
                    {
                        name = t.Name,
                        description = t.Description,
                        parameters = t.ParametersSchema
                    }).ToArray()
                }
            };
        }

        return JsonSerializer.Serialize(new { setup });
    }

    public static string BuildAudioChunkMessage(ReadOnlySpan<byte> pcm16kChunk)
    {
        string base64 = Convert.ToBase64String(pcm16kChunk);
        var payload = new
        {
            realtimeInput = new
            {
                audio = new
                {
                    mimeType = VoiceAudioFormat.InputMimeType,
                    data = base64
                }
            }
        };

        return JsonSerializer.Serialize(payload);
    }

    public static string BuildToolResponseMessage(IReadOnlyList<GeminiFunctionResult> results)
    {
        var payload = new
        {
            toolResponse = new
            {
                functionResponses = results.Select(r => new
                {
                    id = r.CallId,
                    name = r.Name,
                    response = new { output = r.Result }
                }).ToArray()
            }
        };

        return JsonSerializer.Serialize(payload);
    }

    public static LiveServerMessage ParseServerMessage(string json)
    {
        using var doc = JsonDocument.Parse(json);
        JsonElement root = doc.RootElement;

        bool isSetupComplete = root.TryGetProperty("setupComplete", out _);
        bool isTurnComplete = false;
        bool isInterrupted = false;
        var audioChunks = new List<byte[]>();
        var textParts = new List<string>();
        var toolCalls = new List<GeminiFunctionCall>();

        if (root.TryGetProperty("serverContent", out JsonElement serverContent) &&
            serverContent.ValueKind == JsonValueKind.Object)
        {
            isTurnComplete = serverContent.TryGetProperty("turnComplete", out JsonElement tc) &&
                             tc.ValueKind == JsonValueKind.True;
            isInterrupted = serverContent.TryGetProperty("interrupted", out JsonElement intr) &&
                            intr.ValueKind == JsonValueKind.True;

            if (serverContent.TryGetProperty("modelTurn", out JsonElement modelTurn) &&
                modelTurn.ValueKind == JsonValueKind.Object &&
                modelTurn.TryGetProperty("parts", out JsonElement parts) &&
                parts.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement part in parts.EnumerateArray())
                {
                    if (part.ValueKind != JsonValueKind.Object)
                    {
                        continue;
                    }

                    if (part.TryGetProperty("text", out JsonElement textProp) &&
                        textProp.ValueKind == JsonValueKind.String)
                    {
                        string? text = textProp.GetString();
                        if (!string.IsNullOrWhiteSpace(text))
                        {
                            textParts.Add(text.Trim());
                        }
                    }

                    if (part.TryGetProperty("inlineData", out JsonElement inlineData) &&
                        inlineData.ValueKind == JsonValueKind.Object &&
                        inlineData.TryGetProperty("mimeType", out JsonElement mimeProp) &&
                        mimeProp.ValueKind == JsonValueKind.String &&
                        mimeProp.GetString()?.StartsWith("audio/pcm", StringComparison.OrdinalIgnoreCase) == true &&
                        inlineData.TryGetProperty("data", out JsonElement dataProp) &&
                        dataProp.ValueKind == JsonValueKind.String)
                    {
                        string? base64 = dataProp.GetString();
                        if (!string.IsNullOrWhiteSpace(base64))
                        {
                            try
                            {
                                audioChunks.Add(Convert.FromBase64String(base64));
                            }
                            catch (FormatException)
                            {
                                // Skip malformed base64 chunk.
                            }
                        }
                    }
                }
            }

            if (serverContent.TryGetProperty("inputTranscription", out JsonElement inTrans) &&
                inTrans.ValueKind == JsonValueKind.Object &&
                inTrans.TryGetProperty("text", out JsonElement inTransText) &&
                inTransText.ValueKind == JsonValueKind.String)
            {
                string? it = inTransText.GetString();
                if (!string.IsNullOrWhiteSpace(it))
                {
                    textParts.Add(it.Trim());
                }
            }

            if (serverContent.TryGetProperty("outputTranscription", out JsonElement outTrans) &&
                outTrans.ValueKind == JsonValueKind.Object &&
                outTrans.TryGetProperty("text", out JsonElement transText) &&
                transText.ValueKind == JsonValueKind.String)
            {
                string? t = transText.GetString();
                if (!string.IsNullOrWhiteSpace(t))
                {
                    textParts.Add(t.Trim());
                }
            }
        }

        if (root.TryGetProperty("toolCall", out JsonElement toolCall) &&
            toolCall.ValueKind == JsonValueKind.Object &&
            toolCall.TryGetProperty("functionCalls", out JsonElement functionCalls) &&
            functionCalls.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement call in functionCalls.EnumerateArray())
            {
                if (call.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                if (!call.TryGetProperty("name", out JsonElement nameProp) ||
                    nameProp.ValueKind != JsonValueKind.String)
                {
                    continue;
                }

                string? name = nameProp.GetString();
                if (string.IsNullOrWhiteSpace(name))
                {
                    continue;
                }

                string callId = call.TryGetProperty("id", out JsonElement idProp) &&
                                idProp.ValueKind == JsonValueKind.String &&
                                !string.IsNullOrWhiteSpace(idProp.GetString())
                    ? idProp.GetString()!
                    : Guid.NewGuid().ToString("N");

                JsonElement args = call.TryGetProperty("args", out JsonElement argsProp)
                    ? argsProp.Clone()
                    : EmptyArguments;

                toolCalls.Add(new GeminiFunctionCall(callId, name.Trim(), args));
            }
        }

        return new LiveServerMessage(isSetupComplete, isTurnComplete, isInterrupted, audioChunks, textParts, toolCalls);
    }

    private static JsonElement ParseEmptyObject()
    {
        using JsonDocument doc = JsonDocument.Parse("{}");
        return doc.RootElement.Clone();
    }
}

