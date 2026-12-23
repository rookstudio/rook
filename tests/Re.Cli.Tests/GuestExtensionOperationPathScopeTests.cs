using System.Collections.Immutable;
using FluentAssertions;
using Re.Abi;
using Re.LauncherHost;
using Re.Module.Sdk;
using Re.Platform.Local.Sandbox;

namespace Re.Cli.Tests;

public sealed class GuestExtensionOperationPathScopeTests
{
    [Fact]
    public void ReadablePaths_NormalizeAndRequireExistence()
    {
        using var temp = new TempDirectory();
        var read = Path.Combine(temp.Root, "read");
        var nested = Path.Combine(read, "sub");
        Directory.CreateDirectory(nested);
        var file = Path.Combine(read, "file.txt");
        File.WriteAllText(file, "x");
        var scope = new GuestExtensionOperationPathScope([read], []);

        scope.ResolveReadableFile(Path.Combine(read, "sub", "..", "file.txt"))
            .Should().Be(Path.GetFullPath(file));
        scope.ResolveReadableDirectory(read + Path.DirectorySeparatorChar)
            .Should().Be(Path.TrimEndingDirectorySeparator(Path.GetFullPath(read)));

        Action missingFile = () => scope.ResolveReadableFile(Path.Combine(read, "missing.txt"));
        missingFile.Should().Throw<UnauthorizedAccessException>();
        Action missingDirectory = () => scope.ResolveReadableDirectory(Path.Combine(read, "missing"));
        missingDirectory.Should().Throw<UnauthorizedAccessException>();
        Action directoryAsFile = () => scope.ResolveReadableFile(read);
        directoryAsFile.Should().Throw<UnauthorizedAccessException>();
        Action fileAsDirectory = () => scope.ResolveReadableDirectory(file);
        fileAsDirectory.Should().Throw<UnauthorizedAccessException>();
    }

    [Fact]
    public void Roots_RespectSeparatorBoundary_AndHandleOverlappingAndTrailingSeparators()
    {
        using var temp = new TempDirectory();
        var root = Path.Combine(temp.Root, "root");
        var sibling = Path.Combine(temp.Root, "root2");
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(sibling);
        var siblingFile = Path.Combine(sibling, "file.txt");
        File.WriteAllText(siblingFile, "x");
        var scope = new GuestExtensionOperationPathScope([root], []);

        Action prefixSibling = () => scope.ResolveReadableFile(siblingFile);
        prefixSibling.Should().Throw<UnauthorizedAccessException>(
            "a shared path prefix is not containment");

        var overlapping = new GuestExtensionOperationPathScope([root, sibling], []);
        overlapping.ResolveReadableFile(siblingFile).Should().Be(Path.GetFullPath(siblingFile));

        var inRoot = Path.Combine(root, "inside.txt");
        File.WriteAllText(inRoot, "in");
        var trailing = new GuestExtensionOperationPathScope(
            [root + Path.DirectorySeparatorChar + Path.DirectorySeparatorChar],
            []);
        trailing.ResolveReadableFile(inRoot).Should().Be(Path.GetFullPath(inRoot));
    }

    [Fact]
    public void SymlinkTraversal_IsRejectedForReadAndWriteTargets()
    {
        using var temp = new TempDirectory();
        var root = Path.Combine(temp.Root, "root");
        var outside = Path.Combine(temp.Root, "outside");
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(outside);
        var outsideFile = Path.Combine(outside, "outside.txt");
        File.WriteAllText(outsideFile, "outside");
        var linkFile = Path.Combine(root, "link.txt");
        File.CreateSymbolicLink(linkFile, outsideFile);
        var linkDirectory = Path.Combine(root, "linkdir");
        Directory.CreateSymbolicLink(linkDirectory, outside);
        var scope = new GuestExtensionOperationPathScope([root], [root]);

        Action finalLink = () => scope.ResolveReadableFile(linkFile);
        finalLink.Should().Throw<UnauthorizedAccessException>();
        Action traversedRead = () => scope.ResolveReadableFile(
            Path.Combine(linkDirectory, "outside.txt"));
        traversedRead.Should().Throw<UnauthorizedAccessException>();
        Action traversedWrite = () => scope.ResolveWritableFile(
            Path.Combine(linkDirectory, "new.txt"));
        traversedWrite.Should().Throw<UnauthorizedAccessException>();
        Action writeFinalLink = () => scope.ResolveWritableFile(linkFile);
        writeFinalLink.Should().Throw<UnauthorizedAccessException>();

        var fresh = Path.Combine(root, "fresh.txt");
        scope.ResolveWritableFile(fresh).Should().Be(Path.GetFullPath(fresh));
    }

