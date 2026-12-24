// Copyright (c) 2023-2026 ktsu-dev contributors

namespace ktsu.FileDeduplicator.Test;

using System.Diagnostics;

using ktsu.FileDeduplicator.Verbs;
using ktsu.Semantics.Paths;
using ktsu.Semantics.Strings;

using Microsoft.VisualStudio.TestTools.UnitTesting;

/// <summary>
/// Tests that one file reached at two paths -- a hardlink or a bind mount -- is never treated as a
/// duplicate of itself, and above all is never deleted as one.
/// </summary>
/// <remarks>
/// Through a bind mount, the "other copy" is the keeper's own directory entry, so deleting it
/// deletes the only copy of the data, and the keeper re-hash cannot catch it. Through a hardlink,
/// deleting it removes a name from a snapshot while reclaiming nothing.
/// </remarks>
[TestClass]
[DoNotParallelize]
public sealed class SameFileTests
{
	/// <summary>
	/// Two hardlinks to one file share an identity, and two files with the same content do not.
	/// </summary>
	[TestMethod]
	public void HardlinksShareAnIdentityAndCopiesDoNot()
	{
		// Arrange
		using TempTree tree = new();
		AbsoluteFilePath original = tree.Write("original.txt", "content");
		AbsoluteFilePath copy = tree.Write("copy.txt", "content");
		AbsoluteFilePath link = MakeHardLink(tree, original, "link.txt");

		// Act
		Assert.IsTrue(FileIdentity.TryGet(original.WeakString, out FileIdentity originalIdentity));
		Assert.IsTrue(FileIdentity.TryGet(copy.WeakString, out FileIdentity copyIdentity));
		Assert.IsTrue(FileIdentity.TryGet(link.WeakString, out FileIdentity linkIdentity));

		// Assert
		Assert.AreEqual(originalIdentity, linkIdentity);
		Assert.AreNotEqual(originalIdentity, copyIdentity);
	}

	/// <summary>
	/// The index read on Unix is the inode number <c>ls -i</c> reports, which pins the offset the
	/// identity is read from in the runtime's file status structure.
	/// </summary>
	[TestMethod]
	[OSCondition(OperatingSystems.Linux | OperatingSystems.OSX)]
	public void TheUnixIndexIsTheInodeNumber()
	{
		// Arrange
		using TempTree tree = new();
		AbsoluteFilePath file = tree.Write("file.txt", "content");

		// Act
		Assert.IsTrue(FileIdentity.TryGet(file.WeakString, out FileIdentity identity));
		string listing = RunTool("ls", "-i", file.WeakString);

		// Assert
		Assert.AreEqual(ulong.Parse(listing.Trim().Split(' ')[0], System.Globalization.CultureInfo.InvariantCulture), identity.Index);
	}

	/// <summary>
	/// A missing file has no identity, rather than throwing.
	/// </summary>
	[TestMethod]
	public void AMissingFileHasNoIdentity()
	{
		using TempTree tree = new();

		Assert.IsFalse(FileIdentity.TryGet(Path.Combine(tree.Root.WeakString, "absent.txt"), out _));
	}

	/// <summary>
	/// A file and its hardlink are one file, so they do not form a duplicate group.
	/// </summary>
	[TestMethod]
	public void AHardlinkIsNotADuplicateOfItsOwnFile()
	{
		// Arrange
		using TempTree tree = new();
		AbsoluteFilePath original = tree.Write("original.txt", "content");
		AbsoluteFilePath link = MakeHardLink(tree, original, "nested/link.txt");

		// Act
		IReadOnlyList<DuplicateGroup> duplicates = Deduplicator.FindDuplicates(
			Deduplicator.GroupByHash(FileHasher.HashFiles([original, link])));

		// Assert
		Assert.IsEmpty(duplicates);
	}

