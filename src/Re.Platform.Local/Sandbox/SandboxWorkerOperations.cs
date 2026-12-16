using System.Globalization;
using System.Text;
using System.Text.Json;
using Re.Host.Sandbox;

namespace Re.Platform.Local.Sandbox;

internal enum SandboxWorkerOperationKind
{
    Metadata,
    Echo,
    Compute,
}

internal sealed record SandboxWorkerOperation(
    SandboxWorkerOperationKind Kind,
    string EchoValue,
    byte[] Input);

internal sealed record SandboxWorkerCompletion(string Value);

/// <summary>Closed minimal typed operation fixture for the release-owned worker bootstrap. It
/// accepts only bounded echo/compute/metadata requests, produces bounded deterministic JSON and
/// reads no ambient state, secrets, files or environment.</summary>
internal static class SandboxWorkerOperations
{
    internal const string MetadataOperation = "worker.metadata@1";
    internal const string EchoOperation = "worker.echo@1";
    internal const string ComputeOperation = "worker.compute@1";
    internal const string InvalidOperationCode = "request.invalid";
    internal const int MaximumOperationBytes = 512;
    internal const int MaximumInputBytes = 256;
    internal const ulong FnvOffsetBasis = 14695981039346656037UL;
    internal const ulong FnvPrime = 1099511628211UL;

    private static readonly UTF8Encoding StrictUtf8 = new(
        encoderShouldEmitUTF8Identifier: false,
        throwOnInvalidBytes: true);

    internal static bool TryParse(
        string? rawOperation,
        out SandboxWorkerOperation? operation,
        out string failureCode,
        out string failureDetail)
    {
        operation = null;
        failureCode = InvalidOperationCode;
        failureDetail = "operation is malformed";
        if (string.IsNullOrEmpty(rawOperation) ||
            rawOperation.Length > MaximumOperationBytes ||
            !SandboxFieldValidation.HasFieldCharacters(rawOperation))
        {
            return false;
        }

        var separator = rawOperation.IndexOf(':');
        var name = separator < 0 ? rawOperation : rawOperation[..separator];
        var payload = separator < 0 ? null : rawOperation[(separator + 1)..];
        switch (name)
        {
            case MetadataOperation:
                if (payload is not null)
                {
                    failureDetail = "metadata operation takes no payload";
                    return false;
                }

                operation = new SandboxWorkerOperation(
                    SandboxWorkerOperationKind.Metadata,
                    string.Empty,
                    []);
                return true;
            case EchoOperation:
            {
                if (payload is null || !TryDecodeHex(payload, out var bytes, out failureDetail))
                    return false;
                string text;
                try
                {
                    text = StrictUtf8.GetString(bytes);
                }
                catch (DecoderFallbackException)
                {
                    failureDetail = "echo payload is not valid UTF-8";
                    return false;
                }

                operation = new SandboxWorkerOperation(
                    SandboxWorkerOperationKind.Echo,
                    text,
                    bytes);
                return true;
            }
            case ComputeOperation:
            {
                if (payload is null || !TryDecodeHex(payload, out var bytes, out failureDetail))
                    return false;
                operation = new SandboxWorkerOperation(
                    SandboxWorkerOperationKind.Compute,
                    string.Empty,
                    bytes);
                return true;
            }
            default:
                failureDetail = "operation is not in the closed bootstrap catalog";
                return false;
        }
    }

    internal static SandboxWorkerCompletion Execute(
        SandboxWorkerOperation operation,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(operation);
        ct.ThrowIfCancellationRequested();
        return operation.Kind switch
        {
            SandboxWorkerOperationKind.Metadata => new SandboxWorkerCompletion(
                WriteResult(
                    MetadataOperation,
                    "ready",
                    operation.Input.Length,
                    algorithm: null,
                    includeOperations: true)),
            SandboxWorkerOperationKind.Echo => new SandboxWorkerCompletion(
                WriteResult(
                    EchoOperation,
                    operation.EchoValue,
                    operation.Input.Length,
                    algorithm: null,
                    includeOperations: false)),
            SandboxWorkerOperationKind.Compute => new SandboxWorkerCompletion(
                WriteResult(
                    ComputeOperation,
                    ComputeFnv1a64(operation.Input, ct),
                    operation.Input.Length,
                    algorithm: "fnv1a64",
                    includeOperations: false)),
            _ => throw new ArgumentOutOfRangeException(nameof(operation), "unknown operation"),
        };
    }

    private static string ComputeFnv1a64(byte[] input, CancellationToken ct)
    {
        var hash = FnvOffsetBasis;
        for (var index = 0; index < input.Length; index++)
        {
            if ((index & 31) == 0)
                ct.ThrowIfCancellationRequested();
            hash ^= input[index];
            hash *= FnvPrime;
        }

        return hash.ToString("x16", CultureInfo.InvariantCulture);
    }

    private static string WriteResult(
        string operation,
        string value,
        int inputBytes,
        string? algorithm,
        bool includeOperations)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteString("operation", operation);
            writer.WriteString("value", value);
            writer.WriteStartObject("metadata");
            writer.WriteString("worker", "Re.Sandbox.Worker");
            writer.WriteNumber("schema", 1);
            writer.WriteNumber("inputBytes", inputBytes);
            if (algorithm is not null)
                writer.WriteString("algorithm", algorithm);
            if (includeOperations)
            {
                writer.WriteStartArray("operations");
                writer.WriteStringValue(EchoOperation);
                writer.WriteStringValue(ComputeOperation);
                writer.WriteStringValue(MetadataOperation);
                writer.WriteEndArray();
            }
            writer.WriteEndObject();
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private static bool TryDecodeHex(
        string value,
        out byte[] bytes,
        out string failureDetail)
    {
        bytes = [];
        failureDetail = "operation payload is malformed";
        if (value.Length == 0 || value.Length % 2 != 0)
            return false;
        if (value.Length / 2 > MaximumInputBytes)
        {
            failureDetail = "operation payload exceeds the bounded input size";
            return false;
        }

        var decoded = new byte[value.Length / 2];
        for (var index = 0; index < decoded.Length; index++)
        {
            var high = HexValue(value[index * 2]);
            var low = HexValue(value[index * 2 + 1]);
            if (high < 0 || low < 0)
            {
                failureDetail = "operation payload is not lowercase hex";
                return false;
            }

            decoded[index] = (byte)((high << 4) | low);
        }

        bytes = decoded;
        return true;
    }

    private static int HexValue(char value)
    {
        if (value is >= '0' and <= '9')
            return value - '0';
        if (value is >= 'a' and <= 'f')
            return value - 'a' + 10;
        return -1;
    }
}
