// Copyright (c) 2023-2026 ktsu-dev contributors

namespace ktsu.FileDeduplicator.Test;

using System.Diagnostics;

using ktsu.Semantics.Paths;
using ktsu.Semantics.Strings;
using Microsoft.VisualStudio.TestTools.UnitTesting;

/// <summary>
/// Tests for <see cref="FileScanner"/> and <see cref="FileHasher"/>, the two stages that decide
/// what the deduplicator sees.
/// </summary>
[TestClass]
public sealed class FileScannerAndHasherTests
{
	/// <summary>
	/// Scanning must recurse, since duplicates across nested folders are the main case.
	/// </summary>
	[TestMethod]
	public void ScanFindsFilesInNestedDirectories()
	{
		// Arrange
		using TempTree tree = new();
		_ = tree.Write("top.txt", "a");
		_ = tree.Write("one/mid.txt", "b");
		_ = tree.Write("one/two/three/deep.txt", "c");

		// Act
		IReadOnlyList<AbsoluteFilePath> files = FileScanner.ScanForFiles(tree.Root);

		// Assert
		Assert.HasCount(3, files);
	}

	/// <summary>
	/// An empty directory must yield no files rather than throwing.
	/// </summary>
	[TestMethod]
	public void ScanOfAnEmptyDirectoryReturnsNothing()
	{
		// Arrange
		using TempTree tree = new();

		// Act
		IReadOnlyList<AbsoluteFilePath> files = FileScanner.ScanForFiles(tree.Root);

		// Assert
		Assert.IsEmpty(files);
	}

	/// <summary>
	/// A path that does not exist must return an empty list rather than throwing, so a mistyped
	/// argument does not crash the tool.
	/// </summary>
	[TestMethod]
	public void ScanOfAMissingDirectoryReturnsNothing()
	{
		// Arrange
		using TempTree tree = new();
		AbsoluteDirectoryPath missing = Path.Combine(tree.Root.WeakString, "does-not-exist").As<AbsoluteDirectoryPath>();

		// Act
		IReadOnlyList<AbsoluteFilePath> files = FileScanner.ScanForFiles(missing);

		// Assert
		Assert.IsEmpty(files);
	}

	/// <summary>
	/// A path to a file, rather than the folder holding it, must return an empty list rather than
	/// throwing, so pasting a file path does not crash the tool.
	/// </summary>
	[TestMethod]
	public void ScanOfAFileReturnsNothing()
	{
		// Arrange
		using TempTree tree = new();
		AbsoluteFilePath file = tree.Write("a/f.txt", "content");
		AbsoluteDirectoryPath notADirectory = file.WeakString.As<AbsoluteDirectoryPath>();

		// Act
		IReadOnlyList<AbsoluteFilePath> files = FileScanner.ScanForFiles(notADirectory);

		// Assert
		Assert.IsEmpty(files);
	}

	/// <summary>
	/// One unreadable directory must not abort the scan. Enumeration is lazy, so the refusal
	/// arrives partway through the walk, after files elsewhere in the tree have already been found
	/// and with the rest still to visit.
	/// </summary>
	[TestMethod]
	public void ScanCarriesOnPastADirectoryItCannotRead()
	{
		// Arrange -- a readable file on either side of the unreadable directory in the walk
		using TempTree tree = new();
		AbsoluteFilePath top = tree.Write("top.txt", "a");
		AbsoluteFilePath sibling = tree.Write("readable/mid.txt", "b");
		_ = tree.Write("denied/hidden-from-the-scan.txt", "c");
		string denied = Path.Combine(tree.Root.WeakString, "denied");

		using DirectoryReadBlock block = new(denied);

		if (!block.IsEnforced)
		{
			Assert.Inconclusive("This process lists directories it has no permission to read, so the refusal under test cannot be staged. Run the tests as an unprivileged user.");
		}

		// Act
		IReadOnlyList<AbsoluteFilePath> files = FileScanner.ScanForFiles(tree.Root);

		// Assert -- everything readable is still found, and the run did not throw
		Assert.HasCount(2, files);
		Assert.Contains(top, files);
		Assert.Contains(sibling, files);
	}

