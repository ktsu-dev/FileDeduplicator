// Copyright (c) 2023-2026 ktsu-dev contributors

namespace ktsu.FileDeduplicator.Test;

using ktsu.FileDeduplicator.Verbs;
using ktsu.Semantics.Paths;
using ktsu.Semantics.Strings;

using Microsoft.VisualStudio.TestTools.UnitTesting;

/// <summary>
/// Tests that version-control metadata under the root is never scanned, reported or deleted.
/// </summary>
/// <remarks>
/// Every branch ref in <c>.git/refs/heads</c> that points at the same commit has the same 41 bytes,
/// so a deduplicator that walks into <c>.git</c> deletes branches (ktsu-dev/FileDeduplicator#192).
/// </remarks>
[TestClass]
[DoNotParallelize]
public sealed class VersionControlMetadataTests
{
	private const string BranchTip = "0123456789abcdef0123456789abcdef01234567\n";

	[TestMethod]
	[DataRow(".git")]
	[DataRow(".svn")]
	[DataRow(".hg")]
	[DataRow(".bzr")]
	[DataRow("CVS")]
	[DataRow("_darcs")]
	[DataRow(".GIT")]
	public void TheScanSkipsVersionControlMetadataDirectories(string metadata)
	{
		// Arrange
		using TempTree tree = new();
		AbsoluteFilePath outside = tree.Write("proj/readme.txt", "content");
		_ = tree.Write($"proj/{metadata}/refs/heads/a", BranchTip);
		_ = tree.Write($"proj/{metadata}/refs/heads/b", BranchTip);

		// Act
		IReadOnlyList<AbsoluteFilePath> files = FileScanner.ScanForFiles(tree.Root);

		// Assert
		CollectionAssert.AreEquivalent(new[] { outside }, files.ToArray());
	}

	[TestMethod]
	public void TheScanStillReadsFilesWhoseNamesOnlyResembleMetadata()
	{
		// Arrange -- ".github" or "x.git" are ordinary directories, and ".gitignore" an ordinary file
		using TempTree tree = new();
		AbsoluteFilePath[] expected =
		[
			tree.Write(".github/workflows/ci.yml", "on: push\n"),
			tree.Write("mirror.git/HEAD", "ref: refs/heads/main\n"),
			tree.Write(".gitignore", "bin/\n"),
		];

		// Act
		IReadOnlyList<AbsoluteFilePath> files = FileScanner.ScanForFiles(tree.Root);

		// Assert
		CollectionAssert.AreEquivalent(expected, files.ToArray());
	}

	[TestMethod]
	[DataRow(".git")]
	[DataRow(".GIT")]
	public void TheScanSkipsAGitFile(string gitfile)
	{
		// Arrange -- the pointer a submodule or worktree leaves in place of a .git directory
		using TempTree tree = new();
		AbsoluteFilePath outside = tree.Write("proj/readme.txt", "content");
		_ = tree.Write($"proj/lib/{gitfile}", "gitdir: ../.git/modules/lib\n");
		_ = tree.Write($"worktree/{gitfile}", "gitdir: /elsewhere/.git/worktrees/w\n");

		// Act
		IReadOnlyList<AbsoluteFilePath> files = FileScanner.ScanForFiles(tree.Root);

		// Assert
		CollectionAssert.AreEquivalent(new[] { outside }, files.ToArray());
	}

	[TestMethod]
	public void DeduplicateLeavesTheSubmoduleGitfilesOfTwoClonesAlone()
	{
		// Arrange -- the reproduction from ktsu-dev/FileDeduplicator#220: git writes a submodule's
		// gitfile with a relative path, so two clones of one project hold identical copies
		using TempTree tree = new();
		AbsoluteFilePath original = tree.Write("proj/lib/.git", "gitdir: ../.git/modules/lib\n");
		AbsoluteFilePath copy = tree.Write("proj-copy/lib/.git", "gitdir: ../.git/modules/lib\n");

		// Act
		string output = ConsoleCapture.Normalize(ConsoleCapture.Run(new Deduplicate { PathString = tree.Root.WeakString }, "y"));

		// Assert
		Assert.IsTrue(TempTree.Exists(original), $"proj/lib/.git was deleted. Output was:\n{output}");
		Assert.IsTrue(TempTree.Exists(copy), $"proj-copy/lib/.git was deleted. Output was:\n{output}");
		Assert.DoesNotContain(".git", output, $"The run reported a gitfile. Output was:\n{output}");
	}