	/// <summary>
	/// A hardlink in a group with a genuine copy is collapsed into its file, so the group holds the
	/// file once and the genuine copy once.
	/// </summary>
	[TestMethod]
	public void AHardlinkIsCollapsedIntoItsFileAlongsideAGenuineCopy()
	{
		// Arrange
		using TempTree tree = new();
		AbsoluteFilePath original = tree.Write("a.txt", "content");
		AbsoluteFilePath link = MakeHardLink(tree, original, "linked.txt");
		AbsoluteFilePath copy = tree.Write("copy.txt", "content");

		// Act
		IReadOnlyList<DuplicateGroup> duplicates = Deduplicator.FindDuplicates(
			Deduplicator.GroupByHash(FileHasher.HashFiles([original, link, copy])));

		// Assert
		Assert.HasCount(1, duplicates);
		CollectionAssert.AreEquivalent(new[] { original, copy }, duplicates[0].Files);
	}

	/// <summary>
	/// Stats counts a file and its hardlink as one file: no duplicate, and its size once.
	/// </summary>
	[TestMethod]
	public void StatsCountsAFileAndItsHardlinkAsOneFile()
	{
		// Arrange
		using TempTree tree = new();
		AbsoluteFilePath original = tree.Write("a.txt", "hello\n");
		_ = MakeHardLink(tree, original, "b.txt");
		_ = tree.Write("c.txt", "world-unique-123\n");

		// Act
		string output = ConsoleCapture.Normalize(ConsoleCapture.Run(new Stats { PathString = tree.Root.WeakString }));

		// Assert -- 6 B for a.txt once, plus 17 B for c.txt
		Assert.Contains("Total files: 3", output);
		Assert.Contains("Total size: 23 B", output);
		Assert.Contains("Unique files: 2", output);
		Assert.Contains("Duplicate files: 0", output);
		Assert.Contains("Duplicate groups: 0", output);
		Assert.Contains("Extra paths to the same file (counted once): 1", output);
	}

	/// <summary>
	/// With a genuine copy and a hardlink pair, Stats' duplicate count agrees with its own extension
	/// breakdown and with what DryRun would delete.
	/// </summary>
	[TestMethod]
	public void StatsAgreesWithDryRunForACopyAndAHardlinkPair()
	{
		// Arrange
		using TempTree tree = new();
		_ = tree.Write("k.bin", "duplicate content");
		AbsoluteFilePath copy = tree.Write("sub/copy-long-name.bin", "duplicate content");
		_ = MakeHardLink(tree, copy, "sub/copy-long-name-2.bin");

		// Act
		string stats = ConsoleCapture.Normalize(ConsoleCapture.Run(new Stats { PathString = tree.Root.WeakString }));
		string dryRun = ConsoleCapture.Normalize(ConsoleCapture.Run(new DryRun { PathString = tree.Root.WeakString }));

		// Assert -- two 17-byte files on disk, one of them redundant
		Assert.Contains("Total size: 34 B", stats);
		Assert.Contains("Duplicate files: 1", stats);
		Assert.Contains("Duplicate groups: 1", stats);
		Assert.Contains(".bin: 1 file(s)", stats);
		Assert.Contains("Files to delete: 1", dryRun);
	}

	/// <summary>
	/// The deletion loop refuses a path that leads to the keeper's own file, whatever grouping it is
	/// handed, and reports it instead.
	/// </summary>
	[TestMethod]
	public void DeletionSkipsAPathThatLeadsToTheKeeper()
	{
		// Arrange -- a group built by hand, bypassing the collapse in FindDuplicates
		using TempTree tree = new();
		AbsoluteFilePath keeper = tree.Write("a.txt", "content");
		AbsoluteFilePath link = MakeHardLink(tree, keeper, "longer-name.txt");
		string hash = FileHasher.HashFiles([keeper])[keeper];
		DuplicateGroup group = new(hash, [keeper, link], "content".Length);

		// Act
		DeduplicationResult result = Deduplicator.DeleteDuplicates([group], tree.Root);

		// Assert
		Assert.AreEqual(0, result.DeletedCount);
		Assert.AreEqual(0, result.BytesReclaimed);
		Assert.IsTrue(TempTree.Exists(keeper));
		Assert.IsTrue(TempTree.Exists(link));
		Assert.HasCount(1, result.SkippedFiles);
		Assert.AreEqual(link, result.SkippedFiles[0].Path);
		Assert.Contains("same file as the copy being kept", result.SkippedFiles[0].Reason);
	}

