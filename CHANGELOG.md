# Changelog

All notable changes to PearUI are listed here. The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/).

## [Unreleased]

### Added
- **Clipboard history filters, and copied images if you want them.** Filter the history by All, Text, Links or Images. Settings → Menu Bar has "Keep copied images", off by default because screenshots can be private: when it's on, images copied without any text (up to 8 megapixels, the 30 most recent unpinned ones) are kept encrypted for your Windows account on this PC. Turning it off stops saving new images; saved ones stay until you delete them or clear the history.
- **The Shelf**, a place to hold files while you gather them. Drop files on it (or on the thin tab at the right edge of the screen), switch apps, then drag them all out together. It keeps links only, so nothing is copied or moved, and it remembers them between restarts. Open it from a hot corner or a keyboard shortcut ("Show or hide the Shelf"); it works fully from the keyboard (`Ctrl` + `V` adds copied files, `Enter` opens, `Delete` removes, `Esc` hides). Turn it on in Settings → Desktop & Stage. Like clipboard history, its saved list is never overwritten when it can't be read.
- **Desktop widgets:** Clock, Calendar, Battery and System Stats, each in a small or medium size. They sit behind your windows, never take the keyboard focus, and pause while the PC is locked or a full-screen app is in front. Add and resize them in Settings → Desktop & Stage, drag one to move it, or right-click it for its size. A keyboard shortcut ("Show or hide widgets") can turn them all on or off.
- The new text is translated into all 15 languages (unreviewed by native speakers, like the earlier ones).

### Fixed
- **Clipboard history is never wiped by a file PearUI couldn't read.** If the saved history can't be read when PearUI starts (the file is locked or damaged, for example), PearUI now leaves it untouched for that session and tries again at the next start. It used to save an empty history over it.
- **Events from calendar links show their real length.** They used to end the moment they started, so an event lasting several days showed only on its first day.

### Security
- **Clipboard history respects both ways Windows lets an app opt out.** Content an app marks as "don't keep in clipboard history" through either Windows clipboard format is now skipped; before, only one of the two formats was checked. If the clipboard changes while PearUI is reading it, that capture is dropped rather than mixing two copies.
- **A calendar link can no longer stall or flood the calendar.** A calendar larger than 10 MB is refused with a clear message. A repeating event that never happens, or one that repeats every minute or second, is left out with a note instead of freezing the calendar popup, and reading a calendar gives up after 10 seconds.

## [1.6.3] - 2026-12-02

### Added
- **Choose your sound output from the menu bar.** The Sound popup now lists your playback devices (speakers, headset…) under "Output", with a check on the current one. Click another to make it the default for apps, media and calls. It only shows when Windows has two or more active devices.

### Changed
- **Less space between Control Center and the date and time** in the menu bar.

### Fixed
- **Mouse and keyboard no longer drop out for a second or two while gaming.** *Why:* PearUI's global keyboard and mouse hooks ran on the UI thread, and Windows holds every key press and click, in every app, until a hook answers, so a busy PearUI froze input system-wide. *What changed:* the hooks now run on their own high-priority thread that does nothing but answer them. Thanks to rgourley (@rgourley). (#23, #35)
- **The Sound popup and the volume icon showed "muted" when the sound was on.** *Why:* the call that finds your audio device failed every time inside PearUI, so the volume read as "none". *What changed:* the device is now found the same way the app volume mixer already does it.

## [1.6.2] - 2026-12-01

### Added
- **Tab cycles through your search results.** In All Apps and in Spotlight search, Tab moves to the next result and Shift+Tab to the previous one, wrapping around at the ends. All Apps now highlights the selected app while you search, and Enter opens that app (it used to open the first app on the page, with nothing showing which one that was).
- **A custom keyboard shortcut for each Hot Corner.** Choose "Custom Shortcut…" in a corner's list in Settings, record the keys, and PearUI presses them when the pointer rests in that corner, for example Win+Shift+S for a screenshot. The shortcut needs Ctrl, Alt, Shift or the Windows key (function keys can stand alone), and like the other corners it stays quiet over a game or a full-screen app. Thanks to Glladios (@Glladios) for the idea. (#20)

