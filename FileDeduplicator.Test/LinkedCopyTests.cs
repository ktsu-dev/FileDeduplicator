// Copyright (c) 2023-2026 ktsu-dev contributors

namespace ktsu.FileDeduplicator.Test;

using ktsu.FileDeduplicator.Verbs;
using ktsu.Semantics.Paths;
using ktsu.Semantics.Strings;

using Microsoft.VisualStudio.TestTools.UnitTesting;

/// <summary>
/// Tests that a copy a link under the scanned root depends on is kept, so the link still resolves
/// after deduplication (ktsu-dev/FileDeduplicator#200).
/// </summary>
/// <remarks>
/// The walk neither scans nor follows links, so the keeper used to be chosen by name alone. A
/// <c>current</c> release pointer at <c>releases/v2/application.bin</c> lost to a shorter-named
/// backup copy, the copy it named was deleted, and the link was left pointing at nothing, with no
/// mention in DryRun or the confirmation listing.
/// </remarks>
[TestClass]
[DoNotParallelize]
public sealed class LinkedCopyTests
{
	private static void CreateFileLink(string link, string target)
	{
		try
		{
			_ = File.CreateSymbolicLink(link, target);
		}
		catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
		{
			Assert.Inconclusive($"This process cannot create a file symlink, so the link under test cannot be staged: {ex.Message}");
		}
	}

	private static void CreateDirectoryLink(string link, string target)
	{
		try
		{
			_ = Directory.CreateSymbolicLink(link, target);
		}
		catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
		{
			Assert.Inconclusive($"This process cannot create a directory symlink, so the link under test cannot be staged: {ex.Message}");
		}
	}

	private static string Run(BaseVerb verb, string stdin = "") => ConsoleCapture.Normalize(ConsoleCapture.Run(verb, stdin));

	/// <summary>
	/// The issue's repro: a file link at the copy with the longer name still resolves, with its
	/// content unchanged, after Deduplicate, and the shorter-named copy is the one deleted.
	/// </summary>
	[TestMethod]
	public void DeduplicateKeepsTheCopyAFileLinkPointsTo()
	{
		// Arrange
		using TempTree tree = new();
		AbsoluteFilePath linked = tree.Write("releases/v2/application.bin", "release payload");
		AbsoluteFilePath backup = tree.Write("backup/app.bin", "release payload");
		string current = Path.Combine(tree.Root.WeakString, "current");
		CreateFileLink(current, linked.WeakString);

		// Act
		string output = Run(new Deduplicate { PathString = tree.Root.WeakString }, "y");

		// Assert
		Assert.IsTrue(TempTree.Exists(linked), $"The copy the link points to was deleted, breaking {current}. Output was:\n{output}");
		Assert.IsFalse(TempTree.Exists(backup), $"The unlinked copy should have been the one deleted. Output was:\n{output}");
		Assert.AreEqual("release payload", File.ReadAllText(current), "The link no longer reads the content it did.");
		Assert.Contains($"KEEP: {linked} (linked from {current})", output, $"The listing did not say the kept copy is linked. Output was:\n{output}");
	}

	/// <summary>
	/// A directory link into the folder holding one copy protects that copy too.
	/// </summary>
	[TestMethod]
	public void DeduplicateKeepsTheCopyInsideADirectoryALinkPointsTo()
	{
		// Arrange
		using TempTree tree = new();
		AbsoluteFilePath linked = tree.Write("releases/v2/application.bin", "release payload");
		AbsoluteFilePath backup = tree.Write("backup/app.bin", "release payload");
		string latest = Path.Combine(tree.Root.WeakString, "latest");
		CreateDirectoryLink(latest, Path.GetDirectoryName(linked.WeakString)!);

		// Act
		string output = Run(new Deduplicate { PathString = tree.Root.WeakString }, "y");

		// Assert
		Assert.IsTrue(TempTree.Exists(linked), $"The copy under the linked directory was deleted, breaking {latest}. Output was:\n{output}");
		Assert.IsFalse(TempTree.Exists(backup), $"The unlinked copy should have been the one deleted. Output was:\n{output}");
	}

