# Halo Reloaded

Halo Reloaded installs and runs Halo 3 on Windows x64, Linux x86-64 and macOS 14.4 or later. Windows and Linux also support Halo 3: ODST. Both games use the same selected player. Each keeps its own programs, saves, achievements, settings and updates.

Open **Menu → Help → About & verification** for launcher details, Halo 3 installation history,
credits and release links. On Windows, **Verify Halo 3 files** compares the installed program
with its local manifest without downloading or changing files. For an independent comparison,
use the public checksum list on the matching game release.

[Halo 3](https://github.com/madebyjordan/halo-3-reloaded) and [ODST](https://github.com/madebyjordan/odst-reloaded) are separate projects. This repository contains the launcher, installer and updater for all three platforms. You supply your own game media.

## Start

Choose the matching installer from the [latest release](https://github.com/madebyjordan/halo-reloaded-launcher/releases/latest) or [build it locally](#build-and-check) in `out/`. Each installer includes the .NET runtime and has a matching `.sha256` file. The [release history](https://github.com/madebyjordan/halo-reloaded-launcher/releases) lists changes by version.

- **Windows 10 or 11** — Open `HaloReloaded-Setup.exe`.
- **Mac** — Open `HaloReloaded.dmg`, drag **Halo Reloaded** into Applications and launch it from there. The universal app selects the native game for Apple silicon or Intel.
- **Linux** — On a glibc desktop with X11 or XWayland, run the following commands from the download directory. The launcher needs the normal desktop font and X11 libraries. The games have their own graphics requirements.

```sh
chmod +x HaloReloaded-Linux-x86_64.run
./HaloReloaded-Linux-x86_64.run
```

The same program is the installer and the launcher. The first managed install adds desktop and Start menu shortcuts and an uninstall entry on Windows, or an applications menu entry on Linux. Clear **Install Halo Reloaded for this user** in **Install Options** to keep running the downloaded copy. Use **Menu → Help → Install launcher for this user** when adding games you already have or installing only the launcher.

On Windows, Halo Reloaded replaces the standard **Halo 3** and **Halo 3 ODST** desktop shortcuts with one **Halo Reloaded** shortcut. It saves the originals for uninstall and leaves custom shortcuts and the games’ Start menu entries in place. To recreate a missing shortcut, open the installed launcher and choose **Menu → Help → Repair desktop shortcut**. If another item already uses the name **Halo Reloaded** on your desktop, rename it first.

## Controller

Connect a controller before or after opening Halo Reloaded. The launcher uses SDL2 on Windows, Linux and Mac. The prompts use Xbox button names. Press **View / Select** for fullscreen or **F11** on a keyboard.

| Control | Action |
| --- | --- |
| D-pad or left stick | Move the highlight. Left and right also adjust settings. |
| A | Play or set up the highlighted game, select a control or open the on-screen keyboard in a text field. |
| B | Go back, cancel an operation or open the menu from the library. |
| Menu / Start | Open or close the menu. |
| X | Open settings for the installed game in the library. |
| Y | Switch or create a profile. |
| LB / RB | Switch games, menu sections or profile pages. Scroll long dialogs. |

For a gamertag or pairing code, press **A** to type, **X** to delete, **Y** to change case and **Menu / Start** to finish. Review the text before confirming. Native file and folder pickers may still need a mouse or keyboard. Controller input pauses when the launcher loses focus or a game is running.

## Menu

![General settings with release branch, automatic updates and install location](docs/menu-general.png)

- **General** changes the selected game's update branch and the library folder for new installations. Automatic Updates controls background game checks and launcher downloads. You confirm game downloads and branch switches.
- **Profiles** switches the shared player, creates a profile, or opens backup and recovery tools. You can also select your name in the upper left.
- **Games** shows each supported game, version and branch. Manage installations, check for updates or open settings for the selected game.
- **Help → Troubleshooting** checks local installations and profile health. It shows each installed version, selected branch, disc availability and backup setting. Choose **Repair profile** to search for your account or select the game that needs repair. Help also includes sign-in help, issue reporting, launcher updates and offline mode. On Windows and Linux the installed launcher can also be removed here.

Use the up and down arrows to change sections, Tab and Enter to use controls, and Escape to go back. The launcher version opens the updater. **GitHub** opens this repository.

## Mac installation

Choose **Install Halo 3**, then select your own Halo 3 ISO or drag it onto the window. For an extracted copy, choose **Use existing files**. The optional Disc 2 tile imports Halo 3 multiplayer maps. ODST Campaign and Firefight remain unavailable on Mac.

Use **Channel** to choose Stable or Beta before installing. If the first Mac version is still in beta, Halo Reloaded offers the available build and waits for your choice. **Settings → Channel** changes future game offers. Launcher updates are separate and replace the complete signed app when you exit.

Already using **Halo 3.app**? Accept the offer to add it in place or use **Menu → Games → Manage games → Use existing Halo 3**. You can check for updates here. Accepting an update installs a managed copy that reuses the Mac data folder and any valid saved disc path. **Menu → Profiles → Repair profile** searches existing installs and backups. Importing a two-game backup on Mac only restores its Halo 3 data.

## Upgrade from a standalone launcher

Once the standalone release with the upgrade button is available, update Halo 3 or ODST as usual. Open its launcher and select **Upgrade to Halo Reloaded**. If you skip the launcher, open it with **Shift** on Windows or `--setup` on Linux. Confirm the upgrade to install Halo Reloaded for your account and open it. You can also run the standalone Linux AppImage or extracted AppRun with `--upgrade-reloaded`. Flatpak and externally managed installations stay with their package manager.

The upgrade reuses Halo Reloaded if a compatible copy is already installed. It adds the game that offered the upgrade and a single matching installation of the other game. It keeps existing library entries and your selected player. If there are several possible copies, use **Menu → Games → Manage games** to add the one you want. Windows refreshes the shared desktop shortcut even when reusing the launcher. The original games, player files, saves and settings stay where they are. Use **Menu → Games → Check for game updates** to update either title from Halo Reloaded.

If you installed the early unified launcher (1.0.x), close it and run the new installer once. Choose **Update installed launcher**. You can also accept the offer in a standalone launcher.

## Launcher updates

Starting with 1.1.0, the installed launcher checks when opened online. It downloads a newer version in the background, checks its length and SHA-256 and tests the bundle before offering **Update ready**. Close the launcher normally to apply the update, or select **Restart and update now**. The installer keeps the previous launcher executable and restores it if the replacement fails its startup check.

**Menu → Help → Launcher updates** shows the installed version and lets you check manually. Use **Menu → General → Automatic Updates** to turn background updates on or off. **Work offline** stops the download and clears any pending update. An interrupted transfer leaves the existing launcher available. A copy run directly from Downloads stays portable until you choose to install it.

## Install one or both games

Bring your own Xbox 360 media. The installer downloads the port programs from the [Halo 3 releases](https://github.com/madebyjordan/halo-3-reloaded/releases) and [ODST releases](https://github.com/madebyjordan/odst-reloaded/releases). It does not include or download retail game data. Allow space for each extracted disc, game programs and generated files.

1. Choose **Install Halo 3** or, on Windows and Linux, **Install ODST** in the library. Setup looks for readable discs, extracted folders and ISO files in the library, near the launcher and on mounted removable media. It also checks Downloads and Desktop, on Mac only when you request a search. A single matching game disc is selected for you. Choose the detected disc count to compare copies or add optional maps. **Search again** checks newly mounted media. Installation waits for your confirmation.
2. Choose the first disc card to pick an ISO, or drag your ISOs onto the window. The launcher works out which disc is which and warns you if the drive is too full. For files you already have, choose **Use existing files** and pick their folder, or a folder up to three levels above it. The launcher finds an extracted disc (`default.xex` and `maps`), a disc image or an installed game inside. The installer reuses that folder in place, so keep it accessible.
3. To install both titles in one pass, drop both discs on the window or use **Install Options → Also install …** and choose the other title's base disc. You can also change the library folder for new files there.
4. Choose the optional **Disc 2** card if you have the multiplayer expansion and want to install it for Halo 3.
5. Choose **Install**. The selected title runs first. Each title gets its own progress bar and is saved as soon as it finishes. **Cancel** stops the current job, keeping previously completed titles. When setup finishes, select a game and choose **Play**.

| Media | Used for | Required files in an extracted folder |
| --- | --- | --- |
| Halo 3 game disc | Halo 3 | `default.xex` and `maps/005_intro.map` |
| ODST Campaign Disc 1 | ODST Campaign and Firefight | `default.xex` and `maps/h100.map` |
| ODST Disc 2 (Mythic) | Optional Halo 3 multiplayer maps | Select the ISO or the complete extracted Disc 2 folder containing `default.xex` and `maps`. Requires Halo 3 installed or selected. |

If Halo 3 already has the maps, ODST shows **Disc 2 Installed**. Keep the original Disc 2 image or extracted folder available for repairs. To add or replace maps later, open **Halo 3 → Settings → Game files**. If ODST is your only game, Disc 1 is sufficient.

## Existing games

On startup the launcher offers recognized installations. To browse yourself, open **Menu → Games → Manage games → Use existing …**, choose **Use existing files** on the setup screen, or drop the game's folder on the window. The launcher looks for the original top-level `Halo3.exe` or `Halo3ODST.exe` on Windows, or the matching `AppRun` or `Halo3…AppImage` on Linux. Use a package that supports direct Play and Setup.

A game you add this way is marked **Your own copy** and opens in place until you accept an update. **Settings → Open its setup** opens the original setup window. Some ODST installations need **Set up** once before direct Play works. **Remove from launcher** leaves the original installation and its files alone.

Select an installed game and choose **Settings → Game files** to see and open the files it uses. It shows whether the game disc and Disc 2 maps were found and lets you change either. You can also drop a replacement on that screen. On Mac, use **Settings → Open data folder**. Game settings save as you change them. Games you added keep their original data location even after a launcher-managed update.

On the first upgrade from a standalone copy marked with `portable.txt`, new games and extracted discs go into a **Halo Reloaded** folder beside the original executable. An existing library keeps its selected location. The desktop launcher and its preferences stay per-user.

For individual Halo 3 Marketplace packs, close the game and choose **Halo 3 → Settings → Marketplace DLC → Open DLC folder**. Copy your original STFS packages directly into this folder and restart the game. The launcher uses the installation's active DLC path, including for copies you added. The ODST Disc 2 picker accepts disc media separately.

To import a Halo 3 Forge map, close the game and choose **Halo 3 → Settings → Forge folder**. This creates the shared `forge` folder if needed. Copy the plain `.blf` file directly into it, then start Halo 3 and select the variant in Forge or Custom Games. Its base map must be installed.

### Update a game you added

Select an installed game and click the refresh icon above **Play** to check just that game. It stays visible when the game is up to date. **Menu → Games → Check for game updates** checks all installed games. If an AppImage you added has no readable version, check the proposed version before accepting.

Choose **Stable** or **Beta** in **Menu → General** for the selected game, or in **Menu → Games** for either title. Stable checks only regular releases. Beta checks only beta builds. Changing a branch saves it immediately and checks the installed game when online. You can also use **Settings → Channel** for one game or **Install Options → Channel** before installing. A game you added starts with the standalone launcher's saved channel, or infers Beta from a beta version.

Changing branches leaves your installed games in place until you confirm a version. The launcher warns you if a switch would install an older build. Repair always uses the version already installed. **Menu → Help → Launcher updates** controls the launcher itself separately.

The first update downloads a verified program into the Halo Reloaded library and switches Play to that copy. It reuses the original data, profiles, settings, DLC and disc folder. Keep those folders available, especially for portable installations. The original executable stays in place. If you cancel or verification fails, Play still uses the original. **Settings → Switch back** can return to that installation while it is the previous version. Future updates retain the last program version.

## One player across both games

![Profile picker and Create Profile card](docs/profiles.png)

Your online profile is your Halo Reloaded account. Choose **Menu → Profiles → Create Profile**, enter your gamertag and select **Sign in or create profile**. You can do this before installing either game. If you already play on another device, choose **Recover profile**. On your first launch you can also continue as **Player 1**.

Select your name at the top left or choose **Menu → Profiles → Switch profile**. Each card selects a different player. The same player stays selected across Halo 3 and ODST. Each game keeps its own saves and achievements. **Edit Profile** opens the current player’s details and recovery tools.

Halo Reloaded reads the previous per-game selections. A named profile takes precedence over the old default. If both games had different names, the last selected game's name wins and both remain in the picker. On a fresh library, a saved native preference or a single known player can supply the initial name. With several names and no preference, choose one in the picker.

Halo Reloaded checks for a saved sign-in from either game before registering a name. It verifies the sign-in with Halo 3 Online before sharing it with the other game. Each approved device keeps its own sign-in. Sign-ins stay out of backups, exports and support details.

If the two games show different online names, update both games and Halo Reloaded. Select your named player in **Menu → Profiles → Switch profile**. Open the game that already signs in correctly, confirm the online gamertag in the Guide, then close it and open the other game. The games can share a successful sign-in for that same name on the same server. Existing conflicting accounts are left alone. Use **Help → Trouble signing in?** if a different online name persists. Keep account files private.

Managed ODST uses `%LOCALAPPDATA%\halo-profiles` on Windows or `$XDG_DATA_HOME/halo-profiles` on Linux. An explicit absolute `ODST_PROFILES` location takes precedence. If an earlier managed installation has progress for the selected player under `data/odst/profiles`, it stays in use for that player. Linking a portable copy preserves its own save location.

## Use your account on another device

![Profiles page with two linked devices](docs/menu-profiles.png)

Link a device once. After that your Halo 3 name, rank, stats, friends and campaign progress are the same on both, and you can play on either.

1. On the device you already play on, select the profile you want, open **Menu → Profiles** and choose **QR / code**. The code works once, for five minutes.
2. On Android, open **Link profile → Scan QR code** and point the camera at the QR code. Choose **Connect**. You can also use **Enter code** on Android or in **Menu → Profiles** on another computer. Each profile needs its own approval.
3. Check that both show the same number and choose **Approve** on the first device.

Your progress is kept on our server. The launcher picks up whatever is newer when you open it and before you play, and sends what changed when you quit the game. Finished missions and skulls are always combined. For appearance and controls, the later play wins. A backup is made before anything is replaced, and the one from before linking is kept. Mid-mission checkpoints, Forge maps and ODST progress stay on each device.

The first time you link a device, the progress of the account wins. If the new device already has a profile with that name, it is backed up and its finished missions and skulls are added. Other profiles are left alone.

**Your devices** lists linked devices. A device can remove any that were linked after it. **If you lose every device that has the account, it cannot be recovered.**

Playing never waits more than five seconds for the server. Without a connection the game starts with the progress on that device, and the next sync catches up. If you use one device, nothing changes and no progress is stored on the server.

### Account gamerscore

When you link devices, the launcher combines the achievements and points it knows about for each game. You can see your gamerscore before you install or launch a game, including points from ODST on a Mac. Each achievement counts once per game. Select **Edit** for a breakdown.

If your devices are already linked, open the updated launcher with your profile selected on the device that has your progress, then open it on the other device. You can keep your existing link. The dashboard includes linked achievements and shows completion when it has the game’s achievement list. The launcher leaves in-game achievement files alone. Halo 3 restores its own unlocks when you sign in to the game.

Older `.haloprofile` files still import. Files with gamerscore data need a current launcher.

## Recover a profile

Close both games and their setup windows, then follow two steps.

1. Choose **Menu → Profiles → Repair profile**, or click **Repair profile** on the startup warning or your gamertag screen. The launcher searches automatically, even when the current player is Player 1.
2. Select your gamertag. Each player appears once with the games found and the latest activity date, when available. This is the only selection you need to make.

The launcher backs up the current files, reconnects the selected account to both installed games and returns to the library. It keeps readable local progress, checks the most recent usable copies for missing or damaged records and preserves the source folders. If ODST has never seen your Halo 3 player, repair creates the matching local identity. You can choose **Undo** under your name before you play.

The search checks current and previous game locations, shared profiles, standard standalone locations, the Windows install history, common portable-install folders and local backups. It also looks for `.haloprofile` exports in the usual Desktop, Documents and Downloads folders. It skips directory links and uses a limited search depth. No game launches during the search, and closing the picker leaves the files untouched.

### If your account is missing

- Connect the old drive and select **Can’t find your profile? → Search again**. Use **Search another folder** for a nonstandard location. You can point it at an installation, data folder or profiles folder without choosing the game first.
- If the name itself is missing, use **Enter a gamertag** and enter the original spelling, then search again. Halo 3 derives the local ID from that spelling. ODST can preserve a copied profile’s own ID.
- To choose a specific date or replace readable progress, open **Menu → Profiles → Restore previous backup** and restore one game or both. **Include control settings** is off by default because it changes the selected game's controls for all local players.
- If no safe copy can restore known progress, the launcher stops and offers **More recovery options**. The optional **Use remaining files** action can acknowledge missing progress or move unreadable settings and achievement records aside. It keeps the original bytes beside the affected file with a `.held-` suffix and a unique identifier. The game may start with defaults for those records. This cannot reconstruct lost progress.

**Undo last recovery** reverses the most recent repair, restore or import and restores the previous player selection. Use it before starting a new game session. The launcher refuses to overwrite files changed after recovery. An interrupted operation is rolled back at startup. If the files changed outside the launcher, you can retry or explicitly keep the current files and preserve the unresolved recovery record.

If the library itself is missing or unreadable, **Recover library** offers the last working copy. **Rebuild library** is available if the copy also failed. Reconnect existing games from **Manage games** and review the available backups. The damaged library is preserved in the recovery folder.

For online access, select **Help → Trouble signing in? → Recover profile**. Restoring local saves alone does not sign you in on a new device.

### Backups and portable files

**Automatic backups** starts on. The launcher backs up player data before a managed game update or repair and after a successful session when progress or controls changed. It keeps the five most recent automatic copies per player. **Back up now** creates a manual copy that stays until you confirm **Delete backup**. Repairs, imports, restores and undo create safety copies even with automatic backups off. Those safety copies count toward the five automatic copies. Copies made before a sync hold Halo 3 only, and the launcher keeps five of those separately.

Use **Export profile** to save a portable `.haloprofile` file on a different drive. On Windows, Linux or Mac, select **Import profile**, check the gamertag and date, then choose which games to restore. The file contains local player IDs, available game saves, achievements, profile settings and recognized input preferences. It includes maps you saved in Forge, and excludes online account files, sign-in sessions, game programs and shared DLC. Update the launcher on the other device before importing a file with Forge maps. Exports are unencrypted. Keep them private. The launcher checks the archive contents and file hashes before restoring any progress.

Local backups are stored under `recovery/backups` in the per-user state folder below. The library mirror is `recovery/library.last-good.json`. Keep an exported copy on another drive to protect against disk loss. An archive can contain up to 2,048 files, 128 MiB per file and 512 MiB in total. A backup that exceeds these limits stops with an error.

## Play and maintain the library

- Switch games using the rows or arrow keys. **Enter** selects the primary action. **Esc** closes a panel, leaves setup or cancels work.
- The score beside the gamertag adds the selected player's readable achievement points from installed games. Achievement counts and completion refer to the selected game. Playtime counts successful sessions started here. A dash means a value is unavailable.
- Each game's **Settings** reads its release manifest. Changes apply to that game's configuration. The orange update button shows the offered version and progress.
- **Menu → Help → Work offline** disables launcher release checks and downloads. Installed games and rebuilding local setup data remain available. This preference does not change a game's network settings.
- A managed update retains one previous program version. Switch back from **Settings**. If the game reports that prepared data needs refreshing, choose **Set up**. **Repair game files** downloads a verified copy of the installed version when online and rebuilds data from local media.
- **Remove game** removes managed programs. On Windows and Linux, **Menu → Help → Uninstall Halo Reloaded** also removes the registered launcher and its shortcuts. Windows restores the original game shortcuts. If a desktop name is taken, the saved copy stays in `%LOCALAPPDATA%\Programs\Halo Reloaded\launcher\Original desktop shortcuts`. On Mac, quit the launcher and move **Halo Reloaded.app** to the Trash. Your disc content, generated data, profiles, settings and saves stay in place.

## Files and integration

| Purpose | Windows | Linux | macOS |
| --- | --- | --- | --- |
| Per-user state | `%LOCALAPPDATA%\Halo Reloaded` | `$XDG_DATA_HOME/halo-reloaded` | `~/Library/Application Support/Halo Reloaded` |
| Default library | `%LOCALAPPDATA%\Programs\Halo Reloaded` | `$XDG_DATA_HOME/halo-reloaded` | Same as per-user state |
| Applications menu | Current user's Programs folder | `$XDG_DATA_HOME/applications/halo-reloaded.desktop` | `/Applications/Halo Reloaded.app` or `~/Applications/Halo Reloaded.app` |

On Mac the native game and the unified launcher share `~/Library/Application Support/Halo 3 macOS` for profiles, saves, prepared assets and `halo3.ini`. Removing or updating the app keeps this data in place. Keep the installed launcher in a writable Applications folder for updates.

Linux defaults to `~/.local/share` for `XDG_DATA_HOME`. The launcher lives in `launcher/` under the default library. Changing the library location affects future program and disc files. It does not move existing data. Library records live in `library.json` and managed data lives in `data/halo3` and `data/odst` under per-user state.

Managed installs download the matching Windows ZIP, Linux AppDir tarball or Mac disk image. The launcher checks its published SHA-256, length, version, title and required tools. On Mac it mounts the image read-only and verifies the game app before and after copying it. Each new program and extracted ISO has a unique directory. Preparation runs with one shader worker in a staging folder. A journal protects the switch to the new generated files. Profiles and user INIs stay outside staging. Only downloaded program files listed in the install receipt are retired.

The launcher uses `xiso extract --progress` for images and `--prepare` for setup. Windows and Linux use `--play`. The Mac app starts its native bootstrap with the selected disc, data directory and player in the environment. A setup-required exit (78) offers a repair path.

The Paper launcher boards supply the backgrounds, logos, emblems and placeholder avatar in `Art/`. The icon uses the project's existing launcher artwork. Text and buttons are live Avalonia controls. Conduit Std is used where installed, with system font fallbacks. The [interactive design preview](design/README.md) uses simulated data.

## Build and check

From this repository’s root use a .NET 8 SDK and Python 3.10 or newer. Without `--platform` the script builds the universal launcher on Mac and builds Windows and Linux sequentially elsewhere. `--dotnet` accepts an SDK host path. `--offline` uses a populated local NuGet cache. Use `--versioned` for a separate release under `out/<version>/`.

```sh
python publish.py --platform win-x64
python publish.py --platform linux-x64
# On macOS with Xcode command line tools and librsvg
python3 publish.py --platform macos --versioned
```

The script checks the executable architecture and bundled dependencies on Windows and Linux. On a matching host it also runs `--check-package` to confirm the app can start and read embedded resources without opening the UI, contacting GitHub or accessing a player library.

```sh
dotnet build Tests/HaloReloaded.Tests.csproj -c Release -m:1 -p:BuildInParallel=false -p:UseSharedCompilation=false
dotnet Tests/bin/Release/net8.0/HaloReloaded.Tests.dll
dotnet Tests/bin/Release/net8.0/HaloReloaded.Tests.dll --check-shortcuts
dotnet Tests/bin/Release/net8.0/HaloReloaded.Tests.dll --check-menu-ui
dotnet Tests/bin/Release/net8.0/HaloReloaded.Tests.dll --check-ux
dotnet Tests/bin/Release/net8.0/HaloReloaded.Tests.dll --check-controller
dotnet Tests/bin/Release/net8.0/HaloReloaded.Tests.dll --check-upgrade-ui
dotnet Tests/bin/Release/net8.0/HaloReloaded.Tests.dll --check-linked-updates
dotnet Tests/bin/Release/net8.0/HaloReloaded.Tests.dll --check-game-offers
dotnet Tests/bin/Release/net8.0/HaloReloaded.Tests.dll --check-profile-ui
dotnet Tests/bin/Release/net8.0/HaloReloaded.Tests.dll --check-sync
dotnet Tests/bin/Release/net8.0/HaloReloaded.Tests.dll --check-dashboard
dotnet Tests/bin/Release/net8.0/HaloReloaded.Tests.dll --check-server path/to/server/server.js
dotnet Tests/bin/Release/net8.0/HaloReloaded.Tests.dll --check-recovery
dotnet Tests/bin/Release/net8.0/HaloReloaded.Tests.dll --screens out/screens
dotnet Tests/bin/Release/net8.0/HaloReloaded.Tests.dll --check-releases
```

The default suite uses temporary fixtures and a test child process. Clear any custom `HALO3_DATA` or `ODST_DATA` environment variables before testing portable discovery. The headless suite drives the real controls with software rendering, including cancellation and player switching. `--check-ux` covers setup, cancelling, settings, game files, crashes and keyboard use. Give it a folder to save each screen, and a font name to see the layout without Conduit, for example `--check-ux out/ux Arial`. The profile suite checks recovery, backup rotation, interrupted writes, conflicting copies, portable imports and consent before replacing files. `--check-server` links and syncs two temporary libraries through a local copy of the Halo 3 Online server, and needs Node.js. `--check-linked-updates` runs the isolated linked-game tests. `--check-game-offers` compares the current library with the live feeds without downloading any game or changing the library. The optional release check downloads and validates both platforms' packages sequentially and never executes a downloaded tool.

`--check-controller` checks the bundled SDL2 driver with a virtual controller and exercises navigation in a temporary library with a simulated game process. Pass an output directory after the flag to save software-rendered screenshots.

The optional standalone handoff tests use local checkouts of the two games with the Halo Reloaded upgrade action. They use `halo-3-reloaded` (or `halo-3`) and `odst-reloaded` next to this repository by default. To specify other locations, use these commands with the actual paths.

```sh
# Linux or Windows with Git Bash
python Tests/test_standalone_linux.py --halo3 ../halo-3-reloaded --odst ../odst-reloaded
```

```powershell
# Windows PowerShell
.\Tests\Test-StandaloneWindows.ps1 -Halo3Root ..\halo-3-reloaded -OdstRoot ..\odst-reloaded
```

The handoff tests use local responses and record process arguments. They leave the installed launcher and game libraries untouched. Use `node design/check.cjs` to exercise the offline preview without either game repository.

For Mac checks, use `--check-mac` and `--check-mac-ui` with the test executable. On a Mac, `--check-mac-images /path/to/output launcher` also exercises a copied launcher update and rollback. Replace `launcher` with the full game tag to verify both game images from the same folder. See [Mac releases](macos/README.md) for signing, notarization and CI.

## Publishing a launcher update

Use the [Halo Reloaded launcher workflow](.github/workflows/launcher-release.yml) for every launcher release. It checks out one revision and builds Windows x64, Linux x86-64 and a universal Mac app. Each host runs the launcher tests and the packaged startup check. The Mac job also verifies a copied app update and rollback. Neither the build nor the tests launch a game.

1. Increment `Version` in `HaloReloaded.csproj` and write the player-facing changes in `releases/<version>.md`. The workflow adds download links. Installed launchers skip the same or older versions.
2. Push the change to `beta` or `main` for an automatic test build, or run **Actions → Halo Reloaded launcher** with **Publish** off. The combined `verified-launcher` artifact contains three installers, three checksums and three update pointers. A dry run uses ad hoc Mac signing and makes no changes to the public feed.
3. Run the workflow on the tested commit with **Publish** enabled. For [Mac signing and notarization in CI](macos/README.md), leave the DMG hash blank. If you signed and notarised on a Mac, upload the verified DMG, checksum and update file to a draft named `launcher-stage-<version>` targeting that exact commit. Supply the signed DMG’s SHA-256 when dispatching the workflow. The workflow checks the draft, commit, digest and final package set.
4. The workflow creates a draft for `v<version>` at the build commit and verifies all nine files. It then updates the fixed `halo-reloaded` prerelease for installed launchers, switching the three `.update` files last. Once the feed matches, it publishes the versioned release as **Latest**. Check the public installers and the update links.
5. A retry with the same commit and identical files can finish an incomplete draft. A conflicting tag or file stops publication. Keep published versions intact and use a new version for any replacement build.

From 1.4.0, the launcher checks the `halo-reloaded` tag in [this repository](https://github.com/madebyjordan/halo-reloaded-launcher/releases). Keep the prerelease editable. The fixed names are `HaloReloaded-Setup.exe`, `HaloReloaded-Linux-x86_64.run` and `HaloReloaded.dmg`, each with a `.sha256` and an ASCII `.update` containing the version, byte count and lowercase SHA-256 on one line.

Installed 1.1.x–1.3.x launchers still check the same tag in [the Halo 3 project](https://github.com/madebyjordan/halo-3-reloaded/releases). After the first signed release here, mirror the verified set once at that older address so those installations can upgrade. Until that happens, an existing user can install the new launcher manually. Keep the old files available for people returning after a long break. Game release repositories and Stable/Beta selections remain independent.

Run `python -B Tests/test_release_set.py` and `python -B macos/test_release.py` for offline publication and packaging tests or `python -B release_set.py /path/to/packages` to verify a complete local set. These commands leave public releases unchanged.

Use `--check-library` on the test executable to check profile resolution and launch arguments against an existing library. It verifies the library stays unchanged and reports results without printing names, IDs or paths.

Before shipping, test the installed application on each supported operating system with owned media on a stable machine. Cover setup, in-game launch and return, linked saves, offline repair, updates, rollback and uninstall. Fixture tests cannot validate real shader preparation or gameplay.

## Credits

[Halo 3 Reloaded by Jordan (@madebyjordan)](https://github.com/madebyjordan/halo-3-reloaded). See [LICENSE](LICENSE) for the original notices. In the app, open **Menu → Help → Launcher updates → Credits and license**.
