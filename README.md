# Duplicate Hunter

A Windows desktop app (WPF, .NET 8) that finds duplicate and near-duplicate files, shows which copy is worth
keeping, and gets rid of the rest - by moving it to a folder or deleting it.

Music gets its own treatment: two rips of the same track rarely have the same bytes, so the app compares the
file names, then the play time, and then hands the group to a ranking that prefers the best bitrate.

## What a scan does

1. **Collects** every file under the folders you added (subfolders optional, hidden/system files optional,
   minimum size optional, extension filter optional).
2. **Compares the bytes**. Files with the same size are hashed - a quick head-and-tail hash first, the full
   SHA-256 only for the ones whose heads already agreed. A copy that was renamed still shows up, no matter
   what it is called.
3. **Compares the names**. Whatever was not caught by the hash is matched by file name: case, accents (`ł`,
   `ø`, `ß`), leading track numbers, punctuation and download noise in brackets (`(Official Video)`,
   `[128kbit_AAC]`) are all ignored first. For music the play time has to agree as well (a tolerance in
   seconds, or a percentage of the track, whichever is larger), so a live take is never thrown away because
   it shares a title with the studio version. Two names that differ in their numbers are never the same file
   (`Track 01` is not `Track 02`, `Movement 2` is not `Movement 3`), and a group never chains: a file joins
   only when it looks like every copy already in the group, so A~B and B~C can no longer drag C into A's
   group and turn a whole library into one "duplicate" set. No name-based group grows past 40 files.
   Files that the byte pass already paired up are not skipped: each byte-identical group becomes the seed of a
   name group, so `track.m4a` (twice, in two folders) and `track.opus` (twice) end up as **one** group of four
   instead of two groups of two. Two byte-identical groups merge only when their names are close **and** their
   play times agree, and with *pair different formats* switched off they are left apart.
4. **Ranks every group**: which copy is kept is decided per group by the priorities (see below), never by a
   global threshold.

Every group is shown with the number of copies, the number of duplicates and how much space reclaiming them
would give back. Rows also say how the group was found (`identical bytes` or `e.g. 97 % name match`).

## Choosing folders

`Add folder...` opens the app's own folder browser: navigate with the path box, the drive list, double-click or
`Up`, then pick **several folders at once** with Ctrl-click, Shift-click or Ctrl+A and press *Add selected*.
The Windows folder dialog only honours a multi-selection on Windows 11, which is why the app does not use it.

## The window

- **Left**: the groups. The kept copy of each group is listed first, with duplicate count and reclaimable size.
- **Right**: the copies inside the selected group - role (keep / duplicate), file name, size, modification
  date, length, bitrate, ranking score and folder.
- **Below the copies**: the metadata panel. Path, size, created and modified dates, and for music the length,
  bitrate, average bitrate, container, title, artist, album and track number. The same panel explains *why*
  the kept copy won ("best bitrate (320 kbps), largest copy (48.2 MB)").
- **Keep the selected copy** overrides the pick for that group only; **Use ranked pick** hands it back to
  the priorities. Every other group keeps following the ranking.
- Double-clicking a copy opens its folder with the file selected.

## Ticking, and acting only on what you ticked

Every group row and every copy row has a box in front of it. The boxes are the **only** thing the move and
delete buttons look at:

- a copy's box is ticked by default, so `Tick all` / `Untick all` are there to narrow things down;
- the kept copy has no box - it is the one staying, and it can never be moved or deleted by accident;
- the group's box ticks or unticks every duplicate inside it at once;
- **Move ticked...** and **Delete ticked...** work on the ticked copies across all groups. Nothing unticked is
  touched, not even in the same group. The delete dialog says how many files it is about to act on.

Both lists take a multi-selection (Ctrl-click, Shift-click, Ctrl+A).

Keyboard:

- **Space** ticks or unticks the selected copies (or, in the groups list, every duplicate in the selected
  groups) - undoable;
- **Del** takes the selected groups, or the selected copies, off the list - undoable, and it touches nothing on
  the disk; deleting files is still the two buttons above, with their own confirmation;
- **Ctrl+Z** undoes a tick, a removal, or a kept-copy override; **Ctrl+Y** (or Ctrl+Shift+Z) redoes it. The
  Undo and Redo buttons in the toolbar do the same and grey out when there is nothing left to step through.

Undo covers the list and the ticks, not the disk: after a move or a delete has really run, the history is
cleared instead of pretending the files could be brought back.

## Priorities

`Priorities...` lists what can make a copy win, each with a weight:

- highest bitrate (6 by default)
- largest file size (5)
- newest modification date (3)
- newest creation date (2)
- longest play time (2)
- closest to the scanned folder (1)

Every enabled row is scaled to 0-1 inside its own group and multiplied by its weight, so the winner is the
best of *these* files: a 320 kbps FLAC beats a bigger 128 kbps MP3, and the larger file wins when everything
else is equal. The weights are saved, and changing them re-decides all groups instantly - nothing is
re-scanned or re-read.

## Matching parameters

`Matching...` controls the scan itself:

- how two files are compared: both passes, identical bytes only, or similar names only
- minimum file size (small files are noise)
- name similarity threshold (85 % by default; lower catches more re-encodes and more false pairs - each row
  shows the percentage it matched at)
- play time tolerance in seconds and in percent
- extension filter (`mp3, flac` - empty means everything)
- subfolders, hidden/system files, music only, pairing different formats (`track.mp3` next to `track.flac`;
  switching it off keeps each container in its own group), and the quick head hash

## Removing duplicates

- **Move ticked...** - pick a target folder. With *keep the original folder
  structure* on, the scanned folder and everything below it is rebuilt under the target, so nothing collides
  and you can see where each file came from; with it off every file lands directly in the target. Names that
  are already taken get a number added unless you tick *replace*.
- **Delete ticked...** - you choose between the Recycle Bin (recoverable) and a permanent delete, and the
  permanent one asks again.

The kept copy is never touched. Groups that shrink to a single file disappear from the list, and the status
line reports what worked and what did not (locked files, missing folders, permissions).

## Exporting

- **Kept paths...** - one kept file path per line, nothing else.
- **Report...** - the whole scan as readable text: every group, the kept copy, its metadata, the duplicates
  and the reason the kept copy won.

## Settings

`%APPDATA%\DuplicateHunter\settings.json` holds the folder list, the matching parameters, the priorities, the
last move target, the window size and the theme (light or dark - the button in the bottom right corner).

## Building

The build runs in GitHub Actions (`.github/workflows/build.yml`, `windows-latest`, .NET 8) and publishes
`DuplicateHunter-win-x64.zip`. Locally:

```
dotnet build src/DuplicateHunter/DuplicateHunter.csproj -c Debug -p:EnableWindowsTargeting=true
```

## Layout

```
src/DuplicateHunter/
  Models/       ScannedFile, DuplicateGroup, MediaInfo, MatchOptions, RankingPreferences
  Services/     DuplicateFinder, NameMatcher, MediaMetadataReader, GroupRanker, FileActions, ExportService
  ViewModels/   MainViewModel
  Views/        MatchOptionsWindow, RankingWindow, MoveDuplicatesWindow
  Themes/       Light, Dark, control styles
```

`MediaMetadataReader` reads container headers only - an MP3 needs its first megabyte, an OGG its last 64 KB,
an MP4 a window at each end - so length and bitrate cost almost nothing even on a large library. It handles
MP3 (including Xing/Info VBR headers and ID3v2 tags), FLAC (STREAMINFO and Vorbis comments), WAV, Ogg
Vorbis/Opus and MP4/M4A.
