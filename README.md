# FileDeduplicator

A command-line tool that finds and removes duplicate files recursively within a directory, keeping the copy with the shortest filename.

[![License](https://img.shields.io/github/license/ktsu-dev/FileDeduplicator.svg?label=License&logo=nuget)](LICENSE.md)
[![GitHub commit activity](https://img.shields.io/github/commit-activity/m/ktsu-dev/FileDeduplicator?label=Commits&logo=github)](https://github.com/ktsu-dev/FileDeduplicator/commits/main)
[![GitHub contributors](https://img.shields.io/github/contributors/ktsu-dev/FileDeduplicator?label=Contributors&logo=github)](https://github.com/ktsu-dev/FileDeduplicator/graphs/contributors)
[![GitHub Actions Workflow Status](https://img.shields.io/github/actions/workflow/status/ktsu-dev/FileDeduplicator/dotnet.yml?branch=main&label=Build&logo=github)](https://github.com/ktsu-dev/FileDeduplicator/actions)

## How It Works

1. Recursively scans all files in the specified directory
2. Computes SHA256 hashes in parallel to identify duplicates by content
3. Groups files with identical hashes
4. For each group of duplicates, keeps the file with the shortest filename and removes the rest

## Installation

```sh
dotnet build
```

## Usage

### Interactive Menu

Run without arguments to launch the interactive menu:

```sh
FileDeduplicator
```

On Windows the menu is navigated with the arrow keys. On Linux and macOS, and whenever input is piped
in, it is a numbered list: type the number of a command, or `0` to exit.

### Commands

```sh
# Scan a directory and display duplicate groups
FileDeduplicator Scan -p "C:\path\to\directory"

# Preview what would be deleted (no files are modified)
FileDeduplicator DryRun -p "C:\path\to\directory"

# Remove duplicates (prompts for confirmation before deleting)
FileDeduplicator Deduplicate -p "C:\path\to\directory"

# Show file and duplication statistics
FileDeduplicator Stats -p "C:\path\to\directory"
```

Command names match in any case, so `scan` runs `Scan`. An unknown command, or any argument other
than an option such as a path given without `-p`, is an error and exits 2 rather than being ignored.

### Options

| Option | Description |
|--------|-------------|
| `-p`, `--path` | The root path to scan for files |
| `--help` | Display help for a specific command |
| `--version` | Display version information |

## Which File Is Kept?

When duplicates are found, the file with the **shortest filename** is kept. If two files have filenames of equal length, the one with the lexicographically first full path is kept.

Empty files are reported as a group but never deleted. Deleting one frees nothing, and an empty file such as `__init__.py`, `.gitkeep` or `py.typed` usually matters because it exists.

Version-control metadata is never scanned. The `.git`, `.svn`, `.hg`, `.bzr`, `CVS` and `_darcs` directories under the root are skipped, and so is a bare git repository of any name (`project.git`, a `git clone --mirror`, `~/.cfg`), recognised by a `HEAD` file next to `objects` and `refs` directories. A `.git` file, the pointer a submodule or worktree leaves, is skipped too: a submodule's gitfile names its gitdir by a relative path, so every clone of one project holds an identical copy. They are skipped because their small files are routinely identical by design: every branch ref pointing at the same commit has the same content, and deleting one deletes the branch. For the same reason, a root that is itself one of these directories, or lies inside one (`-p repo.git`, `-p proj/.git/refs`, `-p ~/.cfg`), is refused with an error and a non-zero exit, and nothing is scanned or deleted.

Trash and Recycle Bin folders are never scanned either: `$RECYCLE.BIN` and `RECYCLER` on Windows, `.Trash` and `.Trashes` on macOS, and `.local/share/Trash` and `.Trash-<uid>` on Linux. A file in one of them has already been thrown away, and the keeper rule would often pick it, since `.` sorts before every letter and a Recycle Bin name such as `$RX7Q2.jpg` is usually the shortest. Keeping that copy and deleting the real one would leave the only surviving copy in the Trash, to be lost for good the next time it is emptied. A trashed copy and the files it duplicates are therefore left alone, and a root such as `-p ~` or `-p D:\` is safe to use.

One file reached at two paths is not a duplicate of itself. A hardlink, a bind mount, or a share mounted twice gives one file several paths, and deleting one of them either deletes the copy being kept or frees nothing. Such paths are counted as one file, and deletion never removes a path that leads to the kept file.

Symlinks and junctions are not scanned or followed, since a link is not a second copy and a directory link can lead back to its own ancestor. Cloud-synced files and folders, such as OneDrive's, are scanned like any other: on Windows they are marked as reparse points too, but they are not links. A cloud file that is not stored locally is downloaded by the sync client when it is hashed.

A link under the scanned folder is still noticed, so it is not broken. When a link leads to one copy in a group, or into a folder holding it, that copy is kept whatever its name, and the KEEP line names the link. When links lead to more than one copy in a group, no copy in that group is deleted.

The copy being kept is checked again before each deletion. If a sync client or an editor rewrites it while the other copies are being deleted, the rest of the group is kept and reported as skipped, because each of them may now be the last copy of the content. After a group's last deletion the kept copy is re-hashed, and a change the quick check could not see is reported as an error.

Deletion never leaves the scanned folder. Each path is resolved, following every link along it, immediately before it is deleted. If a directory under the root has been replaced by a link to somewhere else since the scan, for example while the confirmation prompt was open, the file is kept and reported as skipped.

For example, given these duplicates:
- `C:\photos\vacation\IMG_20240101_123456.jpg`
- `C:\photos\beach.jpg`

`beach.jpg` is kept because its filename is shorter.

## Commands

### Scan

Discovers duplicate files and displays them grouped by content hash. Shows which file would be kept and which would be deleted, along with wasted disk space.

### DryRun

Identical to Scan but formatted as a deletion preview with a summary of how many files would be removed and how much space would be reclaimed. No files are modified.

### Deduplicate

Performs the actual deduplication. Prints the same per-group `KEEP`/`DELETE` listing DryRun does, so every path that is about to be removed is on screen before the confirmation (`y/N`) prompt is asked. Reports the number of files deleted and disk space reclaimed.

### Stats

Displays statistics including total files, unique files, duplicate count, wasted space, duplicates broken down by file extension, and the largest duplicate groups by wasted space.

## Requirements

- .NET 10.0 SDK or later
