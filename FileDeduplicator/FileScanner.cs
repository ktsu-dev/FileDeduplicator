// Copyright (c) 2023-2026 ktsu-dev contributors

namespace ktsu.FileDeduplicator;

using System.Collections.Generic;
using System.IO;
using System.IO.Enumeration;

using ktsu.Semantics.Paths;
using ktsu.Semantics.Strings;

internal static class FileScanner
{
	/// <summary>
	/// How the scan walks the tree.
	/// </summary>
	/// <remarks>
	/// Replaces <see cref="SearchOption.AllDirectories"/>, which resolves to the legacy-compatible
	/// options carrying <c>IgnoreInaccessible = false</c>. Enumeration is lazy, so the
	/// <see cref="UnauthorizedAccessException"/> from one unreadable subdirectory surfaced partway
	/// through the walk and abandoned the whole scan -- a restricted share or an OS-protected folder
	/// anywhere under the root was enough.
	/// <para>
	/// <see cref="FileAttributes.ReparsePoint"/> is deliberately not skipped here. On Windows it also
	/// marks OneDrive and other cloud-synced files and folders and files on a deduplicated volume,
	/// none of which is a link, and an attribute skip runs before any predicate, so a whole cloud
	/// folder was left out of the scan with no warning (ktsu-dev/FileDeduplicator#153). Links are
	/// left out by <see cref="IsLink"/> in <see cref="ScanForFiles(AbsoluteDirectoryPath)"/> instead.
	/// </para>
	/// <para>
	/// <see cref="FileAttributes.Hidden"/> and <see cref="FileAttributes.System"/> are deliberately
	/// not skipped, which a bare <c>new EnumerationOptions()</c> would do. Those files were scanned
	/// before this change, and a duplicate among them is still a duplicate.
	/// </para>
	/// <para>
	/// No attribute marks a named pipe, socket or device node, so <see cref="ScanForFiles(AbsoluteDirectoryPath)"/> filters
	/// those out itself through <see cref="FileType.IsRegularFile"/>.
	/// </para>
	/// </remarks>
	internal static readonly EnumerationOptions WalkOptions = new()
	{
		RecurseSubdirectories = true,
		IgnoreInaccessible = true,
		AttributesToSkip = 0,
	};

	/// <summary>
	/// Whether an entry is a link -- a symlink or a junction -- which the walk neither scans nor
	/// descends into.
	/// </summary>
	/// <remarks>
	/// A directory link pointing at one of its own ancestors would otherwise be descended into
	/// indefinitely (ktsu-dev/FileDeduplicator#125). Linked files are left out too, which suits a
	/// deduplicator: a link is not a second copy, so deleting one reclaims nothing and hashing
	/// through it would report content as duplicated with itself.
	/// <para>
	/// The reparse-point attribute alone is not enough, because on Windows it also marks cloud
	/// placeholders and deduplicated files, which hold real content. Those have no link target.
	/// Scanning a cloud file that is not yet stored locally makes the sync client download it in
	/// order to hash it, as opening it in any other program would.
	/// </para>
	/// </remarks>
	/// <param name="attributes">The entry's attributes.</param>
	/// <param name="linkTarget">Reads the entry's link target; only called for a reparse point.</param>
	/// <returns><see langword="true"/> when the entry is a link.</returns>
	internal static bool IsLink(FileAttributes attributes, Func<string?> linkTarget) =>
		attributes.HasFlag(FileAttributes.ReparsePoint) && linkTarget() is not null;

	private static bool IsLinkEntry(ref FileSystemEntry entry, ICollection<string>? links = null)
	{
		// Only a reparse point needs the FileSystemInfo, so an ordinary entry allocates nothing.
		FileSystemInfo? info = entry.Attributes.HasFlag(FileAttributes.ReparsePoint) ? entry.ToFileSystemInfo() : null;
		if (!IsLink(entry.Attributes, () => info?.LinkTarget))
		{
			return false;
		}

		links?.Add(entry.ToFullPath());
		return true;
	}

