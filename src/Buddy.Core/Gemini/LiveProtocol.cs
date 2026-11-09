using System.Buffers;
using System.Globalization;
using System.Net.WebSockets;
using System.Text.Json;

namespace Buddy.Core.Gemini;

/// <summary>
/// Builds client messages for the Gemini Live WebSocket API (BidiGenerateContent, v1beta).
/// Reference: https://ai.google.dev/api/live
/// </summary>
public static class LiveMessageWriter
{
    public static byte[] Setup(LiveSessionConfig config)
    {
        return Write(w =>
        {
            w.WriteStartObject("setup");
            w.WriteString("model", config.Model.StartsWith("models/", StringComparison.Ordinal) ? config.Model : "models/" + config.Model);

            w.WriteStartObject("generationConfig");
            w.WriteStartArray("responseModalities");
            w.WriteStringValue("AUDIO");
            w.WriteEndArray();
            w.WriteStartObject("speechConfig");
            w.WriteStartObject("voiceConfig");
            w.WriteStartObject("prebuiltVoiceConfig");
            w.WriteString("voiceName", config.Voice);
            w.WriteEndObject();
            w.WriteEndObject();
            w.WriteEndObject();
            w.WriteEndObject();

            w.WriteStartObject("systemInstruction");
            w.WriteStartArray("parts");
            w.WriteStartObject();
            w.WriteString("text", config.SystemInstruction);
            w.WriteEndObject();
            w.WriteEndArray();
            w.WriteEndObject();

            if (!string.IsNullOrEmpty(config.ToolsJson))
            {
                w.WritePropertyName("tools");
                using var doc = JsonDocument.Parse(config.ToolsJson);
                doc.RootElement.WriteTo(w);
            }

            w.WriteStartObject("realtimeInputConfig");
            w.WriteStartObject("automaticActivityDetection");
            w.WriteBoolean("disabled", config.ManualActivity);
            if (!config.ManualActivity)
            {
                w.WriteString("endOfSpeechSensitivity", "END_SENSITIVITY_LOW");
                w.WriteNumber("silenceDurationMs", 700);
                w.WriteNumber("prefixPaddingMs", 200);
            }
            w.WriteEndObject();
            w.WriteString("activityHandling", "START_OF_ACTIVITY_INTERRUPTS");
            // Screen frames may arrive just before a push-to-talk turn or a typed message; include them in the turn.
            if (config.TurnIncludesAllInput) w.WriteString("turnCoverage", "TURN_INCLUDES_ALL_INPUT");
            w.WriteEndObject();

            w.WriteStartObject("inputAudioTranscription");
            w.WriteEndObject();
            w.WriteStartObject("outputAudioTranscription");
            w.WriteEndObject();

            w.WriteStartObject("sessionResumption");
            if (config.ResumptionHandle is { Length: > 0 } handle) w.WriteString("handle", handle);
            w.WriteEndObject();

            w.WriteStartObject("contextWindowCompression");
            w.WriteStartObject("slidingWindow");
            w.WriteEndObject();
            w.WriteEndObject();

            w.WriteEndObject();
        });
    }

    public static byte[] Audio(ReadOnlyMemory<byte> pcm16k) => Write(w =>
    {
        w.WriteStartObject("realtimeInput");
        w.WriteStartObject("audio");
        w.WriteBase64String("data", pcm16k.Span);
        w.WriteString("mimeType", "audio/pcm;rate=16000");
        w.WriteEndObject();
        w.WriteEndObject();
    });

    public static byte[] Video(ReadOnlyMemory<byte> image, string mimeType) => Write(w =>
    {
        w.WriteStartObject("realtimeInput");
        w.WriteStartObject("video");
        w.WriteBase64String("data", image.Span);
        w.WriteString("mimeType", mimeType);
        w.WriteEndObject();
        w.WriteEndObject();
    });

    public static byte[] TextWithImage(string text, ReadOnlyMemory<byte> image, string mimeType) => Write(w =>
    {
        w.WriteStartObject("clientContent");
        w.WriteStartArray("turns");
        w.WriteStartObject();
        w.WriteString("role", "user");
        w.WriteStartArray("parts");
        w.WriteStartObject();
        w.WriteStartObject("inlineData");
        w.WriteString("mimeType", mimeType);
        w.WriteBase64String("data", image.Span);
        w.WriteEndObject();
        w.WriteEndObject();
        w.WriteStartObject();
        w.WriteString("text", text);
        w.WriteEndObject();
        w.WriteEndArray();
        w.WriteEndObject();
        w.WriteEndArray();
        w.WriteBoolean("turnComplete", true);
        w.WriteEndObject();
    });

