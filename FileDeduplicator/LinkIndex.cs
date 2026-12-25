// Copyright (c) 2023-2026 ktsu-dev contributors

namespace ktsu.FileDeduplicator;

using System.Collections.Generic;
using System.IO;

using ktsu.Semantics.Paths;

/// <summary>
/// The links the scan passed over, indexed by where each one leads, so a copy that a link depends
/// on can be found and kept.
/// </summary>
/// <remarks>
/// The walk neither scans nor follows links (see <see cref="FileScanner.IsLink"/>), so before this
/// index nothing knew that a <c>current</c> release pointer or a dotfile link depended on one of
/// the copies in a group. The keeper was then chosen by name alone, and deleting the copy the link
/// named left the link pointing at nothing, with no mention in DryRun or the confirmation listing
/// (ktsu-dev/FileDeduplicator#200).
/// </remarks>
internal sealed class LinkIndex
{
	private static readonly StringComparer PathComparer = StringComparer.FromComparison(RealPath.Comparison);

	private readonly Dictionary<string, List<string>> linksByTarget;

	private LinkIndex(Dictionary<string, List<string>> linksByTarget) => this.linksByTarget = linksByTarget;

	/// <summary>
	/// Gets an index that holds no links.
	/// </summary>
	internal static LinkIndex Empty { get; } = new([]);

	/// <summary>
	/// Resolves each link to the place it finally leads, following every link along the way.
	/// </summary>
	/// <remarks>
	/// A link whose target cannot be resolved -- it nests too deeply, or a component cannot be
	/// inspected -- is left out: it names no copy this index could match.
	/// </remarks>
	/// <param name="links">The full paths of the links the scan passed over.</param>
	/// <returns>The index.</returns>
	internal static LinkIndex Build(IEnumerable<string> links)
	{
		Dictionary<string, List<string>> linksByTarget = new(PathComparer);

		foreach (string link in links)
		{
			if (!RealPath.TryResolve(link, out string target))
			{
				continue;
			}

			target = Path.TrimEndingDirectorySeparator(target);
			if (!linksByTarget.TryGetValue(target, out List<string>? sources))
			{
				sources = [];
				linksByTarget[target] = sources;
			}

			sources.Add(link);
		}

		return new LinkIndex(linksByTarget);
	}

	/// <summary>
	/// Finds the links that lead to <paramref name="file"/>, or to a directory it lies inside.
	/// </summary>
	/// <param name="file">A scanned copy.</param>
	/// <returns>The links, in a stable order; empty when none leads to the file.</returns>
	internal IReadOnlyList<string> LinksTo(AbsoluteFilePath file)
	{
		if (linksByTarget.Count == 0 || !RealPath.TryResolve(file.WeakString, out string realFile))
		{
			return [];
		}

		List<string> links = [];
		for (string? current = Path.TrimEndingDirectorySeparator(realFile); !string.IsNullOrEmpty(current); current = Path.GetDirectoryName(current))
		{
			if (linksByTarget.TryGetValue(current, out List<string>? sources))
			{
				links.AddRange(sources);
			}
		}

		links.Sort(StringComparer.Ordinal);
		return links;
	}
}
