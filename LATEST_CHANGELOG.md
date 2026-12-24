## v1.3.27 (patch)

Changes since v1.3.26:

- Test that a root which cannot be resolved is refused (Claude)
- Test the file-system boundary without mounting anything (Claude)
- Stay on the root's file system, and never delete across devices [patch] (Claude)
- Refuse a root that reaches version-control metadata through a link [patch] (Claude)
- Skip a group whose kept copy was swapped for a file link [patch] (Claude)