	/// <summary>
	/// A directory symlink pointing back at one of its own ancestors must not be followed. Build
	/// caches and some backup layouts create these, and descending into one does not terminate.
	/// </summary>
	[TestMethod]
	public void ScanTerminatesOnADirectorySymlinkCycle()
	{
		// Arrange -- a/b/loop -> a, so descending revisits a forever
		using TempTree tree = new();
		AbsoluteFilePath real = tree.Write("a/b/real.txt", "content");
		string ancestor = Path.Combine(tree.Root.WeakString, "a");
		string loop = Path.Combine(ancestor, "b", "loop");

		try
		{
			_ = Directory.CreateSymbolicLink(loop, ancestor);
		}
		catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
		{
			Assert.Inconclusive($"This process cannot create a directory symlink, so the cycle under test cannot be staged: {ex.Message}");
		}

		// Act -- hangs rather than returning if the link is followed
		IReadOnlyList<AbsoluteFilePath> files = FileScanner.ScanForFiles(tree.Root);

		// Assert -- the real file is found once, not once per lap around the cycle
		Assert.ContainsSingle(files);
		Assert.Contains(real, files);
	}

	/// <summary>
	/// A file symlink is not a second copy, so it must not be scanned: deleting it reclaims nothing,
	/// and hashing through it reports the target as duplicated with itself.
	/// </summary>
	[TestMethod]
	public void ScanLeavesOutAFileSymlink()
	{
		// Arrange
		using TempTree tree = new();
		AbsoluteFilePath real = tree.Write("real.txt", "content");
		string link = Path.Combine(tree.Root.WeakString, "link.txt");

		try
		{
			_ = File.CreateSymbolicLink(link, real.WeakString);
		}
		catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
		{
			Assert.Inconclusive($"This process cannot create a file symlink, so the link under test cannot be staged: {ex.Message}");
		}

		// Act
		IReadOnlyList<AbsoluteFilePath> files = FileScanner.ScanForFiles(tree.Root);

		// Assert
		Assert.ContainsSingle(files);
		Assert.Contains(real, files);
	}

	/// <summary>
	/// Only reparse points that are links are skipped. On Windows, OneDrive and other cloud-synced
	/// files and folders, and files on a deduplicated volume, carry the reparse-point attribute
	/// without being links, and skipping them left whole cloud folders out of the scan with no
	/// warning (ktsu-dev/FileDeduplicator#153).
	/// </summary>
	[TestMethod]
	public void OnlyAReparsePointWithALinkTargetIsTreatedAsALink()
	{
		Assert.IsTrue(FileScanner.IsLink(FileAttributes.ReparsePoint, () => "target"));
		Assert.IsTrue(FileScanner.IsLink(FileAttributes.ReparsePoint | FileAttributes.Directory, () => "target"));
		Assert.IsFalse(FileScanner.IsLink(FileAttributes.ReparsePoint, () => null));
		Assert.IsFalse(FileScanner.IsLink(FileAttributes.ReparsePoint | FileAttributes.Directory | FileAttributes.Offline, () => null));
		Assert.IsFalse(FileScanner.IsLink(FileAttributes.Normal, () => throw new AssertFailedException("A plain entry must not be resolved.")));
	}

	/// <summary>
	/// The walk must not drop reparse points by attribute alone, which is what hid cloud-synced
	/// folders: the attribute filter runs before any predicate, so a skipped folder is never entered
	/// (ktsu-dev/FileDeduplicator#153). Links are left out by <see cref="FileScanner.IsLink"/>.
	/// </summary>
	[TestMethod]
	public void WalkDoesNotSkipReparsePointsByAttribute() =>
		Assert.AreEqual((FileAttributes)0, FileScanner.WalkOptions.AttributesToSkip & FileAttributes.ReparsePoint);

