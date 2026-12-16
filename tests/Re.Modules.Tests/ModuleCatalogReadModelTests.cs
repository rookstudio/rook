using System.Text;
using FluentAssertions;
using Re.Module.Sdk;
using Re.Modules;
using Re.Platform.Local;

namespace Re.Modules.Tests;

public sealed class ModuleCatalogReadModelTests : IDisposable
{
    private static readonly DateTimeOffset CatalogTime =
        new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset ObservationTime =
        new(2026, 2, 1, 12, 0, 0, TimeSpan.Zero);

    private readonly string _root = Directory.CreateTempSubdirectory("rook-catalog-read-").FullName;

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root))
                Directory.Delete(_root, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }

    [Fact]
    public void DescriptorPagesAreBoundedOrderedAndCursorBoundToGenerationAndPrefix()
    {
        var store = new ModuleCatalogStore(Path.Combine(_root, "catalog"));
        var published = store.Publish(
            [
                Descriptor("core.b"),
                Descriptor("game.a"),
                Descriptor("core.a"),
                Descriptor("core.c"),
            ],
            CatalogTime,
            "gen-one");

        ModuleCatalogReadModel.TryOpen(store, out var reader, out var openError)
            .Should().BeTrue(openError);
        var first = ReadPage(reader!, new ModuleCatalogPageRequest(2));
        first.Generation.Should().Be("gen-one");
        first.Digest.Should().Be(published.Digest);
        first.PublishedAt.Should().Be(published.PublishedAt);
        first.Prefix.Should().BeNull();
        first.Descriptors.Select(descriptor => descriptor.Id)
            .Should().Equal("core.a", "core.b");
        first.HasMore.Should().BeTrue();
        first.NextCursor.Should().NotBeNullOrEmpty();

        var second = ReadPage(reader!, new ModuleCatalogPageRequest(2, Cursor: first.NextCursor));
        second.Descriptors.Select(descriptor => descriptor.Id)
            .Should().Equal("core.c", "game.a");
        second.HasMore.Should().BeFalse();
        second.NextCursor.Should().BeNull();
        ((IList<ModuleDescriptor>)first.Descriptors).IsReadOnly.Should().BeTrue();

        var prefixedFirst = ReadPage(
            reader!, new ModuleCatalogPageRequest(1, Prefix: "core"));
        prefixedFirst.Descriptors.Select(descriptor => descriptor.Id).Should().Equal("core.a");
        prefixedFirst.Prefix.Should().Be("core");
        prefixedFirst.HasMore.Should().BeTrue();
        var prefixedSecond = ReadPage(
            reader!,
            new ModuleCatalogPageRequest(1, Prefix: "core", Cursor: prefixedFirst.NextCursor));
        prefixedSecond.Descriptors.Select(descriptor => descriptor.Id).Should().Equal("core.b");
        var prefixedThird = ReadPage(
            reader!,
            new ModuleCatalogPageRequest(1, Prefix: "core", Cursor: prefixedSecond.NextCursor));
        prefixedThird.Descriptors.Select(descriptor => descriptor.Id).Should().Equal("core.c");
        prefixedThird.HasMore.Should().BeFalse();

        reader!.TryReadPage(
            new ModuleCatalogPageRequest(1, Prefix: "co", Cursor: prefixedFirst.NextCursor),
            out _,
            out var prefixError).Should().BeFalse();
        prefixError.Should().Contain("prefix");
        reader.TryReadPage(
            new ModuleCatalogPageRequest(1, Cursor: prefixedFirst.NextCursor),
            out _,
            out var unboundPrefixError).Should().BeFalse();
        unboundPrefixError.Should().Contain("prefix");

        var caseSensitive = ReadPage(reader, new ModuleCatalogPageRequest(5, Prefix: "Core"));
        caseSensitive.Descriptors.Should().BeEmpty();
        caseSensitive.HasMore.Should().BeFalse();
        caseSensitive.NextCursor.Should().BeNull();

        reader.TryReadPage(new ModuleCatalogPageRequest(0), out _, out var zeroError).Should().BeFalse();
        zeroError.Should().Contain("limit");
        reader.TryReadPage(
            new ModuleCatalogPageRequest(ModuleCatalogPageRequest.MaximumLimit + 1),
            out _,
            out var bigError).Should().BeFalse();
        reader.TryReadPage(new ModuleCatalogPageRequest(1, Prefix: "-bad"), out _, out var prefixValidation)
            .Should().BeFalse();
        prefixValidation.Should().Contain("prefix");
        reader.TryReadPage(new ModuleCatalogPageRequest(1, Cursor: "not!base64"), out _, out var cursorError)
            .Should().BeFalse();
        cursorError.Should().Contain("cursor");
        reader.TryReadPage(new ModuleCatalogPageRequest(1, Cursor: "AAAA"), out _, out var decodedError)
            .Should().BeFalse();
        decodedError.Should().Contain("cursor");
        reader.TryReadPage(null!, out _, out var nullError).Should().BeFalse();
        nullError.Should().Contain("request");

        store.Publish([Descriptor("next.a")], CatalogTime.AddDays(1), "gen-two");
        reader.TryReadPage(
            new ModuleCatalogPageRequest(2, Cursor: first.NextCursor),
            out var pinnedPage,
            out var pinnedError).Should().BeTrue(pinnedError);
        pinnedPage!.Generation.Should().Be("gen-one");
        pinnedPage.Descriptors.Select(descriptor => descriptor.Id)
            .Should().Equal("core.c", "game.a");
        reader.TryReadPage(
            new ModuleCatalogPageRequest(2, Prefix: "core", Cursor: prefixedFirst.NextCursor),
            out var pinnedPrefixed,
            out pinnedError).Should().BeTrue(pinnedError);
        pinnedPrefixed!.Descriptors.Select(descriptor => descriptor.Id).Should().Equal("core.b", "core.c");

        ModuleCatalogReadModel.TryOpen(store, out var latest, out openError).Should().BeTrue(openError);
        latest!.TryReadPage(
            new ModuleCatalogPageRequest(2, Cursor: first.NextCursor),
            out _,
            out var generationError).Should().BeFalse();
        generationError.Should().Contain("generation");

        ModuleCatalogReadModel.TryReadPage(
            store,
            new ModuleCatalogPageRequest(10),
            out var currentPage,
            out openError).Should().BeTrue(openError);
        currentPage!.Generation.Should().Be("gen-two");
        currentPage.Descriptors.Select(descriptor => descriptor.Id).Should().Equal("next.a");

        ModuleCatalogReadModel.TryOpenGeneration(store, "gen-one", out var reopened, out openError)
            .Should().BeTrue(openError);
        reopened!.Generation.Should().Be("gen-one");
        ReadPage(reopened, new ModuleCatalogPageRequest(10, Prefix: "core"))
            .Descriptors.Select(descriptor => descriptor.Id)
            .Should().Equal("core.a", "core.b", "core.c");
    }

    [Fact]
    public void PinnedPageOrdersByIdThenVersionWithoutStoreAccess()
    {
        var snapshot = new ModuleCatalogSnapshot(
            1,
            "manual-generation",
            CatalogTime.ToString("O"),
            [
                Descriptor("zeta", "1.0.0"),
                Descriptor("alpha", "2.0.0"),
                Descriptor("alpha", "1.0.0"),
            ],
            new string('a', 64));

        var reader = ModuleCatalogReadModel.Pin(snapshot);
        var first = ReadPage(reader, new ModuleCatalogPageRequest(1));
        first.Descriptors.Single().Id.Should().Be("alpha");
        first.Descriptors.Single().Version.Should().Be("1.0.0");
        var second = ReadPage(reader, new ModuleCatalogPageRequest(1, Cursor: first.NextCursor));
        second.Descriptors.Single().Id.Should().Be("alpha");
        second.Descriptors.Single().Version.Should().Be("2.0.0");
        var third = ReadPage(reader, new ModuleCatalogPageRequest(1, Cursor: second.NextCursor));
        third.Descriptors.Single().Id.Should().Be("zeta");
        third.HasMore.Should().BeFalse();

        var foreign = ModuleCatalogReadModel.Pin(snapshot with
        {
            Descriptors = [Descriptor("zeta", "1.0.0")],
        });
        foreign.TryReadPage(
            new ModuleCatalogPageRequest(1, Cursor: first.NextCursor),
            out _,
            out var foreignError).Should().BeFalse();
        foreignError.Should().Contain("descriptor");
    }

    [Fact]
    public void ObservationPublishesAtomicallyAndQueriesFreshWithAge()
    {
        var catalog = new ModuleCatalogStore(Path.Combine(_root, "catalog"));
        var generation = catalog.Publish([Descriptor("alpha")], CatalogTime, "gen-one");
        var observations = new ModuleObservationStore(catalog);
        var expires = ObservationTime.AddMinutes(10);
        var draft = Draft(generation, ObservationTime, expires, "{\"items\":[\"a\"]}");

        var published = observations.Publish(draft, generation, ObservationTime);

        published.SchemaVersion.Should().Be(ModuleObservation.CurrentSchemaVersion);
        published.Origin.Should().Be("steam");
        published.Scope.Should().Be("library");
        published.Generation.Should().Be(generation.Generation);
        published.GenerationDigest.Should().Be(generation.Digest);
        published.ObservedAt.Should().Be(ObservationTime);
        published.ExpiresAt.Should().Be(expires);
        published.ValidationContext.Should().Be("schema=1;resolver=1");
        published.ValidationDigest.Should().Be(new string('b', 64));
        published.PayloadJson.Should().Be("{\"items\":[\"a\"]}");
        Directory.GetFiles(observations.Root, "*.tmp").Should().BeEmpty();

        var path = observations.ObservationPath("steam", "library");
        var bytesBefore = File.ReadAllBytes(path);
        var writeTimeBefore = File.GetLastWriteTimeUtc(path);

        var fresh = observations.Query("steam", "library", ObservationTime.AddMinutes(2));
        fresh.State.Should().Be(ModuleObservationState.Fresh);
        fresh.IsFresh.Should().BeTrue();
        fresh.Age.Should().Be(TimeSpan.FromMinutes(2));
        fresh.Diagnostic.Should().BeNull();
        fresh.Observation.Should().BeEquivalentTo(published);

        var stale = observations.Query("steam", "library", expires);
        stale.State.Should().Be(ModuleObservationState.Stale);
        stale.IsStale.Should().BeTrue();
        stale.Age.Should().Be(TimeSpan.FromMinutes(10));
        stale.Observation.Should().BeEquivalentTo(published);

        File.ReadAllBytes(path).Should().Equal(bytesBefore, "query must not rewrite observations");
        File.GetLastWriteTimeUtc(path).Should().Be(writeTimeBefore);

        var unknown = observations.Query("steam", "other-scope", ObservationTime);
        unknown.State.Should().Be(ModuleObservationState.Unknown);
        unknown.IsUnknown.Should().BeTrue();
        unknown.Observation.Should().BeNull();
        unknown.Age.Should().BeNull();
        unknown.Diagnostic.Should().NotBeNull();

        var missingCatalog = new ModuleObservationStore(
            new ModuleCatalogStore(Path.Combine(_root, "empty-catalog")));
        missingCatalog.Query("steam", "library", ObservationTime).State
            .Should().Be(ModuleObservationState.Unknown);
        Directory.Exists(missingCatalog.Root).Should().BeFalse("a passive query creates no store state");

        Action expiredDraft = () => observations.Publish(
            Draft(generation, ObservationTime, ObservationTime, "{}"),
            generation,
            ObservationTime.AddMinutes(1));
        expiredDraft.Should().Throw<ArgumentException>();
        Action staleAtPublish = () => observations.Publish(
            Draft(generation, ObservationTime, ObservationTime.AddMinutes(1), "{}"),
            generation,
            ObservationTime.AddMinutes(1));
        staleAtPublish.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void ObservationRefusesStaleOrMismatchedGenerationAndNeverMixesPayloads()
    {
        var catalog = new ModuleCatalogStore(Path.Combine(_root, "catalog"));
        var generationOne = catalog.Publish([Descriptor("alpha")], CatalogTime, "gen-one");
        var observations = new ModuleObservationStore(catalog);
        var published = observations.Publish(
            Draft(generationOne, ObservationTime, ObservationTime.AddHours(1), "{\"version\":1}"),
            generationOne,
            ObservationTime);
        var path = observations.ObservationPath("steam", "library");
        var originalBytes = File.ReadAllBytes(path);

        Action wrongDigest = () => observations.Publish(
            Draft(generationOne, ObservationTime, ObservationTime.AddHours(1), "{\"version\":1}") with
            {
                GenerationDigest = new string('f', 64),
            },
            generationOne,
            ObservationTime);
        wrongDigest.Should().Throw<InvalidOperationException>();
        Action wrongGeneration = () => observations.Publish(
            Draft(generationOne, ObservationTime, ObservationTime.AddHours(1), "{\"version\":1}") with
            {
                Generation = "other-gen",
            },
            generationOne,
            ObservationTime);
        wrongGeneration.Should().Throw<InvalidOperationException>();
        Action wrongExpectedSnapshot = () => observations.Publish(
            Draft(generationOne, ObservationTime, ObservationTime.AddHours(1), "{\"version\":1}"),
            generationOne with { Digest = new string('e', 64) },
            ObservationTime);
        wrongExpectedSnapshot.Should().Throw<InvalidOperationException>();
        File.ReadAllBytes(path).Should().Equal(originalBytes);

        var generationTwo = catalog.Publish(
            [Descriptor("alpha"), Descriptor("beta")],
            CatalogTime.AddDays(1),
            "gen-two");
        Action oldExpected = () => observations.Publish(
            Draft(generationOne, ObservationTime, ObservationTime.AddHours(1), "{\"version\":1}"),
            generationOne,
            ObservationTime);
        oldExpected.Should().Throw<InvalidOperationException>();
        Action oldDraft = () => observations.Publish(
            Draft(generationOne, ObservationTime, ObservationTime.AddHours(1), "{\"version\":1}"),
            generationTwo,
            ObservationTime);
        oldDraft.Should().Throw<InvalidOperationException>();
        File.ReadAllBytes(path).Should().Equal(originalBytes);

        var mixed = observations.Query("steam", "library", ObservationTime.AddMinutes(1));
        mixed.State.Should().Be(ModuleObservationState.Unknown);
        mixed.Observation.Should().BeNull("an older generation payload must never be exposed");
        mixed.Age.Should().BeNull();
        mixed.Diagnostic.Should().Contain("generation");

        var refreshed = observations.Publish(
            Draft(generationTwo, ObservationTime.AddHours(2), ObservationTime.AddHours(3), "{\"version\":2}"),
            generationTwo,
            ObservationTime.AddHours(2));
        refreshed.Generation.Should().Be("gen-two");
        refreshed.GenerationDigest.Should().Be(generationTwo.Digest);
        refreshed.PayloadJson.Should().Be("{\"version\":2}");
        refreshed.PayloadJson.Should().NotBe(published.PayloadJson);

        var current = observations.Query("steam", "library", ObservationTime.AddHours(2).AddMinutes(5));
        current.State.Should().Be(ModuleObservationState.Fresh);
        current.Observation!.Generation.Should().Be("gen-two");
        current.Observation.GenerationDigest.Should().Be(generationTwo.Digest);
        current.Observation.PayloadJson.Should().Be("{\"version\":2}");
        current.Age.Should().Be(TimeSpan.FromMinutes(5));
    }

    [Fact]
    public void ObservationReportsCorruptFilesAndRecoversStaleTemporaryFiles()
    {
        var catalog = new ModuleCatalogStore(Path.Combine(_root, "catalog"));
        var generation = catalog.Publish([Descriptor("alpha")], CatalogTime, "gen-one");
        var observations = new ModuleObservationStore(catalog);
        observations.Publish(
            Draft(generation, ObservationTime, ObservationTime.AddHours(1), "{}"),
            generation,
            ObservationTime);
        var path = observations.ObservationPath("steam", "library");

        File.WriteAllText(path, "{broken");
        var malformed = observations.Query("steam", "library", ObservationTime.AddMinutes(1));
        malformed.State.Should().Be(ModuleObservationState.Corrupt);
        malformed.Observation.Should().BeNull();
        malformed.Age.Should().BeNull();
        malformed.Diagnostic.Should().NotBeNull();

        File.WriteAllText(path, "{\"schemaVersion\":2,\"origin\":\"steam\",\"scope\":\"library\"}");
        observations.Query("steam", "library", ObservationTime.AddMinutes(1)).State
            .Should().Be(ModuleObservationState.Corrupt);

        File.WriteAllBytes(path, new byte[ModuleObservationStore.MaximumFileBytes + 1]);
        observations.Query("steam", "library", ObservationTime.AddMinutes(1)).State
            .Should().Be(ModuleObservationState.Corrupt);

        var republished = observations.Publish(
            Draft(generation, ObservationTime, ObservationTime.AddHours(1), "{\"recovered\":true}"),
            generation,
            ObservationTime);
        var recovered = observations.Query("steam", "library", ObservationTime.AddMinutes(1));
        recovered.State.Should().Be(ModuleObservationState.Fresh);
        recovered.Observation.Should().BeEquivalentTo(republished);
        recovered.Observation!.PayloadJson.Should().Be("{\"recovered\":true}");

        var staleTemp = Path.Combine(observations.Root, ".re-stale000.tmp");
        var recentTemp = Path.Combine(observations.Root, ".re-recent00.tmp");
        File.WriteAllText(staleTemp, "stale");
        File.WriteAllText(recentTemp, "recent");
        var recoveryNow = ObservationTime.AddMinutes(10);
        File.SetLastWriteTimeUtc(staleTemp, ObservationTime.UtcDateTime);
        File.SetLastWriteTimeUtc(recentTemp, recoveryNow.AddSeconds(-5).UtcDateTime);

        observations.RecoverStaleTemporaryFiles(recoveryNow, TimeSpan.FromMinutes(1))
            .Should().Be(1);
        File.Exists(staleTemp).Should().BeFalse();
        File.Exists(recentTemp).Should().BeTrue();
        observations.RecoverStaleTemporaryFiles(recoveryNow.AddMinutes(2), TimeSpan.FromMinutes(1))
            .Should().Be(1);
        File.Exists(recentTemp).Should().BeFalse();
        File.Exists(path).Should().BeTrue("temporary recovery never deletes observations");
    }

    [Fact]
    public void ObservationEnforcesPayloadAndFieldBounds()
    {
        var catalog = new ModuleCatalogStore(Path.Combine(_root, "catalog"));
        var generation = catalog.Publish([Descriptor("alpha")], CatalogTime, "gen-one");
        var observations = new ModuleObservationStore(catalog);

        var exactPayload = "\"" + new string('a', ModuleObservationStore.MaximumPayloadBytes - 2) + "\"";
        var accepted = observations.Publish(
            Draft(generation, ObservationTime, ObservationTime.AddHours(1), exactPayload),
            generation,
            ObservationTime);
        Encoding.UTF8.GetByteCount(accepted.PayloadJson)
            .Should().Be(ModuleObservationStore.MaximumPayloadBytes);

        var tooLarge = "\"" + new string('a', ModuleObservationStore.MaximumPayloadBytes - 1) + "\"";
        Action large = () => observations.Publish(
            Draft(generation, ObservationTime, ObservationTime.AddHours(1), tooLarge),
            generation,
            ObservationTime);
        large.Should().Throw<ArgumentException>();
        Action invalidJson = () => observations.Publish(
            Draft(generation, ObservationTime, ObservationTime.AddHours(1), "{\"open\":1"),
            generation,
            ObservationTime);
        invalidJson.Should().Throw<ArgumentException>();

        Action badOrigin = () => observations.Publish(
            Draft(generation, ObservationTime, ObservationTime.AddHours(1), "{}") with
            {
                Origin = "-steam",
            },
            generation,
            ObservationTime);
        badOrigin.Should().Throw<ArgumentException>();
        Action longScope = () => observations.Publish(
            Draft(generation, ObservationTime, ObservationTime.AddHours(1), "{}") with
            {
                Scope = new string('s', ModuleObservationStore.MaximumScopeLength + 1),
            },
            generation,
            ObservationTime);
        longScope.Should().Throw<ArgumentException>();
        Action emptyContext = () => observations.Publish(
            Draft(generation, ObservationTime, ObservationTime.AddHours(1), "{}") with
            {
                ValidationContext = string.Empty,
            },
            generation,
            ObservationTime);
        emptyContext.Should().Throw<ArgumentException>();
        Action badContext = () => observations.Publish(
            Draft(generation, ObservationTime, ObservationTime.AddHours(1), "{}") with
            {
                ValidationContext = "schema\n1",
            },
            generation,
            ObservationTime);
        badContext.Should().Throw<ArgumentException>();
        Action badDigest = () => observations.Publish(
            Draft(generation, ObservationTime, ObservationTime.AddHours(1), "{}") with
            {
                ValidationDigest = new string('A', 64),
            },
            generation,
            ObservationTime);
        badDigest.Should().Throw<ArgumentException>();
        Action badGeneration = () => observations.Publish(
            Draft(generation, ObservationTime, ObservationTime.AddHours(1), "{}") with
            {
                Generation = "../gen",
            },
            generation,
            ObservationTime);
        badGeneration.Should().Throw<ArgumentException>();
        Action badExpectedDigest = () => observations.Publish(
            Draft(generation, ObservationTime, ObservationTime.AddHours(1), "{}"),
            generation with { Digest = "short" },
            ObservationTime);
        badExpectedDigest.Should().Throw<InvalidOperationException>();

        observations.Query("steam", "library", ObservationTime.AddMinutes(1))
            .State.Should().Be(ModuleObservationState.Fresh);
    }

    [Fact]
    public void ObservationStoreLivesUnderCatalogRootOutsideLegacyRoots()
    {
        var paths = new ProductPaths(
            Path.Combine(_root, "data"),
            Path.Combine(_root, "config"),
            Path.Combine(_root, "cache"),
            Path.Combine(_root, "run"));
        var catalog = ModuleCatalogStore.ForPaths(paths);
        var observations = ModuleObservationStore.ForPaths(paths);

        observations.Root.Should().Be(Path.Combine(catalog.Root, "observations"));
        observations.Root.Should().StartWith(catalog.Root);
        observations.Root.Should().NotStartWith(Path.GetFullPath(paths.UserModules));
        observations.Root.Should().NotStartWith(Path.GetFullPath(paths.CliRoot));
        Directory.Exists(paths.UserModules).Should().BeFalse();
        Directory.Exists(paths.CliRoot).Should().BeFalse();
    }

    private static ModuleCatalogDescriptorPage ReadPage(
        ModuleCatalogReadModel reader,
        ModuleCatalogPageRequest request)
    {
        reader.TryReadPage(request, out var page, out var error).Should().BeTrue(error);
        page.Should().NotBeNull();
        return page!;
    }

    private static ModuleObservationDraft Draft(
        ModuleCatalogSnapshot generation,
        DateTimeOffset observedAt,
        DateTimeOffset expiresAt,
        string payloadJson) =>
        new(
            "steam",
            "library",
            generation.Generation,
            generation.Digest,
            observedAt,
            expiresAt,
            "schema=1;resolver=1",
            new string('b', 64),
            payloadJson);

    private static ModuleDescriptor Descriptor(string id, string version = "1.0.0") =>
        ModuleDescriptor.FromManifest(new ModuleManifest
        {
            Id = id,
            Version = version,
            Assembly = id + ".dll",
            Entry = id + ".Entry",
            MinHostApi = 4,
        });
}