	[TestMethod]
	[DataRow("cvs")]
	[DataRow("Cvs")]
	[DataRow("cVS")]
	[DataRow("_DARCS")]
	[DataRow("_Darcs")]
	public void TheScanReadsAUserFolderNamedLikeCvsOrDarcsInAnotherCase(string folder)
	{
		// Arrange -- CVS only ever writes "CVS" and darcs only "_darcs" (ktsu-dev/FileDeduplicator#211)
		using TempTree tree = new();
		AbsoluteFilePath[] expected =
		[
			tree.Write($"receipts/{folder}/r1.pdf", "receipt"),
			tree.Write($"receipts/{folder}/r1-copy.pdf", "receipt"),
			tree.Write("receipts/Walgreens/x.pdf", "receipt"),
		];

		// Act
		IReadOnlyList<AbsoluteFilePath> files = FileScanner.ScanForFiles(tree.Root);

		// Assert
		CollectionAssert.AreEquivalent(expected, files.ToArray());
	}

	[TestMethod]
	public void ScanReportsTheCopiesInALowercaseCvsFolder()
	{
		// Arrange -- the reproduction from ktsu-dev/FileDeduplicator#211
		using TempTree tree = new();
		AbsoluteFilePath first = tree.Write("receipts/cvs/r1.pdf", "receipt");
		AbsoluteFilePath second = tree.Write("receipts/cvs/r1-copy.pdf", "receipt");
		AbsoluteFilePath third = tree.Write("receipts/Walgreens/x.pdf", "receipt");

		// Act
		string output = ConsoleCapture.Normalize(ConsoleCapture.Run(new Scan { PathString = tree.Root.WeakString }, string.Empty));

		// Assert
		Assert.Contains("Found 3 file(s).", output, $"Scan did not find every file. Output was:\n{output}");
		Assert.Contains(first.WeakString, output, $"Scan missed a copy in cvs/. Output was:\n{output}");
		Assert.Contains(second.WeakString, output, $"Scan missed a copy in cvs/. Output was:\n{output}");
		Assert.Contains(third.WeakString, output, $"Scan missed the copy outside cvs/. Output was:\n{output}");
	}

	[TestMethod]
	[DataRow("srv/project.git")]
	[DataRow("mirror")]
	[DataRow(".cfg")]
	public void TheScanSkipsABareGitRepositoryWhateverItsName(string bare)
	{
		// Arrange -- a bare repository keeps HEAD, objects/ and refs/ directly in a folder of any name
		using TempTree tree = new();
		AbsoluteFilePath outside = tree.Write("readme.txt", "content");
		_ = tree.Write($"{bare}/HEAD", "ref: refs/heads/main\n");
		_ = tree.Write($"{bare}/objects/info/packs", "\n");
		_ = tree.Write($"{bare}/refs/heads/main", BranchTip);
		_ = tree.Write($"{bare}/refs/heads/dev", BranchTip);

		// Act
		IReadOnlyList<AbsoluteFilePath> files = FileScanner.ScanForFiles(tree.Root);

		// Assert
		CollectionAssert.AreEquivalent(new[] { outside }, files.ToArray());
	}

	[TestMethod]
	public void TheScanStillReadsAFolderThatHasOnlyPartOfAGitDirectoryLayout()
	{
		// Arrange -- HEAD and refs/ without objects/ is not a gitdir, whatever the folder is called
		using TempTree tree = new();
		AbsoluteFilePath[] expected =
		[
			tree.Write("notes.git/HEAD", "ref: refs/heads/main\n"),
			tree.Write("notes.git/refs/heads/a", BranchTip),
			tree.Write("notes.git/refs/heads/b", BranchTip),
		];

		// Act
		IReadOnlyList<AbsoluteFilePath> files = FileScanner.ScanForFiles(tree.Root);

		// Assert
		CollectionAssert.AreEquivalent(expected, files.ToArray());
	}