	/// <summary>
	/// Version-control metadata directories the walk never descends into.
	/// </summary>
	/// <remarks>
	/// Inside <c>.git</c>, every branch ref pointing at the same commit has identical content, and so
	/// do the reflogs of branches created together. Treating those as duplicates deleted branches to
	/// reclaim a few hundred bytes (ktsu-dev/FileDeduplicator#192). Matched on the directory's own
	/// name, ignoring case, so a file whose path merely contains ".git" is still scanned. A <c>.git</c>
	/// <em>file</em> (the pointer a worktree or submodule leaves) is not a directory, so it is skipped
	/// separately, through <see cref="IsGitFileName"/>.
	/// <para>
	/// A bare git repository can have any name, so it is recognised by its structure instead, in
	/// <see cref="IsGitDirectory"/>. <c>CVS</c> and <c>_darcs</c> are in
	/// <see cref="CaseSensitiveVersionControlDirectories"/>.
	/// </para>
	/// </remarks>
	private static readonly HashSet<string> VersionControlDirectories = new(StringComparer.OrdinalIgnoreCase)
	{
		".git",
		".svn",
		".hg",
		".bzr",
	};

	/// <summary>
	/// Version-control metadata directories whose tools always write the name in one exact case.
	/// </summary>
	/// <remarks>
	/// Every directory of a CVS checkout holds a <c>CVS</c> folder whose <c>Root</c> and
	/// <c>Repository</c> files are identical across the whole checkout, and darcs keeps its
	/// repository in <c>_darcs</c>. Neither tool writes any other spelling, and these names, unlike
	/// the dot-prefixed ones above, are ordinary words: a user's own <c>cvs</c> folder of pharmacy
	/// receipts, or a <c>Cvs</c> or <c>_DARCS</c> folder, is scanned (ktsu-dev/FileDeduplicator#211).
	/// </remarks>
	private static readonly HashSet<string> CaseSensitiveVersionControlDirectories = new(StringComparer.Ordinal)
	{
		"CVS",
		"_darcs",
	};

	/// <summary>
	/// Whether a directory with the name <paramref name="name"/> holds version-control metadata by name.
	/// </summary>
	/// <param name="name">The directory's own name, not its path.</param>
	/// <returns><see langword="true"/> when the directory is skipped by name.</returns>
	internal static bool IsVersionControlDirectoryName(string name) =>
		VersionControlDirectories.Contains(name) || CaseSensitiveVersionControlDirectories.Contains(name);

	/// <summary>
	/// Trash and Recycle Bin directories the walk never descends into, matched on the directory's own
	/// name, ignoring case.
	/// </summary>
	/// <remarks>
	/// A file in the Trash is one the user has already thrown away, and emptying the Trash deletes it
	/// for good. The keeper rule often picks a trashed copy -- <c>.</c> sorts before every letter, so a
	/// copy under <c>.Trash</c> wins a tie on name length, and a Recycle Bin name such as
	/// <c>$RX7Q2.jpg</c> is usually the shortest outright -- which left the only surviving copy in the
	/// Trash (ktsu-dev/FileDeduplicator#210). Skipping these folders keeps both their copies and the
	/// copies outside them out of every group.
	/// <para>
	/// <c>$RECYCLE.BIN</c> is Windows' Recycle Bin, <c>.Trashes</c> is macOS's per-volume trash and
	/// <c>.Trash</c> its per-user one, which is also the freedesktop.org administrator-created
	/// top-directory trash. The freedesktop.org per-user top-directory trash,
	/// <c>.Trash-&lt;uid&gt;</c>, and Windows XP's <c>RECYCLER</c>, are matched by
	/// <see cref="IsTrashDirectoryName"/>, and the home trash, <c>.local/share/Trash</c>, by
	/// <see cref="IsTrashDirectory"/>.
	/// </para>
	/// </remarks>
	private static readonly HashSet<string> TrashDirectories = new(StringComparer.OrdinalIgnoreCase)
	{
		"$RECYCLE.BIN",
		".Trashes",
		".Trash",
	};

	/// <summary>
	/// The prefix of a freedesktop.org per-user top-directory trash, which ends in the user's numeric id.
	/// </summary>
	private const string TrashUidPrefix = ".Trash-";

	/// <summary>
	/// Windows XP's Recycle Bin, which Windows only ever writes in capitals. Matched in that case
	/// alone, like <see cref="CaseSensitiveVersionControlDirectories"/>, because a user's own
	/// <c>recycler</c> folder is an ordinary name.
	/// </summary>
	private const string LegacyRecycleBin = "RECYCLER";

	/// <summary>
	/// Whether a directory with the name <paramref name="name"/> is a Trash or Recycle Bin by name.
	/// </summary>
	/// <param name="name">The directory's own name, not its path.</param>
	/// <returns><see langword="true"/> when the directory is skipped as a trash folder by name.</returns>
	internal static bool IsTrashDirectoryName(string name) =>
		TrashDirectories.Contains(name)
		|| name == LegacyRecycleBin
		|| (name.Length > TrashUidPrefix.Length
			&& name.StartsWith(TrashUidPrefix, StringComparison.OrdinalIgnoreCase)
			&& name.AsSpan(TrashUidPrefix.Length).IndexOfAnyExceptInRange('0', '9') < 0);