    public static byte[] ActivityStart() => RealtimeMarker("activityStart");
    public static byte[] ActivityEnd() => RealtimeMarker("activityEnd");

    public static byte[] AudioStreamEnd() => Write(w =>
    {
        w.WriteStartObject("realtimeInput");
        w.WriteBoolean("audioStreamEnd", true);
        w.WriteEndObject();
    });

    public static byte[] Text(string text) => Write(w =>
    {
        w.WriteStartObject("realtimeInput");
        w.WriteString("text", text);
        w.WriteEndObject();
    });

    public static byte[] ToolResponse(IReadOnlyList<FunctionResponse> responses) => Write(w =>
    {
        w.WriteStartObject("toolResponse");
        w.WriteStartArray("functionResponses");
        foreach (var r in responses)
        {
            w.WriteStartObject();
            w.WriteString("id", r.Id);
            w.WriteString("name", r.Name);
            w.WritePropertyName("response");
            JsonSerializer.Serialize(w, r.Response, r.Response.GetType());
            if (r.Image is { Length: > 0 } image)
            {
                w.WriteStartArray("parts");
                w.WriteStartObject();
                w.WriteStartObject("inlineData");
                w.WriteString("mimeType", r.ImageMime ?? "image/jpeg");
                w.WriteBase64String("data", image);
                w.WriteEndObject();
                w.WriteEndObject();
                w.WriteEndArray();
            }
            w.WriteEndObject();
        }
        w.WriteEndArray();
        w.WriteEndObject();
    });

    private static byte[] RealtimeMarker(string name) => Write(w =>
    {
        w.WriteStartObject("realtimeInput");
        w.WriteStartObject(name);
        w.WriteEndObject();
        w.WriteEndObject();
    });

    private static byte[] Write(Action<Utf8JsonWriter> body)
    {
        var buffer = new ArrayBufferWriter<byte>(256);
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();
            body(w);
            w.WriteEndObject();
        }
        return buffer.WrittenSpan.ToArray();
    }
}

/// <summary>Parses BidiGenerateContentServerMessage JSON into <see cref="LiveEvent"/>s. Unknown fields are ignored.</summary>
public static class LiveMessageParser
{
    public static List<LiveEvent> Parse(ReadOnlySpan<byte> json)
    {
        var events = new List<LiveEvent>(2);
        using var doc = JsonDocument.Parse(json.ToArray());
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object) return events;

        if (root.TryGetProperty("setupComplete", out _)) events.Add(new SetupCompleteEvent());

        if (root.TryGetProperty("serverContent", out var sc) && sc.ValueKind == JsonValueKind.Object)
        {
            if (sc.TryGetProperty("interrupted", out var intr) && intr.ValueKind == JsonValueKind.True)
                events.Add(new InterruptedEvent());
            if (Text(sc, "inputTranscription") is { } input) events.Add(new InputTranscriptEvent(input));
            if (sc.TryGetProperty("modelTurn", out var turn) && turn.TryGetProperty("parts", out var parts) && parts.ValueKind == JsonValueKind.Array)
            {
                foreach (var part in parts.EnumerateArray())
                {
                    if (part.TryGetProperty("inlineData", out var inline) &&
                        inline.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.String)
                    {
                        var mime = inline.TryGetProperty("mimeType", out var m) ? m.GetString() ?? "" : "";
                        if (mime.Length == 0 || mime.StartsWith("audio/pcm", StringComparison.OrdinalIgnoreCase))
                            events.Add(new AudioEvent(data.GetBytesFromBase64()));
                    }
                }
            }
            if (Text(sc, "outputTranscription") is { } output) events.Add(new OutputTranscriptEvent(output));
            if (sc.TryGetProperty("generationComplete", out var gc) && gc.ValueKind == JsonValueKind.True)
                events.Add(new GenerationCompleteEvent());
            if (sc.TryGetProperty("turnComplete", out var tc) && tc.ValueKind == JsonValueKind.True)
                events.Add(new TurnCompleteEvent());
        }

        if (root.TryGetProperty("toolCall", out var toolCall) &&
            toolCall.TryGetProperty("functionCalls", out var calls) && calls.ValueKind == JsonValueKind.Array)
        {
            var list = new List<FunctionCall>();
            foreach (var call in calls.EnumerateArray())
            {
                var id = call.TryGetProperty("id", out var idEl) ? idEl.GetString() ?? "" : "";
                var name = call.TryGetProperty("name", out var nameEl) ? nameEl.GetString() ?? "" : "";
                var args = call.TryGetProperty("args", out var argsEl) ? argsEl.Clone() : default;
                list.Add(new FunctionCall(id, name, args));
            }
            events.Add(new ToolCallEvent(list));
        }