	[TestMethod]
	public void DeduplicateLeavesTheBranchesOfABareRepositoryAlone()
	{
		// Arrange -- the reproduction from ktsu-dev/FileDeduplicator#198
		using TempTree tree = new();
		_ = tree.Write("srv/project.git/HEAD", "ref: refs/heads/main\n");
		_ = tree.Write("srv/project.git/objects/info/packs", "\n");
		AbsoluteFilePath main = tree.Write("srv/project.git/refs/heads/main", BranchTip);
		AbsoluteFilePath dev = tree.Write("srv/project.git/refs/heads/dev", BranchTip);

		// Act
		string output = ConsoleCapture.Normalize(ConsoleCapture.Run(new Deduplicate { PathString = tree.Root.WeakString }, "y"));

		// Assert
		Assert.IsTrue(TempTree.Exists(main), $"refs/heads/main was deleted. Output was:\n{output}");
		Assert.IsTrue(TempTree.Exists(dev), $"refs/heads/dev was deleted. Output was:\n{output}");
		Assert.DoesNotContain("project.git", output, $"The run reported a path inside the bare repository. Output was:\n{output}");
	}

	[TestMethod]
	public void DeduplicateDeletesOnlyTheDuplicatesOutsideGitMetadata()
	{
		// Arrange
		using TempTree tree = new();
		AbsoluteFilePath[] refs =
		[
			tree.Write("proj/.git/refs/heads/main", BranchTip),
			tree.Write("proj/.git/refs/heads/feature", BranchTip),
			tree.Write("proj/.git/refs/heads/release", BranchTip),
			tree.Write("proj/.git/logs/HEAD", "reflog line\n"),
			tree.Write("proj/.git/logs/refs/heads/main", "reflog line\n"),
		];
		AbsoluteFilePath keeper = tree.Write("proj/a.txt", "a real duplicate");
		AbsoluteFilePath copy = tree.Write("proj/copy-of-a.txt", "a real duplicate");

		// Act
		string output = ConsoleCapture.Normalize(ConsoleCapture.Run(new Deduplicate { PathString = tree.Root.WeakString }, "y"));

		// Assert
		Assert.IsTrue(TempTree.Exists(keeper), $"The kept copy was deleted. Output was:\n{output}");
		Assert.IsFalse(TempTree.Exists(copy), $"The real duplicate outside .git was not deleted. Output was:\n{output}");
		foreach (AbsoluteFilePath file in refs)
		{
			Assert.IsTrue(TempTree.Exists(file), $"{file} was deleted. Output was:\n{output}");
		}

		Assert.DoesNotContain(".git", output, $"The run reported a path inside .git. Output was:\n{output}");
	}

	[TestMethod]
	public void ScanAndDryRunDoNotReportGitMetadata()
	{
		// Arrange
		using TempTree tree = new();
		_ = tree.Write("proj/.git/refs/heads/main", BranchTip);
		_ = tree.Write("proj/.git/refs/heads/feature", BranchTip);
		AbsoluteFilePath copy = tree.Write("proj/copy-of-a.txt", "a real duplicate");
		_ = tree.Write("proj/a.txt", "a real duplicate");

		// Act
		string scan = ConsoleCapture.Normalize(ConsoleCapture.Run(new Scan { PathString = tree.Root.WeakString }, string.Empty));
		string dryRun = ConsoleCapture.Normalize(ConsoleCapture.Run(new DryRun { PathString = tree.Root.WeakString }, string.Empty));

		// Assert
		Assert.Contains(copy.WeakString, scan, $"Scan missed the real duplicate. Output was:\n{scan}");
		Assert.Contains(copy.WeakString, dryRun, $"DryRun missed the real duplicate. Output was:\n{dryRun}");
		Assert.DoesNotContain(".git", scan, $"Scan reported a path inside .git. Output was:\n{scan}");
		Assert.DoesNotContain(".git", dryRun, $"DryRun reported a path inside .git. Output was:\n{dryRun}");
	}