	/// <summary>
	/// The issue's reproduction: one directory visible at two paths through a bind mount. The run
	/// ends with the file still present, nothing deleted and nothing reported as reclaimed.
	/// </summary>
	[TestMethod]
	public void DeduplicateLeavesAFileReachedThroughABindMountAlone()
	{
		// Arrange
		using TempTree tree = new();
		AbsoluteFilePath important = tree.Write("real/important.txt", "only copy of important data");
		string view = Path.Combine(tree.Root.WeakString, "view");
		_ = Directory.CreateDirectory(view);
		BindMount(Path.Combine(tree.Root.WeakString, "real"), view);

		try
		{
			// Act
			string output = ConsoleCapture.Normalize(ConsoleCapture.Run(new Deduplicate { PathString = tree.Root.WeakString }, "y"));
			string dryRun = ConsoleCapture.Normalize(ConsoleCapture.Run(new DryRun { PathString = tree.Root.WeakString }));

			// Assert
			Assert.IsTrue(TempTree.Exists(important), $"The only copy was deleted. Output was:\n{output}");
			Assert.AreEqual("only copy of important data", File.ReadAllText(important.WeakString));
			Assert.DoesNotContain("Deleted:", output);
			Assert.Contains("No duplicate files found.", output);
			Assert.Contains("No duplicate files found.", dryRun);
		}
		finally
		{
			_ = RunTool("umount", view);
		}
	}

	/// <summary>
	/// A directory on another file system under the root -- a FUSE pass-through such as bindfs or
	/// mergerfs, or a loopback network mount -- can show the files of the disk it is layered on
	/// under another device number, which the same-file check cannot see through. The walk stays on
	/// the root's file system, names the mount point it skipped, and deletes nothing in it
	/// (ktsu-dev/FileDeduplicator#227). A tmpfs mount stands in for the other file system.
	/// </summary>
	[TestMethod]
	public void DeduplicateDoesNotDescendIntoAnotherFileSystem()
	{
		// Arrange
		using TempTree tree = new();
		AbsoluteFilePath onDisk = tree.Write("disk1/photo.jpg", "only copy of the photo");
		string pool = Path.Combine(tree.Root.WeakString, "pool");
		_ = Directory.CreateDirectory(pool);
		MountTmpfs(pool);

		try
		{
			string inPool = Path.Combine(pool, "photo.jpg");
			File.WriteAllText(inPool, "only copy of the photo");

			// Act
			string output = ConsoleCapture.Normalize(ConsoleCapture.Run(new Deduplicate { PathString = tree.Root.WeakString }, "y"));
			string stats = ConsoleCapture.Normalize(ConsoleCapture.Run(new Stats { PathString = tree.Root.WeakString }));

			// Assert
			Assert.IsTrue(TempTree.Exists(onDisk), $"A copy was deleted across a file-system boundary. Output was:\n{output}");
			Assert.IsTrue(File.Exists(inPool), $"A copy was deleted across a file-system boundary. Output was:\n{output}");
			Assert.DoesNotContain("Deleted:", output);
			Assert.Contains("No duplicate files found.", output);
			Assert.Contains("another file system", output, $"The skipped mount point was not named. Output was:\n{output}");
			Assert.Contains("pool", output, $"The skipped mount point was not named. Output was:\n{output}");
			Assert.Contains("another file system", stats, $"Stats did not name the skipped mount point. Output was:\n{stats}");
		}
		finally
		{
			_ = RunTool("umount", pool);
		}
	}