    [Fact]
    public void InvalidPaths_AreRejected()
    {
        using var temp = new TempDirectory();
        var root = Path.Combine(temp.Root, "root");
        Directory.CreateDirectory(root);
        var scope = new GuestExtensionOperationPathScope([root], [root]);

        string[] invalid =
        [
            "",
            "   ",
            "relative/file.txt",
            "relative",
            "root/file.txt",
            root + "/bad\0name",
            new('a', 4097),
        ];
        foreach (var path in invalid)
        {
            Action resolve = () => scope.ResolveWritableFile(path);
            resolve.Should().Throw<UnauthorizedAccessException>();
        }
        Action nullPath = () => scope.ResolveWritableFile(null!);
        nullPath.Should().Throw<UnauthorizedAccessException>();
        Action control = () => scope.ResolveWritableFile(Path.Combine(root, "bad\nname"));
        control.Should().Throw<UnauthorizedAccessException>();
    }

    [Fact]
    public void WritableTargets_AllowAbsentPaths_ValidateParentsAndConfineToWriteRoots()
    {
        using var temp = new TempDirectory();
        var readRoot = Path.Combine(temp.Root, "read");
        var writeRoot = Path.Combine(temp.Root, "write");
        Directory.CreateDirectory(readRoot);
        Directory.CreateDirectory(writeRoot);
        var scope = new GuestExtensionOperationPathScope([readRoot, writeRoot], [writeRoot]);

        var nestedFile = Path.Combine(writeRoot, "new", "nested", "file.txt");
        scope.ResolveWritableFile(nestedFile).Should().Be(Path.GetFullPath(nestedFile));
        Directory.Exists(Path.Combine(writeRoot, "new")).Should().BeFalse(
            "resolving a writable target must not create directories");
        var nestedDirectory = Path.Combine(writeRoot, "newdir", "leaf");
        scope.ResolveWritableDirectory(nestedDirectory).Should().Be(Path.GetFullPath(nestedDirectory));

        Action readOnlyFile = () => scope.ResolveWritableFile(Path.Combine(readRoot, "file.txt"));
        readOnlyFile.Should().Throw<UnauthorizedAccessException>();
        Action readOnlyDirectory = () => scope.ResolveWritableDirectory(
            Path.Combine(readRoot, "directory"));
        readOnlyDirectory.Should().Throw<UnauthorizedAccessException>();

        var blocker = Path.Combine(writeRoot, "blocker.txt");
        File.WriteAllText(blocker, "x");
        Action fileAsParent = () => scope.ResolveWritableFile(Path.Combine(blocker, "child.txt"));
        fileAsParent.Should().Throw<UnauthorizedAccessException>();
        Action fileAsDirectoryParent = () => scope.ResolveWritableDirectory(
            Path.Combine(blocker, "child"));
        fileAsDirectoryParent.Should().Throw<UnauthorizedAccessException>();
        Action existingDirectoryAsFile = () => scope.ResolveWritableFile(writeRoot);
        existingDirectoryAsFile.Should().Throw<UnauthorizedAccessException>();
        Action existingFileAsDirectory = () => scope.ResolveWritableDirectory(blocker);
        existingFileAsDirectory.Should().Throw<UnauthorizedAccessException>();

        scope.ResolveWritableFile(blocker).Should().Be(Path.GetFullPath(blocker));
    }