	/// <summary>
	/// A named pipe must not reach the hasher. Opening one for reading blocks until a writer
	/// appears, so a single pipe anywhere in the tree hung every verb.
	/// </summary>
	[TestMethod]
	public void ScanLeavesOutANamedPipe()
	{
		// Arrange
		using TempTree tree = new();
		AbsoluteFilePath regular = tree.Write("regular.txt", "content");
		AbsoluteFilePath empty = tree.Write("nested/empty.txt", string.Empty);
		MakeNamedPipe(Path.Combine(tree.Root.WeakString, "nested", "pipe"));

		// Act
		IReadOnlyList<AbsoluteFilePath> files = FileScanner.ScanForFiles(tree.Root);

		// Assert -- regular files, including an empty one, are still found
		Assert.HasCount(2, files);
		Assert.Contains(regular, files);
		Assert.Contains(empty, files);
	}

	/// <summary>
	/// Scanning and hashing a tree that holds a named pipe must finish, which is what the user sees
	/// of the fix. A hang fails the test after a timeout rather than stalling the run.
	/// </summary>
	[TestMethod]
	public void ScanAndHashFinishWhenTheTreeHoldsANamedPipe()
	{
		// Arrange
		using TempTree tree = new();
		AbsoluteFilePath regular = tree.Write("a.txt", "a");
		MakeNamedPipe(Path.Combine(tree.Root.WeakString, "pipe"));

		// Act
		Task<Dictionary<AbsoluteFilePath, string>> pass = Task.Run(() => FileHasher.HashFiles(FileScanner.ScanForFiles(tree.Root)));
		bool finished = pass.Wait(TimeSpan.FromSeconds(30));

		// Assert
		Assert.IsTrue(finished, "Scanning and hashing did not finish, so the named pipe was opened.");
		Assert.ContainsSingle(pass.Result);
		Assert.IsTrue(pass.Result.ContainsKey(regular));
	}

	/// <summary>
	/// Identical content must hash identically regardless of the file's name or location.
	/// </summary>
	[TestMethod]
	public void IdenticalContentHashesIdenticallyRegardlessOfName()
	{
		// Arrange
		using TempTree tree = new();
		AbsoluteFilePath first = tree.Write("first.txt", "identical");
		AbsoluteFilePath second = tree.Write("nested/second-with-a-longer-name.txt", "identical");

		// Act
		string firstHash = FileHasher.ComputeHash(first);
		string secondHash = FileHasher.ComputeHash(second);

		// Assert
		Assert.AreEqual(firstHash, secondHash);
	}

	/// <summary>
	/// Differing content must hash differently, including a difference of a single character.
	/// </summary>
	[TestMethod]
	public void DifferingContentHashesDifferently()
	{
		// Arrange
		using TempTree tree = new();
		AbsoluteFilePath first = tree.Write("a.txt", "content");
		AbsoluteFilePath second = tree.Write("b.txt", "contenu");

		// Act & Assert
		Assert.AreNotEqual(FileHasher.ComputeHash(first), FileHasher.ComputeHash(second));
	}

	/// <summary>
	/// The hash is SHA-256 rendered as lowercase hex, which the console output slices to 12
	/// characters -- so it must be long enough for that slice and contain no uppercase.
	/// </summary>
	[TestMethod]
	public void HashIsLowercaseHexOfTheExpectedLength()
	{
		// Arrange
		using TempTree tree = new();
		AbsoluteFilePath file = tree.Write("a.txt", "content");

		// Act
		string hash = FileHasher.ComputeHash(file);

		// Assert
		Assert.HasCount(64, hash, "SHA-256 is 32 bytes, so 64 hex characters.");
		Assert.AreEqual(hash.ToLowerInvariant(), hash, "Callers slice this for display and compare it as-is.");
		Assert.IsTrue(hash.All(Uri.IsHexDigit), "Every character should be a hex digit.");
	}

	/// <summary>
	/// An empty file must hash to the well-known SHA-256 of zero bytes, rather than failing.
	/// </summary>
	[TestMethod]
	public void AnEmptyFileHashesToTheEmptySha256()
	{
		// Arrange
		using TempTree tree = new();
		AbsoluteFilePath empty = tree.Write("empty.txt", string.Empty);

		// Act
		string hash = FileHasher.ComputeHash(empty);

		// Assert
		Assert.AreEqual("e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855", hash);
	}