	[TestMethod]
	[DataRow("bare")]
	[DataRow("bare/refs")]
	[DataRow("bare/refs/heads")]
	[DataRow("proj/.git")]
	[DataRow("proj/.git/refs")]
	[DataRow("proj/.git/refs/heads")]
	[DataRow("proj/.svn")]
	[DataRow("proj/.hg/store")]
	[DataRow("proj/CVS")]
	[DataRow("proj/_darcs/patches")]
	public void EveryVerbRefusesARootThatIsOrLiesInsideVersionControlMetadata(string root)
	{
		// Arrange -- the reproduction from ktsu-dev/FileDeduplicator#207: two branches at one commit
		ArgumentNullException.ThrowIfNull(root);
		using TempTree tree = new();
		_ = tree.Write("bare/HEAD", "ref: refs/heads/main\n");
		_ = tree.Write("bare/objects/info/packs", "\n");
		AbsoluteFilePath[] refs =
		[
			tree.Write("bare/refs/heads/main", BranchTip),
			tree.Write("bare/refs/heads/feature-long", BranchTip),
			tree.Write("proj/.git/refs/heads/main", BranchTip),
			tree.Write("proj/.git/refs/heads/feature-long", BranchTip),
			tree.Write("proj/.svn/a", BranchTip),
			tree.Write("proj/.svn/longer-b", BranchTip),
			tree.Write("proj/.hg/store/a", BranchTip),
			tree.Write("proj/.hg/store/longer-b", BranchTip),
			tree.Write("proj/CVS/a", BranchTip),
			tree.Write("proj/CVS/longer-b", BranchTip),
			tree.Write("proj/_darcs/patches/a", BranchTip),
			tree.Write("proj/_darcs/patches/longer-b", BranchTip),
		];
		string path = Path.Combine(tree.Root.WeakString, root.Replace('/', Path.DirectorySeparatorChar));

		// Act and assert
		foreach ((string name, BaseVerb verb, string stdin) in new (string, BaseVerb, string)[]
		{
			("Scan", new Scan { PathString = path }, string.Empty),
			("DryRun", new DryRun { PathString = path }, string.Empty),
			("Stats", new Stats { PathString = path }, string.Empty),
			("Deduplicate", new Deduplicate { PathString = path }, "y"),
		})
		{
			string output = ConsoleCapture.Normalize(ConsoleCapture.Run(verb, stdin, out int exitCode));
			Assert.AreEqual(1, exitCode, $"{name} did not fail. Output was:\n{output}");
			Assert.Contains("version-control metadata", output, $"{name} did not say why. Output was:\n{output}");
			foreach (AbsoluteFilePath file in refs)
			{
				Assert.IsTrue(TempTree.Exists(file), $"{name} deleted {file}. Output was:\n{output}");
			}
		}
	}

