using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MML.Core.Contracts;

public static class MeasurementJson
{
    private static readonly JsonSerializerOptions Options = CreateOptions();

    public static RunManifest ReadManifest(ReadOnlySpan<byte> utf8)
    {
        var manifest = Read<RunManifest>(utf8);
        MeasurementContractV1.ValidateManifest(manifest);
        return manifest;
    }

    public static CaptureBatch ReadBatch(ReadOnlySpan<byte> utf8, RunManifest manifest)
    {
        var batch = Read<CaptureBatch>(utf8);
        MeasurementContractV1.ValidateBatch(batch, manifest);
        return batch;
    }

    public static InputObservation ReadObservation(ReadOnlySpan<byte> utf8, RunManifest manifest, CaptureBatch? batch = null)
    {
        var observation = Read<InputObservation>(utf8);
        MeasurementContractV1.ValidateObservation(observation, manifest, batch);
        return observation;
    }

    public static ReferenceEvent ReadReference(ReadOnlySpan<byte> utf8, RunManifest manifest)
    {
        var reference = Read<ReferenceEvent>(utf8);
        MeasurementContractV1.ValidateReference(reference, manifest);
        return reference;
    }

    public static byte[] WriteManifest(RunManifest manifest)
    {
        MeasurementContractV1.ValidateManifest(manifest);
        return JsonSerializer.SerializeToUtf8Bytes(manifest, Options);
    }

    public static byte[] WriteBatch(CaptureBatch batch, RunManifest manifest)
    {
        MeasurementContractV1.ValidateBatch(batch, manifest);
        return JsonSerializer.SerializeToUtf8Bytes(batch, Options);
    }

    public static byte[] WriteObservation(InputObservation observation, RunManifest manifest, CaptureBatch? batch = null)
    {
        MeasurementContractV1.ValidateObservation(observation, manifest, batch);
        return JsonSerializer.SerializeToUtf8Bytes(observation, Options);
    }

    public static byte[] WriteReference(ReferenceEvent reference, RunManifest manifest)
    {
        MeasurementContractV1.ValidateReference(reference, manifest);
        return JsonSerializer.SerializeToUtf8Bytes(reference, Options);
    }

    private static T Read<T>(ReadOnlySpan<byte> utf8) where T : class =>
        JsonSerializer.Deserialize<T>(utf8, Options) ?? throw new JsonException("Expected a contract object.");

    private static JsonSerializerOptions CreateOptions()
    {
        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
            AllowDuplicateProperties = false,
            RespectNullableAnnotations = true,
            RespectRequiredConstructorParameters = true
        };
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower, allowIntegerValues: false));
        options.Converters.Add(new DecimalInt64Converter());
        return options;
    }

    private sealed class DecimalInt64Converter : JsonConverter<long>
    {
        public override long Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType == JsonTokenType.String && reader.GetString() is string text &&
                long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var value) &&
                text == value.ToString(CultureInfo.InvariantCulture))
            {
                return value;
            }

            throw new JsonException("Expected a canonical int64 decimal string.");
        }

        public override void Write(Utf8JsonWriter writer, long value, JsonSerializerOptions options) =>
            writer.WriteStringValue(value.ToString(CultureInfo.InvariantCulture));
    }
}
