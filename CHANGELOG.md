# Changelog

What changed in each version of SenseDeck. The newest version is always on the
[releases page](https://github.com/athathin/SenseDeck/releases/latest), and SenseDeck installs it by itself (Settings › System).

## 0.2.8 (27 Dec 2026)

Fixed:
- A settings or data file that another program holds open for a moment no longer makes SenseDeck start empty, and a damaged one is kept as a copy.

## 0.2.7 (24 Dec 2026)

Security:
- Updates are only installed when they carry the developer's signature. A file that somebody else puts on SenseDeck's GitHub page is never
  installed; Settings › System then says so.
- As administrator, SenseDeck keeps the files it unpacks in a folder that other programs can't change.
- Starting with Windows uses a copy of SenseDeck in Program Files that other programs can't change.

New:
- Settings › System › Administrator rights: a switch for starting SenseDeck as administrator, and a "Restart as administrator" button.

Changed:
- SenseDeck always opens on Overview.

## 0.2.6 (23 Dec 2026)

New:
- Settings › System › Shortcuts: switches that put SenseDeck on the desktop and in the Start menu, or take it away again.

## 0.2.5 (22 Dec 2026)

Fixed:
- When the history couldn't be saved for a moment (a full disk, a locked file), later readings could show up under another sensor's name.
- The list of past alerts can no longer be damaged when the PC turns off while it is being saved.

## 0.2.4 (22 Dec 2026)

Fixed:
- An update whose download stalls no longer keeps SenseDeck from opening: after 30 seconds without any data it gives up, SenseDeck starts
  as it is, and the update is tried again later.

## 0.2.3 (19 Dec 2026)

Fixed:
- The Settings window is now a normal window: it has its own taskbar button, other windows can go in front of it,
  and minimizing it sends it to the taskbar instead of a small bar at the bottom of the screen. It still opens
  over SenseDeck's window and closes with it.

## 0.2.2 (19 Dec 2026)

Changed:
- The theme changes at once: picking Dark, Light or Follow Windows in Settings › Appearance repaints every open window,
  the graphs, the title bars and the tray menu straight away, with no restart. Follow Windows also follows Windows while
  SenseDeck runs.

## 0.2.1 (13 Dec 2026)

Fixed:
- The graphs look even: a chart with minute history shows every line by the minute (the last hour's readings, one a
  second, made a spiky end next to smooth minutes), and a line breaks where nothing was read instead of drawing a
  straight line across. The pale lowest-to-highest bands are gone; the box under the mouse still shows each minute's
  lowest and highest.
- Games › Count a program as a game: the list of programs was white with pale text in the dark theme. Lists now
  follow the theme.

## 0.2.0 (13 Dec 2026)

New:
- A light theme. Settings › Appearance picks Dark, Light or Follow Windows; the new look comes with the next start
  (Restart now does it at once). The title bar and the tray menu follow it too.
- Settings are a window of their own, laid out like GameDeck's: sections on the left (General, Sensors, Power, Games and health, Overlay and Logging),
  then Appearance, System and Support, the same in every Deck app.
- Uninstall in Settings › System. With AppDeck installed it does it (and keeps its list right); without it, SenseDeck removes
  itself: its shortcuts and start-up entry go, and its folder (and, if you tick it, its data) go to the Recycle Bin.
- Settings › Support: Donate with PayPal, the GitHub page, and Report a problem.

## 0.1.3 (13 Dec 2026)

Bug fixes:
- Updates and release notes work even when GitHub's limit is reached. GitHub answers the Deck apps' questions only 60
  times an hour per PC, for all of them together; after that SenseDeck said "GitHub couldn't be reached" and the release notes
  couldn't be read. It now reads the newest version from GitHub's release page and the notes from the changelog, which
  have no such limit.
- No more build warnings from the tray menu code.

## 0.1.2 (13 Dec 2026)

Bug fixes:
- **Drive health** no longer mistakes an NVMe drive's wear for bad sectors. NVMe drives number their health readings
  differently from SATA drives, so the daily check read "5 % used" as "5 reallocated sectors" and would have warned
  "has more bad sectors" as the drive wore by another percent.
- The daily drive check now does see an NVMe drive's media errors and critical warning (it was looking them up by a
  name it never stored, so they always read 0).
- The tray menu's highlight sits evenly inside the menu (it leaned to one side), lined up with the separators.

## 0.1.1 (13 Dec 2026)

Bug fixes:
- The release notes window shows its ✕ (close) button properly again: it was cut down to a "›".

## 0.1.0 (13 Dec 2026)

The first release on GitHub. Version numbers start again from 0.1.0 here.

New:
- **Updates**: SenseDeck installs new versions from GitHub by itself, when it starts and once a day while it waits in
  the tray (Settings › Updates, on by default). Check now, any time, from the same card.
- **Release notes** after each update: what changed, as updates and bug fixes, with a link to report a bug, request a
  feature, or share a thought. Settings › Updates shows them again, or turns them off.