	/// <summary>
	/// The deletion loop refuses a copy on another file system from the keeper, whatever grouping
	/// it is handed, because through a pass-through mount it may be the keeper's own file
	/// (ktsu-dev/FileDeduplicator#227).
	/// </summary>
	[TestMethod]
	public void DeletionSkipsACopyOnAnotherFileSystemFromTheKeeper()
	{
		// Arrange -- a group built by hand, bypassing the walk's file-system boundary
		using TempTree tree = new();
		AbsoluteFilePath keeper = tree.Write("a.txt", "content");
		string pool = Path.Combine(tree.Root.WeakString, "pool");
		_ = Directory.CreateDirectory(pool);
		MountTmpfs(pool);

		try
		{
			string copyPath = Path.Combine(pool, "longer-name.txt");
			File.WriteAllText(copyPath, "content");
			AbsoluteFilePath copy = copyPath.As<AbsoluteFilePath>();
			string hash = FileHasher.HashFiles([keeper])[keeper];
			DuplicateGroup group = new(hash, [keeper, copy], "content".Length);

			// Act
			DeduplicationResult result = Deduplicator.DeleteDuplicates([group], tree.Root);

			// Assert
			Assert.AreEqual(0, result.DeletedCount);
			Assert.IsTrue(TempTree.Exists(keeper));
			Assert.IsTrue(File.Exists(copyPath), "A copy on another file system from the keeper was deleted.");
			Assert.ContainsSingle(result.SkippedFiles);
			Assert.Contains("different file system", result.SkippedFiles[0].Reason);
		}
		finally
		{
			_ = RunTool("umount", pool);
		}
	}

	/// <summary>
	/// The walk leaves out a folder whose device differs from the root's and names it, whatever
	/// the folder is, so the boundary is tested on every runner without mounting anything
	/// (ktsu-dev/FileDeduplicator#227).
	/// </summary>
	[TestMethod]
	public void TheScanLeavesOutAndNamesAFolderOnAnotherDevice()
	{
		// Arrange -- "pool" reports another device than everything else
		using TempTree tree = new();
		AbsoluteFilePath onDisk = tree.Write("disk1/photo.jpg", "pixels");
		_ = tree.Write("pool/photo.jpg", "pixels");
		AbsoluteFilePath nested = tree.Write("disk1/nested/other.jpg", "other pixels");
		string pool = Path.Combine(tree.Root.WeakString, "pool");
		ulong? FakeDevice(string directory) =>
			string.Equals(Path.TrimEndingDirectorySeparator(directory), pool, StringComparison.Ordinal) ? 2UL : 1UL;

		// Act
		IReadOnlyList<AbsoluteFilePath> files = [];
		string output = ConsoleCapture.Normalize(ConsoleCapture.Run(
			_ =>
			{
				files = FileScanner.ScanForFiles(tree.Root, FakeDevice);
				return 0;
			},
			string.Empty,
			out _));

		// Assert
		CollectionAssert.AreEquivalent(new[] { onDisk, nested }, files.ToArray());
		Assert.Contains("another file system", output);
		Assert.Contains("pool", output);
	}

	/// <summary>
	/// Without a root device to compare, as on Windows, the walk descends everywhere.
	/// </summary>
	[TestMethod]
	public void WithNoRootDeviceEveryFolderIsScanned()
	{
		// Arrange
		List<string> skipped = [];

		// Act and assert
		Assert.IsTrue(FileScanner.StaysOnRootFileSystem("/any/where", null, _ => 7UL, skipped));
		Assert.IsTrue(FileScanner.StaysOnRootFileSystem("/any/where", 7UL, _ => null, skipped));
		Assert.IsTrue(FileScanner.StaysOnRootFileSystem("/any/where", 7UL, _ => 7UL, skipped));
		Assert.IsEmpty(skipped);
	}