	/// <summary>
	/// When links lead to two copies of one group, deleting either breaks a link, so the group is
	/// left alone and the listing says why.
	/// </summary>
	[TestMethod]
	public void DeduplicateLeavesAGroupAloneWhenLinksLeadToSeveralCopies()
	{
		// Arrange
		using TempTree tree = new();
		AbsoluteFilePath first = tree.Write("releases/v1/application.bin", "release payload");
		AbsoluteFilePath second = tree.Write("releases/v2/application.bin", "release payload");
		AbsoluteFilePath other = tree.Write("a.txt", "something else");
		AbsoluteFilePath otherCopy = tree.Write("b/a.txt", "something else");
		CreateFileLink(Path.Combine(tree.Root.WeakString, "previous"), first.WeakString);
		CreateFileLink(Path.Combine(tree.Root.WeakString, "current"), second.WeakString);

		// Act
		string dryRun = Run(new DryRun { PathString = tree.Root.WeakString });
		string output = Run(new Deduplicate { PathString = tree.Root.WeakString }, "y");

		// Assert
		Assert.Contains("Links lead to more than one copy, so none is deleted:", dryRun, $"DryRun did not say why the group is kept. Output was:\n{dryRun}");
		Assert.IsTrue(TempTree.Exists(first), $"{first} was deleted though a link leads to it. Output was:\n{output}");
		Assert.IsTrue(TempTree.Exists(second), $"{second} was deleted though a link leads to it. Output was:\n{output}");
		Assert.IsTrue(TempTree.Exists(other), "The keeper of the unlinked group was deleted.");
		Assert.IsFalse(TempTree.Exists(otherCopy), $"The unlinked group was not deduplicated. Output was:\n{output}");
	}

	/// <summary>
	/// DryRun and Deduplicate name the same keeper for a linked group, so the preview stays true.
	/// </summary>
	[TestMethod]
	public void DryRunNamesTheLinkedCopyAsTheKeeper()
	{
		// Arrange
		using TempTree tree = new();
		AbsoluteFilePath linked = tree.Write("releases/v2/application.bin", "release payload");
		AbsoluteFilePath backup = tree.Write("backup/app.bin", "release payload");
		string current = Path.Combine(tree.Root.WeakString, "current");
		CreateFileLink(current, linked.WeakString);

		// Act
		string output = Run(new DryRun { PathString = tree.Root.WeakString });

		// Assert
		Assert.Contains($"KEEP: {linked} (linked from {current})", output, $"DryRun did not keep the linked copy. Output was:\n{output}");
		Assert.Contains($"DELETE: {backup}", output, $"DryRun did not delete the unlinked copy. Output was:\n{output}");
	}

	/// <summary>
	/// The scan still leaves links out of the files it returns, while recording each one.
	/// </summary>
	[TestMethod]
	public void ScanRecordsLinksWithoutScanningThem()
	{
		// Arrange
		using TempTree tree = new();
		AbsoluteFilePath real = tree.Write("dir/real.txt", "content");
		string fileLink = Path.Combine(tree.Root.WeakString, "file-link");
		string dirLink = Path.Combine(tree.Root.WeakString, "dir-link");
		CreateFileLink(fileLink, real.WeakString);
		CreateDirectoryLink(dirLink, Path.GetDirectoryName(real.WeakString)!);
		List<string> links = [];

		// Act
		IReadOnlyList<AbsoluteFilePath> files = FileScanner.ScanForFiles(tree.Root, links);

		// Assert
		Assert.ContainsSingle(files);
		CollectionAssert.AreEquivalent(new[] { fileLink, dirLink }, links);
		Assert.HasCount(2, LinkIndex.Build(links).LinksTo(real.WeakString.As<AbsoluteFilePath>()));
	}

	[TestMethod]
	public void DeduplicateKeepsTheCopyAGitFileLinkPointsTo()
	{
		using TempTree tree = new();
		AbsoluteFilePath linked = tree.Write("releases/v2/application.bin", "release payload");
		AbsoluteFilePath backup = tree.Write("backup/app.bin", "release payload");
		string gitLink = Path.Combine(tree.Root.WeakString, ".git");
		CreateFileLink(gitLink, linked.WeakString);

		string output = Run(new Deduplicate { PathString = tree.Root.WeakString }, "y");

		Assert.IsTrue(TempTree.Exists(linked), $"The copy the gitfile link points to was deleted. Output was:\n{output}");
		Assert.IsFalse(TempTree.Exists(backup), $"The unlinked copy should have been deleted. Output was:\n{output}");
		Assert.AreEqual("release payload", File.ReadAllText(gitLink));
	}
}
