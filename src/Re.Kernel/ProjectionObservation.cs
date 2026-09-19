using Re.Kernel.Contracts;

namespace Re.Kernel;

/// <summary>Checks recipe-backed observation reach before an observer may open a source.</summary>
internal static class ProjectionObservation
{
    public static Diagnostic? Validate(
        StepEnvelope step, IReadOnlyDictionary<string, string> expected)
    {
        try
        {
            var tree = expected.Values.Any(value =>
                ArtifactTreeProjectionProtocol.Recognizes(new Fingerprint(value)));
            var archive = expected.Values.Any(value =>
                ArchiveProjectionProtocol.Recognizes(new Fingerprint(value)));
            if (tree || step.Body.SchemaId == ArtifactTreeProjectionProtocol.SchemaId)
            {
                if (step.Body.SchemaId != ArtifactTreeProjectionProtocol.SchemaId)
                    return MismatchedSchema();
                ArtifactTreeProjectionExecutor.ValidateObservation(step, expected);
            }
            if (archive || step.Body.SchemaId == ArchiveProjectionProtocol.SchemaId)
            {
                if (step.Body.SchemaId != ArchiveProjectionProtocol.SchemaId)
                    return MismatchedSchema();
                ArchiveProjectionExecutor.ValidateObservation(step, expected);
            }
            return null;
        }
        catch (CapabilityRefusedException refused)
        {
            return refused.Diagnostic;
        }
    }

    private static Diagnostic MismatchedSchema() => new(
        "observation.promise-shape", null, null,
        "a projection promise must belong to its declared projection step");
}
