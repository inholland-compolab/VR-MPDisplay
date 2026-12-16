from pathlib import Path
import zipfile
import argparse
import fnmatch
import re

# File endings to include
# Mirrors the "# Custom zipped files" section in .gitignore
INCLUDE_SUFFIXES = [
    ".pt",
    ".mp4",
    ".zip",
]

# Output zip file
ZIP_NAME = "big_files.zip"
working_sub_dir = ""  # for example could be "AIMV-Workspace" if you want to zip files inside that subdirectory

parser = argparse.ArgumentParser()
parser.add_argument(
    "--remove",
    action="store_true",
    help="Remove files after successfully adding them to the zip"
)
parser.add_argument(
    "--dry-run",
    action="store_true",
    help="List the top 50 biggest files with sizes and exit without zipping or removing"
)
parser.add_argument(
    "--size-threshold",
    "--threshold",
    type=float,
    default=20,
    help="Minimum file size in MB to include (0 = no threshold, include only by suffix)"
)
args = parser.parse_args()

# Current working directory, making sure we are in AIMV-Workspace
root = (p := Path.cwd()) / (working_sub_dir * (p.name != working_sub_dir))

# Repository root (where .gitignore lives) and path to it
# repo_root = root.parent
repo_root = root
gitignore_path = repo_root / ".gitignore"

# Compute threshold in bytes if set
threshold_bytes = args.size_threshold * 1024 * 1024 if args.size_threshold > 0 else 0


# --- .gitignore sections ------------------------------------------------------
# The "# Custom zipped files" section lists the custom ignored files that SHOULD be zipped.
# Sections outside it ("# Temp", "# label studio", tool templates, ...) mark files
# the apps of the project already ignore (regenerable/build artifacts): those are
# never zipped, even when they match a suffix below. The script reads the existing
# .gitignore generically — no project-specific knowledge is hard-coded.

def parse_sections(path):
    """Return a list of {'header': str, 'patterns': [str]} for a .gitignore file.

    A section starts at a '#' comment line and contains the following non-empty,
    non-comment lines, up to a blank line or the next comment line.
    """
    sections = []
    header = None
    patterns = []

    def flush():
        if header is not None:
            sections.append({"header": header, "patterns": patterns})

    if not path.exists():
        return sections
    with open(path, "r", encoding="utf-8") as f:
        for line in f:
            line = line.strip()
            if not line:
                flush()
                header = None
                patterns = []
                continue
            if line.startswith("#"):
                flush()
                header = line
                patterns = []
                continue
            if header is not None:
                patterns.append(line)
    flush()
    return sections


def translate_glob(pat):
    """Translate a gitignore glob into a regex fragment (no anchors)."""
    out = []
    i, n = 0, len(pat)
    while i < n:
        c = pat[i]
        if c == "\\" and i + 1 < n:
            out.append(re.escape(pat[i + 1]))
            i += 2
        elif c == "*":
            if pat[i:i + 2] == "**":
                j = i
                while j < n and pat[j] == "*":
                    j += 1
                if j < n and pat[j] == "/":
                    out.append("(?:.*/)?")  # a/**/b matches at any depth
                    i = j + 1
                else:
                    out.append(".*")
                    i = j
            else:
                out.append("[^/]*")
                i += 1
        elif c == "?":
            out.append("[^/]")
            i += 1
        elif c == "[":
            j = pat.find("]", i + 1)
            if j == -1:
                out.append(re.escape("["))
                i += 1
            else:
                cls = pat[i + 1:j]
                if cls.startswith("!"):
                    cls = "^" + cls[1:]
                out.append("[" + cls + "]")
                i = j + 1
        else:
            out.append(re.escape(c))
            i += 1
    return "".join(out)


_compile_cache = {}


def compile_pattern(pattern):
    """Compile one gitignore pattern into a matcher for repo-relative paths.

    Git semantics covered: trailing '/' (directory), leading '/' and inner '/'
    (anchored to the repo root), bare names (match at any level), '*' not
    crossing '/', '**' crossing '/', and a match on a directory covering
    everything below it.
    """
    if pattern in _compile_cache:
        return _compile_cache[pattern]
    core = pattern[:-1] if pattern.endswith("/") else pattern
    core = core.strip("/")
    if not core:
        return None
    anchored = "/" in core
    body = translate_glob(core)
    if not anchored:
        body = "(?:.*/)?" + body
    regex = re.compile("^" + body + "(?:/.*)?$")
    _compile_cache[pattern] = regex
    return regex


def matches_section(patterns, rel_posix_path):
    """True if the last pattern matching the path is positive (gitignore rules)."""
    covered = False
    for pat in patterns:
        if pat.startswith("!"):
            regex = compile_pattern(pat[1:])
            if regex and regex.match(rel_posix_path):
                covered = False
        else:
            regex = compile_pattern(pat)
            if regex and regex.match(rel_posix_path):
                covered = True
    return covered