	/// <summary>
	/// Whether <paramref name="directory"/> is a Trash or Recycle Bin: one named in
	/// <see cref="TrashDirectories"/>, a <c>.Trash-&lt;uid&gt;</c>, <c>RECYCLER</c>, or the
	/// freedesktop.org home trash, a <c>Trash</c> folder in <c>.local/share</c>.
	/// </summary>
	/// <remarks>
	/// The home trash is matched by its place rather than its name alone, because <c>Trash</c> on its
	/// own is an ordinary name for a user's folder.
	/// </remarks>
	/// <param name="directory">The full path of the directory.</param>
	/// <returns><see langword="true"/> when the directory is skipped as a trash folder.</returns>
	internal static bool IsTrashDirectory(string directory)
	{
		DirectoryInfo info = new(Path.TrimEndingDirectorySeparator(directory));
		if (IsTrashDirectoryName(info.Name))
		{
			return true;
		}

		DirectoryInfo? share = info.Parent;
		return info.Name == "Trash"
			&& share is not null && share.Name == "share"
			&& share.Parent is not null && share.Parent.Name == ".local";
	}

	/// <summary>
	/// Whether a file with the name <paramref name="name"/> is a gitfile, the <c>.git</c> pointer that
	/// a submodule or worktree leaves in place of a <c>.git</c> directory.
	/// </summary>
	/// <remarks>
	/// Git writes a submodule's gitfile with a relative path, <c>gitdir: ../.git/modules/lib</c>, so
	/// every clone of one superproject holds a byte-identical copy. Deleting one detaches its
	/// submodule, which git commands then resolve to the superproject, and <c>git checkout</c> cannot
	/// bring the untracked file back (ktsu-dev/FileDeduplicator#220). No other tool writes a file by
	/// this name, so it is matched on the name alone, ignoring case like the <c>.git</c> directory.
	/// </remarks>
	/// <param name="name">The file's own name, not its path.</param>
	/// <returns><see langword="true"/> when the file is left out of the scan.</returns>
	internal static bool IsGitFileName(string name) =>
		string.Equals(name, ".git", StringComparison.OrdinalIgnoreCase);

	/// <summary>
	/// Whether <paramref name="directory"/> is a git directory by structure: a <c>HEAD</c> file next
	/// to <c>objects</c> and <c>refs</c> directories, the same test git uses to recognise a gitdir.
	/// </summary>
	/// <remarks>
	/// A bare repository (<c>project.git</c> on a server, a <c>git clone --mirror</c>, the bare-dotfiles
	/// <c>~/.cfg</c>) keeps its refs directly in a directory of any name, so the name list above misses
	/// it, and two branches at the same commit are byte-identical files (ktsu-dev/FileDeduplicator#198).
	/// A folder that only ends in ".git" without that structure is still scanned.
	/// </remarks>
	/// <param name="directory">The full path of the directory.</param>
	/// <returns><see langword="true"/> when the directory holds git metadata.</returns>
	internal static bool IsGitDirectory(string directory) =>
		File.Exists(Path.Join(directory, "HEAD"))
		&& Directory.Exists(Path.Join(directory, "objects"))
		&& Directory.Exists(Path.Join(directory, "refs"));

	/// <summary>
	/// Checks that <paramref name="path"/> is a directory that can be scanned, and says why in one
	/// line when it is not.
	/// </summary>
	/// <param name="path">The root to check.</param>
	/// <returns><see langword="false"/> when the root is missing or is not a directory.</returns>
	internal static bool IsScannableDirectory(AbsoluteDirectoryPath path) =>
		IsScannableDirectory(path, RealPath.TryResolve);