	/// <summary>
	/// The parallel hashing path must return one entry per input file, with the same values the
	/// single-file path produces.
	/// </summary>
	[TestMethod]
	public void ParallelHashingAgreesWithSingleFileHashing()
	{
		// Arrange
		using TempTree tree = new();
		List<AbsoluteFilePath> files =
		[
			tree.Write("a.txt", "one"),
			tree.Write("b.txt", "two"),
			tree.Write("c.txt", "one"),
			tree.Write("nested/d.txt", "three"),
		];

		// Act
		Dictionary<AbsoluteFilePath, string> hashes = FileHasher.HashFiles(files);

		// Assert
		Assert.HasCount(files.Count, hashes);
		foreach (AbsoluteFilePath file in files)
		{
			Assert.AreEqual(FileHasher.ComputeHash(file), hashes[file]);
		}
	}

	/// <summary>
	/// One file the process cannot read must not take the whole hashing pass down with it. Hashing
	/// runs under <c>Parallel.ForEach</c>, so an exception escaping the delegate surfaces as an
	/// <see cref="AggregateException"/> and discards the results every other thread had already
	/// produced.
	/// </summary>
	[TestMethod]
	public void HashingSkipsAnUnreadableFileAndStillHashesTheRest()
	{
		// Arrange
		using TempTree tree = new();
		AbsoluteFilePath readable = tree.Write("readable.txt", "one");
		AbsoluteFilePath alsoReadable = tree.Write("also-readable.txt", "two");

		// A directory standing in for a file: File.OpenRead throws UnauthorizedAccessException for
		// one on every platform and for every user. Denying permission on a real file would not --
		// a privileged process, root or an elevated CI runner, reads it anyway -- so that
		// arrangement would pass whether or not the exception is handled.
		string deniedPath = Path.Combine(tree.Root.WeakString, "denied");
		_ = Directory.CreateDirectory(deniedPath);
		AbsoluteFilePath unreadable = deniedPath.As<AbsoluteFilePath>();

		// Act
		Dictionary<AbsoluteFilePath, string> hashes = FileHasher.HashFiles([readable, alsoReadable, unreadable]);

		// Assert
		Assert.HasCount(2, hashes);
		Assert.AreEqual(FileHasher.ComputeHash(readable), hashes[readable]);
		Assert.AreEqual(FileHasher.ComputeHash(alsoReadable), hashes[alsoReadable]);
		Assert.IsFalse(hashes.ContainsKey(unreadable));
	}

	/// <summary>
	/// A file name the path type rejects but the file system accepts must be skipped, not abort the
	/// scan of the whole tree (ktsu-dev/FileDeduplicator#140).
	/// </summary>
	[TestMethod]
	public void ScanSkipsAFileWhoseNameThePathTypeRejects()
	{
		// Arrange
		using TempTree tree = new();
		AbsoluteFilePath a = tree.Write("a.txt", "x");
		AbsoluteFilePath b = tree.Write("b.txt", "x");
		WriteUnrepresentable(tree, "notes <draft>.txt");
		WriteUnrepresentable(tree, "left|right.txt");

		// Act
		IReadOnlyList<AbsoluteFilePath> files = FileScanner.ScanForFiles(tree.Root);

		// Assert
		CollectionAssert.AreEquivalent(new[] { a, b }, files.ToArray());
	}

	/// <summary>
	/// A path longer than the path type accepts must be skipped, not abort the scan of the whole
	/// tree. Deep <c>node_modules</c> and build output trees routinely have such paths.
	/// </summary>
	[TestMethod]
	public void ScanSkipsAFileWhosePathIsTooLongForThePathType()
	{
		// Arrange
		using TempTree tree = new();
		AbsoluteFilePath a = tree.Write("a.txt", "x");
		AbsoluteFilePath b = tree.Write("b.txt", "x");
		string deep = string.Join('/', Enumerable.Repeat(new string('d', 60), 5)) + "/long.txt";
		WriteUnrepresentable(tree, deep);

		// Act
		IReadOnlyList<AbsoluteFilePath> files = FileScanner.ScanForFiles(tree.Root);

		// Assert
		CollectionAssert.AreEquivalent(new[] { a, b }, files.ToArray());
	}