def is_reincluded_exception(patterns, rel_posix_path):
    """True if a pattern in this section matches the path but a later '!'
    negation re-includes it — a deliberate git-tracking exception (gitignore
    semantics: last matching pattern wins, and it is a negation)."""
    covered = False
    saw_match = False
    for pat in patterns:
        if pat.startswith("!"):
            regex = compile_pattern(pat[1:])
            if regex and regex.match(rel_posix_path):
                saw_match = True
                covered = False
        else:
            regex = compile_pattern(pat)
            if regex and regex.match(rel_posix_path):
                saw_match = True
                covered = True
    return saw_match and not covered


sections = parse_sections(gitignore_path)

# The "# Custom zipped files" section is the zip section (legacy "# Big files"
# header is still accepted so an un-renamed .gitignore keeps working)
def is_zip_header(sec):
    h = sec["header"].lower()
    return "custom zipped" in h or "big" in h

zip_section = next((s for s in sections if is_zip_header(s)), None)
other_sections = [s for s in sections if s is not zip_section]


# --- File scan -----------------------------------------------------------------
# A file goes into the zip when the "# Custom zipped files" section lists/covers it, when
# its suffix is in INCLUDE_SUFFIXES, or when it is above the size threshold —
# unless it is covered by a section outside "# Custom zipped files": those files are
# ignored because of the apps of the project and are never zipped.
# Exception: files re-included by a '!' negation (e.g. '*.apk' plus
# '!apk/Production/**/*.apk') are deliberately git-tracked: they are ALWAYS
# added to the zip but NEVER added to the "# Custom zipped files" section,
# and the script warns about them.
# Nested .gitignore files (relative to their own directory) exclude files too.
nested_ignores = []
for gi in root.rglob(".gitignore"):
    if not gi.is_file() or gi == gitignore_path:
        continue
    if ".git" in gi.relative_to(repo_root).parts:
        continue
    nested_ignores.append((gi.parent, parse_sections(gi)))

files_to_zip = []
big_files_for_gitignore = []
exception_files = []  # '!' re-included (tracked) files: zip them, never gitignore them
for f in root.rglob("*"):
    if not f.is_file():
        continue
    if f.name == ZIP_NAME:
        continue

    rel_parts = f.relative_to(repo_root).parts
    # Git internals are excluded by git itself; never zip or list them
    if ".git" in rel_parts:
        continue
    rel = f.relative_to(repo_root).as_posix()

    # Outside-section coverage wins: never zip, never add to .gitignore
    excluded = any(matches_section(s["patterns"], rel) for s in other_sections)
    if not excluded:
        for base, secs in nested_ignores:
            if f.is_relative_to(base) and any(
                matches_section(s["patterns"], f.relative_to(base).as_posix()) for s in secs
            ):
                excluded = True
                break
    if excluded:
        continue

    # Deliberate git exception: an ignore pattern matches but a '!' negation
    # re-includes the file (e.g. apk/Production APKs). Always zip it so the
    # working tree stays lean, but never add it to the gitignore section —
    # it must stay tracked — and warn the user.
    exception = any(is_reincluded_exception(s["patterns"], rel) for s in other_sections)
    if exception:
        exception_files.append(rel)
        files_to_zip.append(f)
        continue

    in_zip_section = zip_section is not None and matches_section(zip_section["patterns"], rel)
    matches_suffix = any(f.name.endswith(suffix) for suffix in INCLUDE_SUFFIXES)
    above_threshold = (args.size_threshold > 0 and f.stat().st_size > threshold_bytes)

    if in_zip_section or matches_suffix or above_threshold:
        files_to_zip.append(f)

    # Candidate for the .gitignore sync: above the threshold, no suffix pattern
    # covers it, and the section does not list it yet
    if above_threshold and not matches_suffix and not in_zip_section:
        big_files_for_gitignore.append(f)

if exception_files:
    print()
    print("WARNING: {} file(s) match an ignore pattern but are re-included by a '!'".format(len(exception_files)))
    print("negation (deliberate git exceptions, e.g. apk/Production APKs).")
    print("They were added to the zip but NOT to the '# Custom zipped files' section:")
    print("We keep them tracked in git and exclude them from the ignore section.")
    for rel in exception_files:
        print("  {}".format(rel))

