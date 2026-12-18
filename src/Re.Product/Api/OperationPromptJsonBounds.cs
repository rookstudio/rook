using System.Text.Json;

namespace Re.Product.Api;

/// <summary>Source-generated JSON helpers for bounded pending prompt descriptors. The encoded
/// size is measured with the same JSON options and metadata every application/daemon wire
/// consumer uses, so escaping expansion (controls, quotes, non-ASCII) is charged accurately.</summary>
internal static class OperationPromptJsonBounds
{
    internal static int EncodedBytes(OperationPrompt prompt) =>
        JsonSerializer.SerializeToUtf8Bytes(prompt, ApplicationApiJsonContext.Default.OperationPrompt).Length;
}
