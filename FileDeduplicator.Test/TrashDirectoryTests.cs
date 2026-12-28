// Copyright (c) 2023-2026 ktsu-dev contributors

namespace ktsu.FileDeduplicator.Test;

using ktsu.FileDeduplicator.Verbs;
using ktsu.Semantics.Paths;

using Microsoft.VisualStudio.TestTools.UnitTesting;

/// <summary>
/// Tests that Trash and Recycle Bin folders under the root are never scanned, so a trashed copy is
/// never kept in place of the real file.
/// </summary>
/// <remarks>
/// The keeper rule prefers the shortest name, then the first path, so a copy under <c>.Trash</c> or a
/// Recycle Bin's <c>$RX7Q2.jpg</c> was kept and the real file deleted, and emptying the Trash then
/// lost it for good (ktsu-dev/FileDeduplicator#210).
/// </remarks>
[TestClass]
[DoNotParallelize]
public sealed class TrashDirectoryTests
{
	[TestMethod]
	[DataRow(".local/share/Trash/files")]
	[DataRow(".Trash-1000")]
	[DataRow(".Trash")]
	[DataRow(".Trashes/501")]
	[DataRow("$RECYCLE.BIN/S-1-5-21-1")]
	[DataRow("$Recycle.Bin/S-1-5-21-1")]
	[DataRow("RECYCLER/S-1-5-21-1")]
	public void TheScanSkipsTrashDirectories(string trash)
	{
		// Arrange
		using TempTree tree = new();
		AbsoluteFilePath outside = tree.Write("Pictures/wedding.jpg", "photo");
		_ = tree.Write($"{trash}/wedding.jpg", "photo");

		// Act
		IReadOnlyList<AbsoluteFilePath> files = FileScanner.ScanForFiles(tree.Root);

		// Assert
		CollectionAssert.AreEquivalent(new[] { outside }, files.ToArray());
	}

	[TestMethod]
	[DataRow("Trash")]
	[DataRow("share/Trash")]
	[DataRow("recycler")]
	[DataRow(".Trash-")]
	[DataRow(".Trash-old")]
	[DataRow(".Trash-1000x")]
	public void TheScanReadsFoldersWhoseNamesOnlyResembleTrash(string folder)
	{
		// Arrange -- a user's own "Trash" or "recycler" folder is an ordinary folder
		using TempTree tree = new();
		AbsoluteFilePath[] expected =
		[
			tree.Write($"{folder}/a.txt", "content"),
			tree.Write("a.txt", "content"),
		];

		// Act
		IReadOnlyList<AbsoluteFilePath> files = FileScanner.ScanForFiles(tree.Root);

		// Assert
		CollectionAssert.AreEquivalent(expected, files.ToArray());
	}

	[TestMethod]
	public void DeduplicateKeepsTheRealFilesWhenTheirOnlyCopiesAreInTheTrash()
	{
		// Arrange -- the repro from ktsu-dev/FileDeduplicator#210
		using TempTree tree = new();
		AbsoluteFilePath pictures = tree.Write("Pictures/wedding.jpg", "the wedding photo");
		AbsoluteFilePath homeTrash = tree.Write(".local/share/Trash/files/wedding.jpg", "the wedding photo");
		AbsoluteFilePath photos = tree.Write("D/Photos/Wedding 2019.jpg", "another wedding photo");
		AbsoluteFilePath recycleBin = tree.Write("D/$RECYCLE.BIN/S-1-5-21-1/$RX7Q2.jpg", "another wedding photo");

		// Act
		string output = ConsoleCapture.Normalize(ConsoleCapture.Run(new Deduplicate { PathString = tree.Root.WeakString }, "y"));

		// Assert
		Assert.IsTrue(TempTree.Exists(pictures), $"The Pictures copy was deleted. Output was:\n{output}");
		Assert.IsTrue(TempTree.Exists(photos), $"The Photos copy was deleted. Output was:\n{output}");
		Assert.IsTrue(TempTree.Exists(homeTrash), $"The trashed copy was deleted. Output was:\n{output}");
		Assert.IsTrue(TempTree.Exists(recycleBin), $"The recycled copy was deleted. Output was:\n{output}");
		Assert.DoesNotContain(homeTrash.WeakString, output, $"The run reported a path inside the Trash. Output was:\n{output}");
		Assert.DoesNotContain(recycleBin.WeakString, output, $"The run reported a path inside the Recycle Bin. Output was:\n{output}");
	}

	[TestMethod]
	public void DeduplicateStillDeletesDuplicatesOutsideTheTrash()
	{
		// Arrange
		using TempTree tree = new();
		AbsoluteFilePath trashed = tree.Write(".Trash-1000/files/a.txt", "a real duplicate");
		AbsoluteFilePath keeper = tree.Write("docs/a.txt", "a real duplicate");
		AbsoluteFilePath copy = tree.Write("docs/copy-of-a.txt", "a real duplicate");

		// Act
		string output = ConsoleCapture.Normalize(ConsoleCapture.Run(new Deduplicate { PathString = tree.Root.WeakString }, "y"));

		// Assert
		Assert.IsTrue(TempTree.Exists(keeper), $"The kept copy was deleted. Output was:\n{output}");
		Assert.IsFalse(TempTree.Exists(copy), $"The duplicate outside the Trash was not deleted. Output was:\n{output}");
		Assert.IsTrue(TempTree.Exists(trashed), $"The trashed copy was deleted. Output was:\n{output}");
	}
}