	/// <summary>
	/// Writes a file whose path <see cref="AbsoluteFilePath"/> rejects, which <see cref="TempTree.Write"/>
	/// cannot do because it hands back that type. Marks the test inconclusive where the file system
	/// refuses the path too, as Windows does for <c>&lt;</c> and <c>|</c>.
	/// </summary>
	/// <param name="tree">The tree to write into.</param>
	/// <param name="relativePath">Path relative to the tree's root, using forward slashes.</param>
	internal static void WriteUnrepresentable(TempTree tree, string relativePath)
	{
		string full = Path.Combine(tree.Root.WeakString, relativePath.Replace('/', Path.DirectorySeparatorChar));
		try
		{
			_ = Directory.CreateDirectory(Path.GetDirectoryName(full)!);
			File.WriteAllText(full, "unrepresentable");
		}
		catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
		{
			Assert.Inconclusive($"This file system does not accept {full}, so there is nothing to stage: {ex.Message}");
		}

		Assert.ThrowsExactly<ArgumentException>(full.As<AbsoluteFilePath>, $"{full} is representable, so it does not stage the case under test.");
	}

	/// <summary>
	/// Creates a named pipe with <c>mkfifo</c>, or marks the test inconclusive where there is none.
	/// </summary>
	/// <param name="path">Where to create the pipe.</param>
	private static void MakeNamedPipe(string path)
	{
		if (OperatingSystem.IsWindows())
		{
			Assert.Inconclusive("Windows keeps named pipes out of the file system, so there is nothing to stage.");
		}

		using Process mkfifo = Process.Start("mkfifo", [path]);
		mkfifo.WaitForExit();
		Assert.AreEqual(0, mkfifo.ExitCode, $"mkfifo could not create {path}.");
	}

	/// <summary>
	/// A file whose size no other file shares cannot have a duplicate, so it is never read.
	/// </summary>
	[TestMethod]
	public void HashPossibleDuplicatesSkipsFilesWithAUniqueSize()
	{
		// Arrange
		using TempTree tree = new();
		AbsoluteFilePath[] files =
		[
			tree.Write("one.txt", "a"),
			tree.Write("two.txt", "bb"),
			tree.Write("three.txt", "ccc"),
		];

		// Act
		Dictionary<AbsoluteFilePath, string> hashes = FileHasher.HashPossibleDuplicates(files, out IReadOnlyList<AbsoluteFilePath> uniqueSize);

		// Assert
		Assert.IsEmpty(hashes);
		CollectionAssert.AreEquivalent(files, uniqueSize.ToArray());
	}

	/// <summary>
	/// Files that share a size are hashed whatever their content, and empty files still group.
	/// </summary>
	[TestMethod]
	public void HashPossibleDuplicatesHashesEveryFileThatSharesASize()
	{
		// Arrange
		using TempTree tree = new();
		AbsoluteFilePath sameA = tree.Write("a.txt", "ab");
		AbsoluteFilePath sameB = tree.Write("b.txt", "cd");
		AbsoluteFilePath emptyA = tree.Write("x/__init__.py", "");
		AbsoluteFilePath emptyB = tree.Write("y/__init__.py", "");
		AbsoluteFilePath alone = tree.Write("alone.txt", "unique length");

		// Act
		Dictionary<AbsoluteFilePath, string> hashes = FileHasher.HashPossibleDuplicates([sameA, sameB, emptyA, emptyB, alone], out IReadOnlyList<AbsoluteFilePath> uniqueSize);

		// Assert
		CollectionAssert.AreEquivalent(new[] { sameA, sameB, emptyA, emptyB }, hashes.Keys.ToArray());
		CollectionAssert.AreEqual(new[] { alone }, uniqueSize.ToArray());
	}
}