	/// <summary>
	/// Checks that <paramref name="path"/> is a directory that can be scanned, resolving its links
	/// through <paramref name="resolve"/>. Tests pass a resolver that fails, which a real directory
	/// rarely does.
	/// </summary>
	/// <param name="path">The root to check.</param>
	/// <param name="resolve">Resolves a path, following every link along it.</param>
	/// <returns><see langword="false"/> when the root is missing, is not a directory, or leads into metadata.</returns>
	internal static bool IsScannableDirectory(AbsoluteDirectoryPath path, PathResolver resolve)
	{
		// path.Exists is also true for a file, which Directory.EnumerateFiles then rejects with an
		// unhandled DirectoryNotFoundException. A path tab-completed one level too far is an easy
		// mistake, so it gets the same one-line error as a path that is not there at all.
		if (File.Exists(path.WeakString))
		{
			Console.WriteLine($"Not a directory: {path}");
			return false;
		}

		if (!Directory.Exists(path.WeakString))
		{
			Console.WriteLine($"Directory not found: {path}");
			return false;
		}

		if (FindVersionControlMetadata(path.WeakString) is string metadata)
		{
			Console.WriteLine($"Not scanning {path}: it is, or lies inside, the version-control metadata directory {metadata}");
			return false;
		}

		// The walk above follows the path as typed. A root that is, or runs through, a symbolic
		// link or junction into metadata has neither the metadata's name nor its parents, so the
		// resolved root is checked too, and a root that cannot be resolved is refused rather than
		// scanned on trust (ktsu-dev/FileDeduplicator#231).
		if (!resolve(path.WeakString, out string realRoot))
		{
			Console.WriteLine($"Not scanning {path}: it could not be resolved to check whether it leads into version-control metadata");
			return false;
		}

		if (FindVersionControlMetadata(realRoot) is string resolvedMetadata)
		{
			Console.WriteLine($"Not scanning {path}: it is, or lies inside, the version-control metadata directory {resolvedMetadata}");
			return false;
		}

		return true;
	}

	/// <summary>
	/// Finds the version-control metadata directory that <paramref name="directory"/> is, or lies
	/// inside.
	/// </summary>
	/// <remarks>
	/// The walk skips <see cref="VersionControlDirectories"/> and bare repositories only below the
	/// root, so a root that is one of them, or lies inside one, was scanned like any other folder.
	/// Pointed at a bare repository, a <c>.git</c> directory or its <c>refs</c> folder, Deduplicate
	/// deleted branch refs that happened to point at the same commit
	/// (ktsu-dev/FileDeduplicator#207). A working tree that only <em>contains</em> <c>.git</c> is
	/// not matched, because neither it nor its ancestors are metadata.
	/// <para>
	/// Names are matched by <see cref="IsVersionControlDirectoryName"/>, the same test the walk
	/// uses, so <c>CVS</c> and <c>_darcs</c> are refused here too, and other spellings of them are
	/// not (ktsu-dev/FileDeduplicator#215).
	/// </para>
	/// </remarks>
	/// <param name="directory">The full path of the root.</param>
	/// <returns>The metadata directory, or <see langword="null"/> when there is none.</returns>
	internal static string? FindVersionControlMetadata(string directory)
	{
		for (DirectoryInfo? current = new(Path.TrimEndingDirectorySeparator(directory)); current is not null; current = current.Parent)
		{
			if (IsVersionControlDirectoryName(current.Name) || IsGitDirectory(current.FullName))
			{
				return current.FullName;
			}
		}

		return null;
	}

	internal static IReadOnlyList<AbsoluteFilePath> ScanForFiles(AbsoluteDirectoryPath path) =>
		ScanForFiles(path, DeviceOf);

	/// <summary>
	/// Discovers the files under <paramref name="path"/>, and records every link the walk passes over.
	/// </summary>
	/// <param name="path">The root to scan.</param>
	/// <param name="links">
	/// Collects the full path of each link, file or directory, found under the root. The walk still
	/// neither scans nor follows them; <see cref="LinkIndex"/> uses them to keep the copy a link
	/// depends on (ktsu-dev/FileDeduplicator#200).
	/// </param>
	/// <returns>The regular files found, outside links, metadata and other file systems.</returns>
	internal static IReadOnlyList<AbsoluteFilePath> ScanForFiles(AbsoluteDirectoryPath path, ICollection<string> links) =>
		ScanForFiles(path, DeviceOf, links);