### Changed
- **PearUI uses less memory while it sits in the background.** A few seconds after start-up, and then every few minutes, it hands memory it no longer needs back to Windows, and it runs with a leaner garbage collector.
- **Vietnamese translations polished** for the 1.6.1 features, with the remaining Finder and disk texts translated. Thanks to Khánh Đăng Đỗ Trần (@0908-kd). (#30)
- **The last Finder texts are translated in every language:** "Removable Disk" and the two messages shown when an archive cannot be opened or unpacked (unreviewed by native speakers, like the earlier ones).

### Fixed
- **About This PC shows more of your hardware correctly.** The battery's design and full capacity and its charge cycles now appear on laptops where Windows only lets administrators read them. Virtualization shows as on when Hyper-V or Core Isolation hides the BIOS setting. Cache sizes under 10 MB keep their decimals, and under 1 MB show in KB (512 KB no longer reads as 1 MB). Memory makers are recognised from the long 12-character codes some laptops report (Samsung, SK hynix and others). Drives are listed even when Windows' storage query returns nothing, and a laptop's own screen is named "Built-in Display" when Windows gives it no name. Thanks to Khánh Đăng Đỗ Trần (@0908-kd). (#33)
- **The auto-hiding menu bar comes back while All Apps is open.** *Why:* the check that keeps the bar away from full-screen games also counted All Apps, a window that covers the whole screen, so moving the pointer to the top edge did nothing while it was open. *What changed:* PearUI's own windows are no longer mistaken for a game, and real games and full-screen apps are still left alone.

## [1.6.1] - 2026-12-01

### Added
- **Finder**, PearUI's own file browser in the style of the Mac one, opened with `Win` + `E` in place of File Explorer (press it again while Finder is in front to hide it; it keeps its place). Settings → General has "Win+E opens Finder instead of File Explorer" to get File Explorer back, and the Dock's File Explorer icon follows it.
  - A frosted window with a see-through sidebar (Favorites, OneDrive, This PC, your drives, Recycle Bin), back and forward, icon and list views, sorting, search, a path bar, and the red, yellow and green buttons.
  - Pictures, videos, PDFs and documents show a real preview instead of a generic icon.
  - Opening a zip unpacks it next to itself, as Finder does (a folder named after the archive, or the single item inside it); tar, gz, 7z and rar work too. Compress in the right-click menu makes a zip.
  - **Recycle Bin** in Finder's own look, over the real bin, so anything deleted anywhere shows up: Put Back, Delete Immediately and Empty. The Dock's Trash icon opens it.
  - **This PC** shows each drive as a card with a bar of how full it is and "x free of y", C: first.
  - Space shows Quick Look; Enter opens; F2 renames; Delete moves to the Recycle Bin; Ctrl+Shift+N makes a folder; copy, paste and drag and drop work. Dragging the window to the top edge zooms it below the menu bar.
  - Finder shows as running on the Dock icon, in Alt+Tab and in Mission Control, and the menu bar reads "Finder" with its own File, Edit, View and Go menus.

- The Downloads stack's button reads "Open in Finder" and opens Finder at Downloads (File Explorer when Win+E is set to it). Its file thumbnails show real previews, the right way up.
- The Dock's Trash icon and its right-click Open open Finder's Recycle Bin (Windows' own when Finder is turned off).
- The new Finder text is translated into all 15 languages (unreviewed by native speakers, like the earlier ones).

- **Every language is brought up to date.** The 1.5.8 to 1.6.0 features were still in English in most languages: Activity Monitor, the Alt+Tab switcher, the Mac window-button, Dock and Reveal delay settings, the power-menu countdowns, the winget command descriptions, the Performance and Debloat pages, the context menus and the menu bar extras. About 2,800 translations were added across the 14 other languages; Simplified Chinese had the most missing (it was reported with a list of the gaps) and now has them all. Like the earlier ones, they were written for this release and haven't all been reviewed by native speakers, so corrections are welcome. The Dutch "Print…" menu item now reads "Afdrukken…".

### Fixed
- **Windows apps no longer show their own minimize, maximize and close buttons when they open.** Calculator, Settings and other Windows (Store) apps create their window hidden and reveal it a moment later, and PearUI only gave them their red, yellow and green buttons after that, so Windows' buttons showed for a blink first. The buttons are now made while the window is still hidden and appear in the same frame as the window. This needs the helper inside the app (Settings → General → "Put them inside each app").

## [1.6.0] - 2026-11-30

### Added
- **Mac-style window animations.** The red button fades the window out. The yellow button pulls it into its Dock icon with the genie effect, narrowing to a thin neck at the icon, and clicking that icon opens it back out of the Dock. A click on a Dock icon now toggles: the app in front minimizes into the icon, a minimized app opens out of it. It works for the buttons on every window (including the ones inside other apps) and for Window → Close / Minimize in the menu bar. Hold Shift while minimizing or restoring for slow motion. Windows that PearUI did not minimize itself, and games, are restored as before without the animation. It plays whatever the "Animation effects" switch in Windows says; turn it off with "Animate closing and minimizing" in Settings → General.
- **Reveal delay and ignored corners for the auto-hiding menu bar.** With "Automatically hide and show the menu bar" on, two new sliders in Settings → Menu Bar set how long the pointer must stay at the top edge before the bar appears (0–2000 ms, 120 ms as before) and how much of each top corner is ignored (0–400 px, off by default), so the bar stops popping up by accident. Thanks to Nikhil (@FNXDOOM). (#27)

### Changed
- **Vietnamese translations updated** for the 1.5.8 and 1.5.9 features (Activity Monitor, the Alt+Tab switcher, Mac window buttons, Stage Manager, Hot Corners, Performance and Terminal commands, and more). Right-click menus in the Dock, All Apps and Background Apps are now translated too, and the Hot Corners choices are translated while the saved value stays the same. Thanks to Khánh Đăng Đỗ Trần (@0908-kd). (#24)

### Fixed
- **Games that run in full screen no longer drop out of full screen while PearUI is running.** *Why:* a full-screen game gives up and minimizes itself as soon as another window appears on top of it, and PearUI had several ways of doing that. The main one: when a game enters full screen, Windows changes the display mode, and PearUI answered by rebuilding the menu bar and the Dock about two seconds later, which put new windows over the game every time. Smaller ones: the menu bar and the Dock could stay on top; the menu bar kept 28 pixels of the screen reserved, so the game saw a desktop too small to switch to full screen; "shake to find the pointer" drew a big pointer over the game when the mouse moved around its menus; Stage Manager could minimize the game's own window while it started; and notification banners could pop up over it. Many games also run full screen in a window with a title bar, which PearUI did not recognize as full screen. Windowed games were never affected. *What changed:* PearUI now recognizes a game (by where it is installed, or a game engine or anti-cheat next to it) and any full-screen window. While one is in front, nothing is rebuilt or shown over it, the menu bar and the Dock hide at once and return only after it has gone, the reserved screen space is given back, and shake to find the pointer, Stage Manager and notification banners stay off it. A game is also brought back the way Alt+Tab does it, and the in-app window buttons follow the same rules.

## [1.5.9] - 2026-11-30

### Fixed
- **Mac window buttons were off, and on the left, after updating.** A new default only reached people with no settings file, so everyone upgrading kept the old saved values (off, left). PearUI now carries out a one-time settings migration on the first start of this version that turns the buttons on and puts them on the right, in place of the Windows buttons. The same one-time migration also turns on the Dock and hides the Windows taskbar while PearUI runs (the taskbar comes back when you quit), which are now the defaults. After that, your own choices in Settings are never overridden.

## [1.5.8] - 2026-11-30

### Added
- **Activity Monitor**, styled after the Mac app, opens in place of the Windows Task Manager. Press `Ctrl` + `Shift` + `Esc`, choose Force Quit… in the pear menu, or search for "Activity Monitor". Tabs for CPU, GPU, Memory, Energy, Disk and Network list every process, with a live graph and totals under the list, a search box, and a button to quit the selected process (Quit asks it to close, Force Quit ends it at once). Without administrator rights Windows gives no per-process network traffic, so the Network tab graphs the whole machine. Turn the shortcut off in Settings → General to get the Windows Task Manager back.
- **Mac window buttons on every window.** Windows get red, yellow and green buttons at the top right in place of the Windows minimize, maximize and close buttons. On by default; turn it off in Settings → General ("Mac window buttons"). A second checkbox, "Put them inside each app" (on by default), loads a small DLL (`PearHook64.dll`) into ordinary apps so every window has the buttons, not only the one in front. Apps that draw their own title bar (Brave, VS Code, Discord, Steam, File Explorer, Store apps) get a matching strip over it. Games, 32-bit apps, apps running as administrator and programs listed in `WindowControlsExcludedApps` are never touched. If an app freezes its buttons hide until it answers, and everything comes out of the apps when you switch it off or quit PearUI.
- **Traffic lights in PearUI's own windows** (Settings, About This PC, Activity Monitor, Terminal, the update window and the Welcome tour), in the same order and on the same side as the ones on other apps. They show their symbols on hover and go grey while the window is not in use.
- **Mac app switcher on Alt+Tab.** Hold Alt and press Tab for a row of app icons (one per app, most recently used first); keep pressing Tab or use the arrow keys to move, and let go of Alt to switch. While it is open, Q quits the selected app, H hides it and Esc closes the switcher. A quick tap goes straight to the previous app, and it leaves Alt+Tab to Windows while a game is in front. Turn it off in Settings → General.
- **Vietnamese (Tiếng Việt)** is now a built-in language, bringing PearUI to 16 languages. Thanks to Khánh Đăng Đỗ Trần. (#21)

### Changed
- **Dock magnification** follows the pointer more closely and feels more like macOS: the icon under the pointer always reaches full size, even near the ends of the Dock, neighbouring icons make room smoothly instead of overlapping, and the spring reacts faster while you hover and settles gently when you leave. Thanks to Khánh Đăng Đỗ Trần. (#22)
- A new File Explorer icon in the default icon set.

## [1.5.7] - 2026-11-29

### Added
- **Languages.** PearUI now follows the language of Windows and ships with 15 languages built in: English, Português (Brasil), Español, Français, Deutsch, Italiano, 日本語, 한국어, 简体中文, Русский, हिन्दी, Türkçe, Nederlands, Polski and Bahasa Indonesia. The Welcome tour starts with a language step (like macOS Setup), and you can change it later in Settings → General (restart PearUI to apply). Anything without a translation stays in English. Translations were written for this release and haven't all been reviewed by native speakers, so corrections are welcome. To add a language, copy `src/PearUI/Core/LocPtBr.cs`, translate the values and add one line to `Loc.Languages`. (#12)
- **Move and snap windows from the menu bar.** The empty part of the menu bar works like the title bar of the window in front: drag to move it (a maximized window is restored first) and double-click to maximize or restore. Near the edges of the screen the window snaps, with a glass outline showing where it will go: maximize at the top, halves at the left and right, quarters in the corners. Hold it at the far left or right edge to carry it to the next virtual desktop.
- **Arrange the menu bar status items.** Drag the items on the right of the menu bar into the order you like, or hide them behind a button, like the hidden icons of the Windows taskbar. Click a hidden item to use it; right-click it to bring it back to the bar.
- **A full-screen power menu**, like KDE's: the blurred wallpaper with Sleep, Restart, Shut Down, Log Out and Lock in the middle. Restart, Shut Down and Log Out count down (30 seconds for Restart and Shut Down, 10 for Log Out) and then happen by themselves; click the action again to go right away.
- **Force Quit** in the right-click menu of a running app in the Dock, below Quit. It ends the app right away, without asking it to close, for apps that have stopped responding. Unsaved work in that app is lost. (#14)
- **Accessibility statement** (`ACCESSIBILITY.md`): what PearUI aims for, what is known not to work yet, and how to report a barrier.
- **GitHub Discussions** for questions, ideas and showing your setup.

### Changed
- The arrow of the background-apps button turns to point down while its popup is open (#11).
- The song in the menu bar shows its name only while there is room: when the app menus and the items on the right would run into each other, only the play or pause icon is left.
- The pear menu has **Restart PearUI**.
- Restart, Shut Down and Log Out no longer ask "Are you sure?" in a box; the power menu's countdown replaces it.

### Fixed
- Stage Manager shows the window itself in its strip instead of just the app icon, even for windows you minimized yourself or that were open before it started (it no longer needs the window to be opened first). Those previews are live and flat; windows it tucked away itself keep their tilted picture.
- The sound item in the menu bar no longer disappears and comes back now and then: it is only hidden when there really is no sound device, not when Windows misses one answer.
- **Sleep** on PCs that only have Modern Standby (many laptops) now works: PearUI locks the PC and Windows goes to sleep by itself after the idle time set in Windows, instead of the command silently doing nothing.
- Notifications you dismiss or clear in PearUI are now removed from Windows' own list too, so they don't come back.

## [1.5.6] - 2026-11-29

### Added
- **Notifications in PearUI's own look.** Windows notifications slide in at the top right as PearUI banners: click one to open its app, press the x to close it, or swipe it to the right to throw it away. The bell in the menu bar lists the same notifications (swipe one to clear it, or use Clear All) and has the Do Not Disturb switch. Windows' own pop-up banners are turned off for your apps while this is on (the notifications still reach the list) and come back when PearUI quits or you switch it off in Settings → Menu Bar. PearUI only reads the notifications Windows already stores on your PC.
- **More menu bar items**, each one switchable in Settings → Menu Bar:
  - **Disks**: how full each drive is; click one to open it.
  - **Brightness**: a slider, shown when the screen supports it.
  - **Microphone and Camera**: always there, orange or green with the names of the apps while one is using it. From there you can turn the microphone or the camera off for every app. Windows' own Settings page applies the change, out of sight for a second or two, and you are taken back to the window you were in. The icon is slashed while it is off.
- **Menus that suit the app in front.** The menu bar shows ready-made menus for common apps instead of the same five for everything: browsers (Chrome, Brave, Edge, Firefox, Vivaldi, Opera) get History and Bookmarks, File Explorer gets a Finder-style Go menu and view modes, and VS Code gets Selection, Go and Terminal. Every item sends the app's own keyboard shortcut.
- **Calendar.** Click the clock for a calendar and your agenda. Add your Google, Outlook or iCloud calendar with its private iCal link (kept encrypted for your Windows account).
- **Drop-down Terminal** (Settings → General, off by default), like Yakuake: `Win` + `T` slides PearUI Terminal in from the top of the screen to the middle, and the same key slides it back up and away. It keeps its size and its tabs, and can also slide away when you click somewhere else.
- **Your own order in All Apps.** Press and hold an app and drag it: drop it on the edge of another tile (a bar shows where it will go) to place it there, or on the middle of a tile to make a folder. You can also right-click an app or folder and choose Move Earlier, Move Later or Move to Start, and "Sort Alphabetically" puts everything back. Folders come first unless you switch that off in Settings → Desktop & Stage. The background-apps flyout can be ordered too (right-click an app).
- **Run as Administrator** in the right-click menu of an app in All Apps, in the Dock and in the background-apps flyout.

### Changed
- **Control Center** has a new look, closer to macOS Big Sur: one card for Wi-Fi, Bluetooth and Dark Mode, a Focus card, Stage Manager and Screen Mirroring as square tiles, then Display, Sound and now-playing, all in one frosted-glass panel. The row of shortcut buttons and the right-click lists on Wi-Fi and Bluetooth are gone.
- **Rearranging Dock icons** is animated like macOS: the icon you drag lifts and follows the pointer, the others slide out of its way, and it settles into place when you let go.
- The **update window** is frosted glass like Settings and About This PC.

### Fixed
- **Focus** (Control Center) now really silences notifications. Windows only reads that setting when its notification service starts, so PearUI restarts the service when you turn Focus on or off. Before, banners from apps such as WhatsApp kept popping up until the next sign-in.

### Removed
- Apps that live in the system tray no longer show in the Dock. It shows only apps that have a window, plus the ones you pinned. The menu bar's background-apps flyout still lists and quits tray apps.

## [1.5.5] - 2026-11-28

### Added
- **App icon styles** (Settings → Dock → App Icons). Choose how every app icon looks:
  - **Original**: the apps' own icons.
  - **Big Sur**: each icon on a soft rounded-square tile, like macOS.
  - **WhiteSur**: icons from the free, open-source WhiteSur macOS icon theme, fetched on your PC for the apps that have a match (apps without one get a Big Sur tile). Newly installed apps are picked up when PearUI starts.
- **Per-app icons.** Right-click an app in All Apps and choose **Icon** to give just that app the original icon, a Big Sur tile or a WhiteSur icon. A change in All Apps also applies to the same app in the Dock, and the other way round.
- **Real macOS icons** (optional). Paste your own free API key from macosicons.com (50 searches a month) in Settings, then choose **Icon → macOS Icon…** to pick one from the community library, with the artist's name shown. Only the icons you pick are saved, on your PC. They belong to their artists and are for personal use.
- The Dock's **Downloads**, **All Apps** and **Recycle Bin** follow the icon style too, and each has the same **Icon** choices in its right-click menu. WhiteSur even has a separate picture for a full Recycle Bin.

### Changed
- Icons from every style are trimmed and sized alike, so Big Sur tiles, WhiteSur icons and macOS icons all look the same size.
- Choosing an icon style in Settings applies to every app and drops earlier per-app choices.
- The macOS icon picker waits for you to press **Search** instead of searching as soon as it opens, so you can edit the name first and save your monthly searches. It starts from the macOS name of the app (for example "Trash" for the Recycle Bin and "Finder" for File Explorer).

### Fixed
- A different macOSicons API key now starts with a fresh search count instead of inheriting the old key's.

## [1.5.4] - 2026-11-28

### Added
- **About This PC** (pear menu): a detailed look at your computer in a frosted-glass window styled after About This Mac, with your wallpaper in a circle, the system name in large type and the essentials beneath. Tabs for Overview, Processor, Memory (type, speed, usage and every memory slot with its module size, speed, maker, part number and serial number, plus empty slots), Graphics (every GPU with video memory and driver, and every display with resolution and refresh rate), Storage (every drive with type, health and capacity, and volumes with used and free space), Battery (health and cycles) and Network. Each part has its own illustration (processor, memory stick, graphics card, hard disk and SSD, a battery showing your real charge, a monitor, a Wi-Fi router and a Bluetooth adapter). Left and Right arrows move between tabs; "Copy Details" copies a summary; "System Report…" and "Software Update…" open Windows' own tools.

### Changed
- PearUI Settings has the same frosted-glass look: a translucent window with the pages as a segmented bar along the top, Windows-style minimize and close buttons, and softer, see-through cards. Up and Down arrows scroll the pages (and the wallpaper grid).
- Drop-down lists are modern: a rounded field with a chevron and a rounded floating list with soft selection.
- The hot corners picture in Settings shows your own wallpaper, and the Wallpaper page no longer sits inside an extra box.
- The welcome tour is a frosted-glass window like Settings and About This PC, instead of a full-screen overlay, and the Skip button is gone (the close button, Esc and Get Started still finish it).
- PearUI Terminal has the same top bar: no system title bar, the tabs as a segmented bar in the middle (or just the title with one tab), the shell and history buttons at the left, and Windows-style minimize, maximize and close buttons at the right.

### Fixed
- The Mac-style right-click menu now works on files in File Explorer's Details view (the columns of a row were treated as a text box, so the normal Windows menu appeared instead).
- Settings, About This PC, the welcome tour and the Terminal are readable in the light theme: their frosted glass uses a slightly stronger light tint, so dark text no longer gets lost against a dark wallpaper while the window stays see-through.
- The `info` command is easier to read on a light terminal: deeper greens for the labels, pear and bars, and darker greys.
- The window buttons and the Terminal's toolbar icons are white on the dark theme and dark on the light theme.

## [1.5.3] - 2026-11-28

### Added
- **Quick Look.** Select a file in File Explorer or on the desktop and press `Space` to preview it without opening it. Shows images, text and code, PDFs (every page, scrollable), video and audio, and a large thumbnail for other files. Folders open inside the preview, so you can browse into subfolders and files with the arrow keys or the mouse and go back with `Left` or `Backspace`. `Space` or `Esc` closes it. Turn it off in Settings → General.
- **Mac-style right-click menu** in File Explorer and on the desktop: Open, Open With, Quick Look, Move to Trash, Get Info, Rename, Compress, Duplicate, Copy, Copy as Path, New Folder, New Text Document, Paste, Open in Terminal and more. "Show More Options" (or `Shift` + right-click) opens the full Windows menu, and anywhere it does not recognise (the sidebar, column headers, the address bar) still gets the normal Windows menu. Turn it off in Settings → General.
- **Shake to find the pointer.** Wiggle the mouse and the pointer grows to a large, sharp copy that follows it, then shrinks back smoothly. Turn it off in Settings → General.
- **Auto-hide menu bar** (Settings → Menu Bar, off by default). The bar slides away and comes back when the pointer touches the top edge. While it is on, windows and All Apps use the full screen height.
- **File Explorer options** in Settings → Desktop: hide Gallery and OneDrive from the sidebar, hide file extensions, no recent files or frequent folders, and open File Explorer to This PC. Each one can be switched back off.
- **Terminal commands** (PearUI Terminal, every shell): `wg` with short winget commands (`wg l`, `wg i`, `wg r`, `wg s`, `wg su`, `wg u`, `wg ua` and more; type `wg` to see them all), and `update` to run Windows Update quietly in the background (`update all` also installs optional updates such as preview updates and drivers). The full list is in Settings → Shortcuts.
- `Win` + `E` opens File Explorer, or switches to the one that is already open, instead of opening another window. It is an ordinary shortcut you can change in Settings → Shortcuts.
- Settings → About: a Privacy Policy section and link.

### Changed
- "Open in Terminal" starts in the folder you chose, and adds a new tab when the Terminal is already open.
- Clicking outside a Dock right-click menu now closes it (the click also reaches whatever you clicked).
- The Downloads stack opens straight above its icon instead of appearing elsewhere and jumping into place.
- The menu bar clock reserves its width, so the items beside it no longer shift as the seconds change.
- Media popup: the controls are centered and previous and next sit closer to play/pause, and the buttons respond anywhere on them (shuffle was removed).
- The Terminal's history button closes the panel again.
- New app icons.

### Fixed
- The menu bar stays on top after `Win` + `D` (Show desktop) instead of disappearing behind the wallpaper.
- All Apps and the Welcome window fill the screen when the menu bar is auto-hidden.
- Quick Look no longer raises an error when it closes.

## [1.5.2] - 2026-11-27

### Added
- Virtual desktop shortcuts: `Win` + `1` … `0` switch desktops and `Win` + `Shift` + `1` … `0` move the window in front to that desktop, creating desktops as needed.
- Window number shortcuts: `Alt` + `1` … `0` jump to the numbered windows of the current desktop, in Dock order.

### Removed
- Translucent app windows, and the settings for them.

## [1.5.1] - 2026-11-27

### Added
- Wallpaper picker (Settings → Wallpaper) with an online catalog of default wallpapers from macOS, Windows and Linux, previews saved on your PC and the full image downloaded only when you pick it.

## [1.5.0] - 2026-11-27

### Added
- Menu bar popups: a now-playing card with cover art, a seek bar and controls; a volume popup with a per-app mixer; and Wi-Fi and Bluetooth menus.
- Background apps: pinned apps that run without a window show as running in the Dock.

### Changed
- Stage Manager handles windows better and animates more smoothly.
- The Dock reacts faster and more smoothly when icons grow under the pointer.

## [1.4.0] - 2026-11-26

### Added
- Clipboard history: a menu bar icon and `Win` + `Shift` + `V` open a searchable list of what you copied. Pin entries, delete them one at a time, and clear the rest. History is kept until you clear it and is saved encrypted for your Windows account. Turn it off in Settings.

## [1.3.0] - 2026-11-26

### Added
- Settings → About: "More apps by Guru Swarupa" (Launch, VRTrack, LinuxTV and LinuxTV Remote), read from the repository so it can grow without a release.
- Settings → Support: a UPI QR code (drawn on your PC) and copyable UPI ID, plus ways to fund the project (read live from the repository's `.github/FUNDING.yml`), other ways to help, and all contributors with their pictures.
- Updates over the air: PearUI checks its GitHub releases a few times a day and offers to update. One click downloads the installer, checks it against its published checksum, installs it quietly and restarts PearUI on the new version, keeping your settings. Also in Settings → About and the pear menu (Check for Updates…).
- Custom keyboard shortcuts (Settings → Shortcuts): bind any key combination, including the Windows key, to tiling and moving windows, opening apps, running commands, run-or-raise, PearUI features, volume, media and brightness.
- `info` command in PearUI Terminal: a system summary beside the app icon.
- Hover previews: live thumbnails and titles of an app's windows above its Dock icon.
- Window picker when clicking a Dock icon of an app with several windows.
- `Win` + `T` hides the Terminal when it is already in front. The Terminal's own keys (tabs, copy, paste, zoom, history…) can be changed in Settings → Shortcuts.
- PearUI Terminal shells: starts with Bash (Linux-style), finds zsh, fish, sh, dash, ksh, Nushell, PowerShell and WSL, has a shell picker, and remembers the shell you choose or type.
- PearUI Terminal (`Win` + `T`): a translucent, frosted-glass terminal with tabs, Command Prompt and PowerShell, and a command history that is kept between sessions (Up arrow and a searchable panel).
- `Win` + `S` opens PearUI search.
- Performance page with optional services and privacy and bloat tweaks that can each be reversed.
- The `Win` key and Hot Corners stay quiet while a full-screen app (a game or a movie) is in front.

### Changed
- PearUI Terminal is readable in the light theme, and `info` uses deeper colors and a deeper-green pear on a light terminal.
- Smoother, quicker animations: they run at your screen's full refresh rate (120, 144, 240 Hz) instead of 60, All Apps opens and closes faster without skipping its first frames, page swipes follow your fingers and settle with a spring that keeps the speed of your flick, and the Dock's zoom feels the same at any frame rate.
- The version now comes from the release tag alone: the app, the installer and the GitHub release always show the same number.
- A sharper app icon, drawn at every size Windows asks for.
- Project renamed to PearUI throughout.

## [1.0.0] - 2026-11-25

First release: menu bar, Dock, search, All Apps with folders, Control Center, Stage Manager, Hot Corners, Mac-style Terminal with Linux commands, welcome tour, and an installer.