	[TestMethod]
	[DataRow("refs-link", "bare/refs")]
	[DataRow("repo-link/heads", "bare/refs")]
	[DataRow("dotgit-link", "proj/.git")]
	[DataRow("svn-link", "proj/.svn")]
	[DataRow("hg-link/store", "proj/.hg")]
	public void EveryVerbRefusesARootThatReachesVersionControlMetadataThroughALink(string root, string linkTarget)
	{
		// Arrange -- the reproduction from ktsu-dev/FileDeduplicator#231: the root, or one of its
		// ancestors, is a link into metadata under a name that is not a metadata name
		ArgumentNullException.ThrowIfNull(root);
		ArgumentNullException.ThrowIfNull(linkTarget);
		using TempTree tree = new();
		_ = tree.Write("bare/HEAD", "ref: refs/heads/main\n");
		_ = tree.Write("bare/objects/info/packs", "\n");
		AbsoluteFilePath[] refs =
		[
			tree.Write("bare/refs/heads/main", BranchTip),
			tree.Write("bare/refs/heads/feature-long", BranchTip),
			tree.Write("proj/.git/refs/heads/main", BranchTip),
			tree.Write("proj/.git/refs/heads/feature-long", BranchTip),
			tree.Write("proj/.svn/a", BranchTip),
			tree.Write("proj/.svn/longer-b", BranchTip),
			tree.Write("proj/.hg/store/a", BranchTip),
			tree.Write("proj/.hg/store/longer-b", BranchTip),
		];
		string link = Path.Combine(tree.Root.WeakString, root.Split('/')[0]);
		try
		{
			_ = Directory.CreateSymbolicLink(link, Path.Combine(tree.Root.WeakString, linkTarget.Replace('/', Path.DirectorySeparatorChar)));
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
		{
			// Windows without Developer Mode or elevation refuses to create symbolic links.
			Assert.Inconclusive($"Cannot create a symbolic link here: {ex.Message}");
		}

		string path = Path.Combine(tree.Root.WeakString, root.Replace('/', Path.DirectorySeparatorChar));

		// Act and assert
		foreach ((string name, BaseVerb verb, string stdin) in new (string, BaseVerb, string)[]
		{
			("Scan", new Scan { PathString = path }, string.Empty),
			("DryRun", new DryRun { PathString = path }, string.Empty),
			("Stats", new Stats { PathString = path }, string.Empty),
			("Deduplicate", new Deduplicate { PathString = path }, "y"),
		})
		{
			string output = ConsoleCapture.Normalize(ConsoleCapture.Run(verb, stdin, out int exitCode));
			Assert.AreEqual(1, exitCode, $"{name} did not fail. Output was:\n{output}");
			Assert.Contains("version-control metadata", output, $"{name} did not say why. Output was:\n{output}");
			foreach (AbsoluteFilePath file in refs)
			{
				Assert.IsTrue(TempTree.Exists(file), $"{name} deleted {file}. Output was:\n{output}");
			}
		}
	}

	[TestMethod]
	public void ARootReachedThroughALinkToAWorkingTreeIsStillScanned()
	{
		// Arrange -- resolving the root must not refuse a link to an ordinary folder
		using TempTree tree = new();
		_ = tree.Write("proj/.git/HEAD", "ref: refs/heads/main\n");
		_ = tree.Write("proj/.git/objects/info/packs", "\n");
		_ = tree.Write("proj/src/a.txt", "content");
		string link = Path.Combine(tree.Root.WeakString, "proj-link");
		try
		{
			_ = Directory.CreateSymbolicLink(link, Path.Combine(tree.Root.WeakString, "proj"));
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
		{
			Assert.Inconclusive($"Cannot create a symbolic link here: {ex.Message}");
		}

		// Act and assert
		Assert.IsTrue(FileScanner.IsScannableDirectory(link.As<AbsoluteDirectoryPath>()));
	}

	[TestMethod]
	public void ARootThatCannotBeResolvedIsRefused()
	{
		// Arrange -- fail closed: a root whose links cannot be followed might lead into metadata
		// (ktsu-dev/FileDeduplicator#231)
		using TempTree tree = new();
		_ = tree.Write("a.txt", "content");
		static bool Unresolvable(string path, out string realPath)
		{
			realPath = string.Empty;
			return false;
		}

		// Act
		bool scannable = true;
		string output = ConsoleCapture.Normalize(ConsoleCapture.Run(
			_ =>
			{
				scannable = FileScanner.IsScannableDirectory(tree.Root, Unresolvable);
				return 0;
			},
			string.Empty,
			out _));

		// Assert
		Assert.IsFalse(scannable);
		Assert.Contains("could not be resolved", output);
	}

	[TestMethod]
	public void AWorkingTreeThatContainsGitIsStillScanned()
	{
		// Arrange
		using TempTree tree = new();
		_ = tree.Write("proj/.git/HEAD", "ref: refs/heads/main\n");
		_ = tree.Write("proj/.git/objects/info/packs", "\n");
		_ = tree.Write("proj/.git/refs/heads/main", BranchTip);
		AbsoluteDirectoryPath proj = Path.Combine(tree.Root.WeakString, "proj").As<AbsoluteDirectoryPath>();

		// Act and assert
		Assert.IsTrue(FileScanner.IsScannableDirectory(proj));
		Assert.IsNull(FileScanner.FindVersionControlMetadata(proj.WeakString));
	}

	[TestMethod]
	[DataRow("cvs")]
	[DataRow("Cvs")]
	[DataRow("_DARCS")]
	public void ARootNamedLikeCaseSensitiveMetadataInAnotherCaseIsStillScanned(string name)
	{
		// Arrange -- CVS and _darcs are matched case-sensitively below the root
		// (ktsu-dev/FileDeduplicator#211), so the root check must not refuse other spellings
		// (ktsu-dev/FileDeduplicator#215)
		ArgumentNullException.ThrowIfNull(name);
		using TempTree tree = new();
		_ = tree.Write($"proj/{name}/a.txt", "a real duplicate");
		AbsoluteDirectoryPath root = Path.Combine(tree.Root.WeakString, "proj", name).As<AbsoluteDirectoryPath>();

		// Act and assert
		Assert.IsNull(FileScanner.FindVersionControlMetadata(root.WeakString));
		Assert.IsTrue(FileScanner.IsScannableDirectory(root));
	}
}