	/// <summary>
	/// Discovers the files under <paramref name="path"/>, reading each directory's device through
	/// <paramref name="deviceOf"/>. Tests pass a lookup that places a folder on another device,
	/// since mounting a real file system needs root.
	/// </summary>
	/// <param name="path">The root to scan.</param>
	/// <param name="deviceOf">Gets the device a directory is on, or <see langword="null"/> when there is none to compare.</param>
	/// <param name="links">Collects the full path of each link found under the root, when given.</param>
	/// <returns>The regular files found, outside links, metadata and other file systems.</returns>
	internal static IReadOnlyList<AbsoluteFilePath> ScanForFiles(AbsoluteDirectoryPath path, Func<string, ulong?> deviceOf, ICollection<string>? links = null)
	{
		if (!IsScannableDirectory(path))
		{
			return [];
		}

		ulong? rootDevice = deviceOf(path.WeakString);
		List<string> otherFileSystems = [];

		FileSystemEnumerable<string> walk = new(
			path.WeakString,
			(ref entry) => entry.ToFullPath(),
			WalkOptions)
		{
			// Each entry reaches exactly one of these -- a file the include predicate, a directory the
			// recurse predicate -- so each link is recorded once.
			ShouldIncludePredicate = (ref entry) =>
				!entry.IsDirectory
				&& !IsLinkEntry(ref entry, links)
				&& !IsGitFileName(entry.FileName.ToString()),
			ShouldRecursePredicate = (ref entry) =>
				!IsLinkEntry(ref entry, links)
				&& !IsVersionControlDirectoryName(entry.FileName.ToString())
				&& !IsGitDirectory(entry.ToFullPath())
				&& !IsTrashDirectory(entry.ToFullPath())
				&& StaysOnRootFileSystem(entry.ToFullPath(), rootDevice, deviceOf, otherFileSystems),
		};

		List<AbsoluteFilePath> files = [];
		foreach (string file in walk)
		{
			// On Unix the enumeration also yields named pipes, sockets and device nodes. Opening a
			// pipe to hash it blocks until a writer appears, and none of them is a copy of anything.
			if (!FileType.IsRegularFile(file))
			{
				continue;
			}

			// ktsu.Semantics.Paths rejects some names the file system accepts: '<', '>' and '|' are
			// legal on Unix, and paths over 256 characters are routine under node_modules or deep
			// build output. One such file must not abort the scan of the whole tree, so it is
			// reported and skipped, the same way FileHasher handles a file it cannot read.
			try
			{
				files.Add(file.As<AbsoluteFilePath>());
			}
			catch (ArgumentException ex)
			{
				Console.WriteLine($"  Skipped {file}: {ex.Message}");
			}
		}

		foreach (string mountPoint in otherFileSystems)
		{
			Console.WriteLine($"  Skipped {mountPoint}: it is a mount point on another file system, which may show files already scanned under another path");
		}

		return files;
	}

	/// <summary>
	/// Reports whether the walk may descend into <paramref name="directory"/> without leaving the
	/// root's file system, recording it when it may not.
	/// </summary>
	/// <remarks>
	/// A FUSE pass-through (bindfs, mergerfs, Unraid's <c>/mnt/user</c>) or an NFS or SMB loopback
	/// mount shows the same files as the disk it is layered on, under another device number. The
	/// same-file check compares device and inode, so it cannot tell the two paths are one file, and
	/// deleting either path deleted the only copy (ktsu-dev/FileDeduplicator#227). Like
	/// <c>find -xdev</c> and <c>du -x</c>, the walk stays on the root's file system.
	/// </remarks>
	/// <param name="directory">The directory the walk is about to descend into.</param>
	/// <param name="rootDevice">The root's device, or <see langword="null"/> when there is no device to compare.</param>
	/// <param name="deviceOf">Gets the device a directory is on.</param>
	/// <param name="otherFileSystems">Collects each directory left out because it is on another file system.</param>
	/// <returns><see langword="false"/> when the directory is on another device than the root.</returns>
	internal static bool StaysOnRootFileSystem(string directory, ulong? rootDevice, Func<string, ulong?> deviceOf, List<string> otherFileSystems)
	{
		if (rootDevice is null || deviceOf(directory) is not ulong device || device == rootDevice)
		{
			return true;
		}

		otherFileSystems.Add(directory);
		return false;
	}

	/// <summary>
	/// Gets the device a directory is on.
	/// </summary>
	/// <remarks>
	/// Only on Unix, where a mount point is an ordinary directory. On Windows a mounted volume is
	/// reached through a reparse point, which the walk already does not follow, and
	/// <see cref="FileIdentity"/> cannot open a directory there.
	/// </remarks>
	/// <param name="directory">The directory to inspect.</param>
	/// <returns>The device, or <see langword="null"/> on Windows or when it cannot be read.</returns>
	internal static ulong? DeviceOf(string directory) =>
		!OperatingSystem.IsWindows() && FileIdentity.TryGet(directory, out FileIdentity identity) ? identity.Device : null;
}

/// <summary>
/// Resolves a path, following every link along it, as <see cref="RealPath.TryResolve"/> does.
/// </summary>
/// <param name="path">An absolute path.</param>
/// <param name="realPath">The path with no links left in it, when it could be resolved.</param>
/// <returns><see langword="false"/> when the path could not be resolved.</returns>
internal delegate bool PathResolver(string path, out string realPath);