# Dry run: list top 50 biggest files and exit
if args.dry_run:
    # Collect (file, size) pairs for sorting
    file_sizes = [(f, f.stat().st_size) for f in files_to_zip]
    # Sort by size descending (largest first)
    file_sizes.sort(key=lambda x: x[1], reverse=True)
    # Take top 20
    top_files = file_sizes[:50]

    def format_size(size_bytes):
        """Convert bytes to human-readable format (KB, MB, GB)."""
        if size_bytes < 1024:
            return "{:.0f} B".format(size_bytes)
        elif size_bytes < 1024 * 1024:
            return "{:.2f} KB".format(size_bytes / 1024)
        elif size_bytes < 1024 * 1024 * 1024:
            return "{:.2f} MB".format(size_bytes / (1024 * 1024))
        else:
            return "{:.2f} GB".format(size_bytes / (1024 * 1024 * 1024))

    print("Dry run: Found {} matching files.".format(len(files_to_zip)))
    print("Top {} biggest files:".format(len(top_files)))
    for i, (file, size) in enumerate(top_files, 1):
        rel_path = file.relative_to(root)
        print("  {}. {} — {}".format(i, rel_path, format_size(size)))

    # Preview of gitignore sync (not applied during dry run)
    if big_files_for_gitignore:
        print()
        print("Would add to .gitignore '# Custom zipped files' section:")
        for file in big_files_for_gitignore:
            print("  {}".format(file.relative_to(root)))

    print()
    print("Dry run complete. No files zipped, removed, or added to .gitignore.")
    exit(0)

# Create zip while preserving directory structure
with zipfile.ZipFile(
    ZIP_NAME,
    mode="w",
    compression=zipfile.ZIP_DEFLATED
) as zf:
    for file in files_to_zip:
        zf.write(file, arcname=file.relative_to(root))

print("Added {} files to '{}'".format(len(files_to_zip), ZIP_NAME))

# Remove originals only if requested
if args.remove:
    removed = 0

    for file in files_to_zip:
        try:
            file.unlink()
            removed += 1
            print("Removed: {}".format(file))
        except Exception as e:
            print("Failed to remove {}: {}".format(file, e))

    print("Removed {} files".format(removed))

# --- GITIGNORE SYNC (only when not dry run) ---
# Add every above-threshold file that is NOT covered by INCLUDE_SUFFIXES and NOT
# covered by a section outside "# Custom zipped files" to the "# Custom zipped"
# section of
# .gitignore, as its repo-relative path.
# Skipped (to avoid duplicates):
#   - files whose suffix is in INCLUDE_SUFFIXES (*.pt / *.mp4 patterns cover them)
#   - paths already listed in the section
#   - paths already matched by an existing pattern in the section
# The edit is insert-only: existing lines are never rewritten or reordered.
if big_files_for_gitignore and gitignore_path.exists():
    # Read preserving original line endings (file may use CRLF)
    with open(gitignore_path, "r", encoding="utf-8", newline="") as f:
        raw = f.read()

    lines = raw.splitlines(keepends=True)

    # Detect dominant line ending for inserted lines
    newline = "\r\n" if "\r\n" in raw else "\n"

    # Locate the "# Custom zipped files" header (legacy "# Big files" accepted)
    header_idx = None
    for i, line in enumerate(lines):
        low = line.lstrip().lower()
        if low.startswith("# custom zipped") or low.startswith("# big"):
            header_idx = i
            break

    if header_idx is not None:
        # Collect existing entries until the first blank line (end of section)
        existing_entries = []
        insert_at = header_idx + 1
        j = header_idx + 1
        while j < len(lines) and lines[j].strip() != "" and not lines[j].lstrip().startswith("#"):
            entry = lines[j].strip()
            if entry:
                existing_entries.append(entry)
            insert_at = j + 1
            j += 1

        # Determine which big files still need to be added (no duplicates)
        def already_covered(posix_path):
            for entry in existing_entries:
                if entry == posix_path:
                    return True
                # glob pattern match against the path or just the file name
                if fnmatch.fnmatch(posix_path, entry) or fnmatch.fnmatch(
                    posix_path.rsplit("/", 1)[-1], entry
                ):
                    return True
            # INCLUDE_SUFFIXES patterns are in the section anyway; guard here too
            return any(posix_path.endswith(s) for s in INCLUDE_SUFFIXES)

        new_entries = []
        for file in big_files_for_gitignore:
            rel = file.relative_to(repo_root).as_posix()
            if not already_covered(rel):
                new_entries.append(rel)

        if new_entries:
            # Insert the new paths right after the section's last entry
            inserted = [entry + newline for entry in new_entries]
            lines[insert_at:insert_at] = inserted
            with open(gitignore_path, "w", encoding="utf-8", newline="") as f:
                f.writelines(lines)
            print(
                "Added {} file(s) to .gitignore '# Custom zipped files' section:".format(
                    len(new_entries)
                )
            )
            for entry in new_entries:
                print("  {}".format(entry))
        else:
            print(".gitignore '# Custom zipped files' section already up to date (no duplicates added)")
    else:
        # No "# Custom zipped files" section yet — create one at the end of .gitignore
        block = [newline, "# Custom zipped files" + newline]
        for suffix in INCLUDE_SUFFIXES:
            block.append("*" + suffix + newline)
        for file in big_files_for_gitignore:
            rel = file.relative_to(repo_root).as_posix()
            if not any(rel.endswith(s) for s in INCLUDE_SUFFIXES):
                block.append(rel + newline)
        with open(gitignore_path, "w", encoding="utf-8", newline="") as f:
            f.writelines(lines + block)
        print("Created .gitignore '# Custom zipped files' section with big-file entries")