    [Fact]
    public void FromLaunch_UsesReadableAndWritableSessionRoots()
    {
        using var temp = new TempDirectory();
        var readRoot = Path.Combine(temp.Root, "read");
        var writeRoot = Path.Combine(temp.Root, "write");
        var stateRoot = Path.Combine(temp.Root, "state");
        var hostWritable = Path.Combine(temp.Root, "host-writable");
        var snapshot = Path.Combine(temp.Root, "snapshot");
        Directory.CreateDirectory(readRoot);
        Directory.CreateDirectory(writeRoot);
        Directory.CreateDirectory(stateRoot);
        Directory.CreateDirectory(hostWritable);
        Directory.CreateDirectory(snapshot);
        var grants = new ModuleSandboxGrants(
            [],
            [],
            [
                new SandboxRootGrant("read", "runtime", "read"),
                new SandboxRootGrant("write", "runtime", "write"),
            ],
            [],
            [],
            [],
            [],
            []);
        var launch = new SandboxGuestModule(
            "fixture-scope",
            snapshot,
            "Fixture.dll",
            "Fixture.Entry",
            grants,
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["read"] = readRoot,
                ["write"] = writeRoot,
            },
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["state"] = stateRoot,
            },
            ImmutableArray.Create(hostWritable));
        var scope = GuestExtensionOperationPathScope.FromLaunch(launch);

        var readFile = Path.Combine(readRoot, "in.txt");
        File.WriteAllText(readFile, "in");
        scope.ResolveReadableFile(readFile).Should().Be(Path.GetFullPath(readFile));
        var snapshotFile = Path.Combine(snapshot, "module.dll");
        File.WriteAllText(snapshotFile, "module");
        scope.ResolveReadableFile(snapshotFile).Should().Be(Path.GetFullPath(snapshotFile));
        scope.ResolveWritableFile(Path.Combine(writeRoot, "out.bin"))
            .Should().Be(Path.GetFullPath(Path.Combine(writeRoot, "out.bin")));
        scope.ResolveWritableFile(Path.Combine(stateRoot, "state.bin"))
            .Should().Be(Path.GetFullPath(Path.Combine(stateRoot, "state.bin")));
        scope.ResolveWritableFile(Path.Combine(hostWritable, "host.bin"))
            .Should().Be(Path.GetFullPath(Path.Combine(hostWritable, "host.bin")));

        Action readOnlyWrite = () => scope.ResolveWritableFile(Path.Combine(readRoot, "out.bin"));
        readOnlyWrite.Should().Throw<UnauthorizedAccessException>();
        Action snapshotWrite = () => scope.ResolveWritableFile(Path.Combine(snapshot, "out.bin"));
        snapshotWrite.Should().Throw<UnauthorizedAccessException>();
    }

    [Fact]
    public void FromLaunch_AllowsAdditionalResolvedRootPathsForReadAndWrite()
    {
        using var temp = new TempDirectory();
        var readPrimary = Path.Combine(temp.Root, "read-primary");
        var readAdditional = Path.Combine(temp.Root, "read-additional");
        var writePrimary = Path.Combine(temp.Root, "write-primary");
        var writeAdditional = Path.Combine(temp.Root, "write-additional");
        var stateRoot = Path.Combine(temp.Root, "state");
        var snapshot = Path.Combine(temp.Root, "snapshot");
        foreach (var directory in new[]
                 {
                     readPrimary, readAdditional, writePrimary, writeAdditional, stateRoot, snapshot,
                 })
        {
            Directory.CreateDirectory(directory);
        }
        var readFile = Path.Combine(readAdditional, "read.txt");
        File.WriteAllText(readFile, "read");
        var writeFile = Path.Combine(writeAdditional, "write.txt");
        File.WriteAllText(writeFile, "write");
        var grants = new ModuleSandboxGrants(
            [],
            [],
            [
                new SandboxRootGrant("read", "runtime", "read"),
                new SandboxRootGrant("write", "runtime", "write"),
            ],
            [],
            [],
            [],
            [],
            []);
        var launch = new SandboxGuestModule(
            "fixture-scope-additional",
            snapshot,
            "Fixture.dll",
            "Fixture.Entry",
            grants,
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["read"] = readPrimary,
                ["write"] = writePrimary,
            },
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["state"] = stateRoot,
            },
            ImmutableArray<string>.Empty)
        {
            ResolvedAdditionalRoots = new Dictionary<string, IReadOnlyList<string>>(
                StringComparer.Ordinal)
            {
                ["read"] = [readAdditional],
                ["write"] = [writeAdditional],
            },
        };
        var scope = GuestExtensionOperationPathScope.FromLaunch(launch);

        scope.ResolveReadableFile(readFile).Should().Be(Path.GetFullPath(readFile));
        scope.ResolveWritableFile(writeFile).Should().Be(Path.GetFullPath(writeFile));
        Action readOnlyWrite = () => scope.ResolveWritableFile(
            Path.Combine(readAdditional, "out.bin"));
        readOnlyWrite.Should().Throw<UnauthorizedAccessException>();
        Action primaryWriteStillAllowed = () => scope.ResolveWritableFile(
            Path.Combine(writePrimary, "out.bin"));
        primaryWriteStillAllowed.Should().NotThrow();
    }

    [Fact]
    public void ExtensionOperationScope_EnterNestsAndRestoresPrevious()
    {
        var first = new GuestExtensionOperationPathScope([], []);
        var second = new GuestExtensionOperationPathScope([], []);

        ExtensionOperationScope.Current.Should().BeNull();
        using (ExtensionOperationScope.Enter(first))
        {
            ExtensionOperationScope.Current.Should().BeSameAs(first);
            using (ExtensionOperationScope.Enter(second))
                ExtensionOperationScope.Current.Should().BeSameAs(second);
            ExtensionOperationScope.Current.Should().BeSameAs(first);
        }
        ExtensionOperationScope.Current.Should().BeNull();
    }

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory() =>
            Root = Directory.CreateTempSubdirectory("rook-operation-scope-").FullName;

        public string Root { get; }

        public void Dispose()
        {
            try
            {
                Directory.Delete(Root, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }
}