        if (root.TryGetProperty("toolCallCancellation", out var cancel) &&
            cancel.TryGetProperty("ids", out var ids) && ids.ValueKind == JsonValueKind.Array)
            events.Add(new ToolCallCancellationEvent(ids.EnumerateArray().Select(i => i.GetString() ?? "").ToList()));

        if (root.TryGetProperty("goAway", out var goAway))
            events.Add(new GoAwayEvent(ParseDuration(goAway.TryGetProperty("timeLeft", out var tl) ? tl.GetString() : null)));

        if (root.TryGetProperty("sessionResumptionUpdate", out var sru))
            events.Add(new ResumptionUpdateEvent(
                sru.TryGetProperty("newHandle", out var h) ? h.GetString() : null,
                sru.TryGetProperty("resumable", out var r) && r.ValueKind == JsonValueKind.True));

        if (root.TryGetProperty("usageMetadata", out var usage) && usage.ValueKind == JsonValueKind.Object)
            events.Add(new UsageEvent(new UsageInfo(
                Int(usage, "promptTokenCount"), Int(usage, "responseTokenCount"), Int(usage, "totalTokenCount"),
                Int(usage, "toolUsePromptTokenCount"), Int(usage, "thoughtsTokenCount"))));

        if (root.TryGetProperty("error", out var error))
        {
            var msg = error.TryGetProperty("message", out var em) ? em.GetString() ?? "server error" : "server error";
            events.Add(new ClosedEvent(LiveErrors.FromText(msg)));
        }
        return events;
    }

    private static string? Text(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out var el) && el.TryGetProperty("text", out var t) && t.ValueKind == JsonValueKind.String
            ? t.GetString()
            : null;

    private static int Int(JsonElement el, string name) =>
        el.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i) ? i : 0;

    /// <summary>Parses protobuf JSON durations such as "9.5s".</summary>
    public static TimeSpan ParseDuration(string? value)
    {
        if (string.IsNullOrEmpty(value)) return TimeSpan.Zero;
        var trimmed = value.EndsWith('s') ? value[..^1] : value;
        return double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out var s) ? TimeSpan.FromSeconds(s) : TimeSpan.Zero;
    }
}

public static class LiveErrors
{
    public static LiveError FromText(string text, LiveErrorKind fallback = LiveErrorKind.Server)
    {
        var t = text.ToLowerInvariant();
        if (t.Contains("api key") || t.Contains("api_key") || t.Contains("unauthenticated") || t.Contains("permission") || t.Contains("credential"))
            return new LiveError(LiveErrorKind.InvalidCredentials, text);
        if (t.Contains("quota") || t.Contains("resource_exhausted") || t.Contains("rate limit") || t.Contains("too many requests"))
            return new LiveError(LiveErrorKind.Quota, text);
        if (t.Contains("not found") || t.Contains("not supported") || t.Contains("is not available") || t.Contains("unknown model"))
            return new LiveError(LiveErrorKind.ModelUnavailable, text);
        if (t.Contains("invalid argument") || t.Contains("invalid json") || t.Contains("unknown name"))
            return new LiveError(LiveErrorKind.Protocol, text);
        return new LiveError(fallback, text);
    }

    public static LiveError FromClose(WebSocketCloseStatus? status, string? description)
    {
        var desc = description ?? "";
        if (desc.Length > 0)
        {
            var mapped = FromText(desc, LiveErrorKind.Server);
            if (mapped.Kind != LiveErrorKind.Server) return mapped;
        }
        return status switch
        {
            WebSocketCloseStatus.PolicyViolation => new LiveError(LiveErrorKind.InvalidCredentials, $"policy violation: {desc}"),
            WebSocketCloseStatus.InvalidPayloadData => new LiveError(LiveErrorKind.Protocol, $"invalid payload: {desc}"),
            WebSocketCloseStatus.InternalServerError => new LiveError(LiveErrorKind.Server, $"server error: {desc}"),
            _ => new LiveError(LiveErrorKind.Network, $"closed ({status}): {desc}"),
        };
    }

    public static LiveError FromHttpStatus(int status, string message) => status switch
    {
        400 or 401 or 403 => new LiveError(LiveErrorKind.InvalidCredentials, $"HTTP {status}: {message}"),
        404 => new LiveError(LiveErrorKind.ModelUnavailable, $"HTTP {status}: {message}"),
        429 => new LiveError(LiveErrorKind.Quota, $"HTTP {status}: {message}"),
        _ => new LiveError(LiveErrorKind.Network, $"HTTP {status}: {message}"),
    };
}