	/// <summary>
	/// The real device lookup gives one device for a folder and its subfolder on Unix, and none on
	/// Windows, where mounted volumes are reached through reparse points instead.
	/// </summary>
	[TestMethod]
	public void AFolderAndItsSubfolderReportTheSameDevice()
	{
		// Arrange
		using TempTree tree = new();
		_ = tree.Write("sub/a.txt", "a");

		// Act
		ulong? root = FileScanner.DeviceOf(tree.Root.WeakString);
		ulong? sub = FileScanner.DeviceOf(Path.Combine(tree.Root.WeakString, "sub"));

		// Assert
		if (OperatingSystem.IsWindows())
		{
			Assert.IsNull(root);
		}
		else
		{
			Assert.IsNotNull(root);
			Assert.AreEqual(root, sub);
		}
	}

	/// <summary>
	/// The delete-time guard compares the copy's device with the keeper's
	/// (ktsu-dev/FileDeduplicator#227).
	/// </summary>
	[TestMethod]
	public void ACopyIsOnAnotherFileSystemOnlyWhenItsDeviceDiffers()
	{
		// Arrange
		using TempTree tree = new();
		AbsoluteFilePath file = tree.Write("a.txt", "content");
		Assert.IsTrue(FileIdentity.TryGet(file.WeakString, out FileIdentity identity));

		// Act and assert
		Assert.IsFalse(Deduplicator.IsOnAnotherFileSystem(file, identity));
		Assert.IsTrue(Deduplicator.IsOnAnotherFileSystem(file, identity with { Device = identity.Device + 1 }));
		Assert.IsFalse(Deduplicator.IsOnAnotherFileSystem(Path.Combine(tree.Root.WeakString, "missing.txt").As<AbsoluteFilePath>(), identity));
	}

	private static void MountTmpfs(string target)
	{
		if (!OperatingSystem.IsLinux())
		{
			Assert.Inconclusive("tmpfs mounts are a Linux feature.");
		}

		using Process mount = Process.Start(new ProcessStartInfo("mount", ["-t", "tmpfs", "-o", "size=1m", "tmpfs", target])
		{
			RedirectStandardError = true,
			RedirectStandardOutput = true,
		})!;
		mount.WaitForExit();

		if (mount.ExitCode != 0)
		{
			Assert.Inconclusive($"Could not mount a tmpfs at {target} (mount needs root): {mount.StandardError.ReadToEnd()}");
		}
	}

	private static AbsoluteFilePath MakeHardLink(TempTree tree, AbsoluteFilePath target, string relativePath)
	{
		string link = Path.Combine(tree.Root.WeakString, relativePath.Replace('/', Path.DirectorySeparatorChar));
		_ = Directory.CreateDirectory(Path.GetDirectoryName(link)!);

		_ = OperatingSystem.IsWindows()
			? RunTool("cmd", "/c", "mklink", "/H", link, target.WeakString)
			: RunTool("ln", target.WeakString, link);

		Assert.IsTrue(File.Exists(link), $"Could not create a hardlink at {link}.");
		return link.As<AbsoluteFilePath>();
	}

	private static void BindMount(string source, string target)
	{
		if (!OperatingSystem.IsLinux())
		{
			Assert.Inconclusive("Bind mounts are a Linux feature.");
		}

		using Process mount = Process.Start(new ProcessStartInfo("mount", ["--bind", source, target])
		{
			RedirectStandardError = true,
			RedirectStandardOutput = true,
		})!;
		mount.WaitForExit();

		if (mount.ExitCode != 0)
		{
			Assert.Inconclusive($"Could not bind-mount {source} (mount needs root): {mount.StandardError.ReadToEnd()}");
		}
	}

	private static string RunTool(string fileName, params string[] arguments)
	{
		using Process process = Process.Start(new ProcessStartInfo(fileName, arguments)
		{
			RedirectStandardOutput = true,
			RedirectStandardError = true,
		})!;
		string output = process.StandardOutput.ReadToEnd();
		process.WaitForExit();
		return output;
	}
}
