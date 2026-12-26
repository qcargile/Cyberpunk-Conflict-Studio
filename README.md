# Cyberpunk Conflict Studio

Conflict Studio shows what is happening inside one Cyberpunk 2077 mod profile. It reads MO2, Vortex, or the deployed game folder and traces archive order, loose files, REDmods, RedScript, CET hooks, TweakXL changes, and ArchiveXL manifests.

Read the preview before changing archive order. The application backs up each applied order and offers Undo.

## Getting started

Pick the installation you actually play. If you use a mod manager, choose its profile rather than the deployed game folder. You can check a different location under **Change profile** without losing the current results. **Keep current** cancels the switch.

- **Archive load order** opens first. Find an archive by filename or mod name. Enter and Shift+Enter move between matches. The number beside each archive is its position in the full order. The first archive wins when two supply the same resource.
- Select archives and drag them, use **Alt+Up/Down** or **Alt+Home/End**, or choose **Move to** and enter a destination. Check the preview and save location before applying. Reset discards a preview. Undo restores the previous saved order. If the save succeeds but the scan fails, retry the scan.
- **Investigate** lets you select two mods and compare their changes. Other contributors stay visible. Save a note to leave a question open, or choose an outcome and save a review. Changed evidence brings a reviewed finding back.
- **Compare scans** shows what appeared, changed or disappeared. Save a reference before updating mods. It records findings and can't restore game files.
- **Support** lets you preview a report even when the first scan fails. The detailed bundle includes the scanned mod list. Personal notes and review text are optional.

Select a count at the bottom of the window to inspect the matching results. **Scan coverage** opens the details in Support, including files that could not be checked.

### Two mods change the same file

An archive is a package of game files. A mod can install several archives. If two archives share a file, the game normally uses the copy higher in the list. The other mod can still supply its remaining files. If you already see the version you want, you can leave the order alone.

1. Find the mod in **Archive load order**, select an archive and choose **Compare mods**.
2. Choose another archive to see the files they share. **Above** and **Below** compare the two archives. **Show all suppliers** tells you if a third mod wins. Identical copies look the same to the game for that file.
3. Use **Preview move above** or **Preview move below** to try a change. This moves the whole selection. Selecting a competitor leaves the move selection alone.
4. Open **All changed winners** to see other files affected. Filter by file or supplier to investigate. Apply saves the full proposed order, including changes outside the filter.

After installing or updating mods, run another scan. **Compare scans** can show changed winners and added or missing mods relative to your previous scan or saved reference. **Unlisted archives** and **Expired reviews** refer to the current scan.

Use **Ctrl+K** to find a mod, file, resource, method or record anywhere in the scan. **Alt+Left** goes back, **Ctrl+1–4** switches workspaces in the order shown and **F5** scans the current profile again.

## What it does

- Shows which archive wins each packed file.
- Finds loose files installed by more than one active mod.
- Separates replaced methods, wrappers, CET callbacks, and TweakXL changes instead of calling every shared target a conflict.
- Opens the exact recorded operations behind supported code findings, with highlighted source and expandable context.
- Lists the contributors to a code finding, searches source text, and follows supported local TweakXL record references.
- Filters findings by a pair of mods while keeping other contributors visible.
- Shows the selected source-file path and can open the file, show it in its folder, or copy the path.
- Lets you show non-conflicting files only inside archives that also contain an overlap.
- Previews archive-order changes before writing anything.
- Backs up and verifies `modlist.txt`, then offers Undo.
- Exports a privacy-filtered support report when something goes wrong.
- Saves reviews, open notes and view preferences for each profile, and compares findings in Compare scans.

Conflict Studio does not decide that two mods are compatible or incompatible. A shared method or record is only a place to inspect. Compile results, the loaded game state, and an in-game reproduction still matter.

## How to read code results

- **Confirmed conflicts** identify one exact boundary where active changes cannot coexist.
- **Needs review** identifies competing changes and the specific outcome that remains unresolved. It is not a compatibility verdict.
- **Identical overlaps** contains loose files with identical bytes or equivalent parsed JSON.
- File ownership proves which deployed file is selected. It does not prove that the selected file is the version you intended.
- Competing scalar assignments can show a predicted TweakXL winner and the declarations it overrides. Competing RedScript replacements can show a predicted surviving body and the replacements it overrides.
- Predictions use standard Windows ASCII directory order, with TweakXL filename priority groups and registered plugin scripts after the main RedScript tree. The scan does not observe filesystem traversal or compiler registration order. Ambiguous paths, competing plugin registrations, and incomplete source analysis leave the winner unresolved.
- A predicted winner describes the scanned assignment or replacement only. Later runtime writes, additional imports, wrappers, and gameplay conditions can still affect the result in game.

Conflict Studio can read literal CET callbacks and deployed DLL ownership. It does not resolve dynamically constructed CET callbacks or inspect native DLL hooks and internal behavior.

A default followed by the same mod's settings update is not a conflict. Literal-value checks cover different numeric or boolean values requested by different providers, including two runtime writers. They also cover literal array clears that oppose another provider's additions. Separate source components adding and removing the same entries are opposing changes, even when their execution order is known.

Method warnings cover competing replacements and duplicate added members. Check **Needs review** for wrappers that can skip or repeat a call, or change the same return value. Ordinary forwarding stays quiet. Compare the conditions in both scripts before blaming either mod. The scanner can't tell which branch ran in game.

Automatic history keeps two compressed scans per installation and profile. Saved references stay separate. In **Compare scans**, select **Open history folder** to inspect older files. Keep any recovery files you still need.

Base-record links, ordinary settings updates, and other background relationships also remain in technical evidence rather than standalone cases. They do not establish a conflict or prove compatibility.

Support reports record which files were checked and which could not be read or analyzed. RED `.tweak` files are listed but not parsed. RedScript checks cover annotated declarations and supported TweakDB writes with literal targets, not every symbol in a script.

CET checks follow literal `require`, `dofile`, and `loadfile` paths from the selected `init.lua`. If loading cannot be resolved, the mod's other files stay in the scan as possible inputs. This does not prove that a function runs. Scans do not read framework logs or determine whether a native plugin can load.

See [GitHub releases](https://github.com/qcargile/Cyberpunk-Conflict-Studio/releases) for downloads and version history.

## Install

The release ZIP is `Cyberpunk-Conflict-Studio-2.0.0.zip`. The same package supports MO2, Vortex and manual installations.

### Vortex

1. Switch Vortex to advanced mode and open Extensions.
2. Drop the ZIP onto the extension installer.
3. Restart Vortex, activate your Cyberpunk profile, and deploy it.
4. Launch Conflict Studio from Cyberpunk 2077 > Tools.

If you open Conflict Studio directly, choose Vortex in the manager menu. It requests the active profile from the running Vortex extension and scans it automatically. Use Connect to retry after opening Vortex or enabling the extension. You do not need to find a `context.json` file.

When updating, install the Vortex extension with the full ZIP and restart Vortex. An older bridge can still supply scan results, but it cannot apply or undo orders from this desktop build.

Studio now distinguishes Vortex profile IDs even when they differ only by capitalization. Older versions discarded that distinction. Your older notes, decisions, view settings and scan history stay on disk. Studio starts fresh for each Vortex profile to avoid showing another profile’s records.

### Mod Organizer 2

1. Extract the ZIP outside the instance's `mods` folder.
2. Add `ConflictStudio.exe` from the extracted folder as an MO2 executable.
3. Set **Start in** to the folder containing `ModOrganizer.ini`.
4. Use `--manager mo2 --profile current` as the arguments.
5. Add `ConflictStudio.exe` to MO2's executable blacklist. MO2 may warn that the tool won't see virtual files. That's expected. Studio reads the physical mod folders and uses your profile to work out which mod supplies each file.

For an AppData instance, use the folder containing that instance's `ModOrganizer.ini`. You can also paste the full INI path into Studio and select **Scan**. After a successful scan, Studio saves your instance and profile in `%LOCALAPPDATA%\Cyberpunk Conflict Studio\workspace.json`. A named profile on the command line takes priority, then MO2's current profile, then your saved choice for that instance.

Expand **MO2 priority** to see your enabled mods and their archives. The profile's own `modlist.txt` decides which mod supplies a file when two mods install the same filename. **Preview MO2 priority** groups the winning archives by mod, highest priority first. It leaves your left pane untouched.

If MO2 enforces archive order, its Cyberpunk plugin prepares the list at launch. Studio shows the scanned order and the expected launch groups separately. Check the plugin's reversal setting there. To save a custom order, turn off enforcement in MO2 first.

With Chrome & Blood Archives mapping active, Studio reads the profile's `archive-order.txt` first, then the older `archive-order\modlist.txt`. Next come Overwrite, the highest-priority enabled mod supplying an order list, and the game folder. Studio saves a profile override when mapping is active. Otherwise it uses Overwrite, which can affect other profiles. Check **Order details** before applying.

If updating from the older package layout, update MO2's executable path to the copy now at the top level of the extracted folder.

Do not scan the same game through MO2 while Vortex files are still deployed. Purge Vortex first or use the Vortex profile.

### Manual

Run `ConflictStudio.exe` from the extracted folder, choose Manual, and select the Cyberpunk 2077 folder.

### How archive order works

Regular archives go in `archive\pc\mod` under the game folder. The game uses `modlist.txt` in that folder when available. The first archive supplying a shared file wins. Without an active list, Studio shows filename order, including differences in punctuation and case. Manual installations have no separate mod priority list. REDmods have their own order after regular archives.

Scanning never creates an order file. To save the current sequence, choose **Create custom order**, review the destination and confirm with **Create order**. You can also move archives first and apply the preview. New archives follow listed entries. When two unlisted archives compete, Studio marks uncertain winners until you place them.

Vortex users should deploy first. Studio uses the deployed archive list. Vortex can show new archives in different positions until it writes a new list. Studio sends changes through its extension. Resetting to default in Vortex can remove the list.

**Reset preview** discards unsaved moves. **Undo last save** restores the previous file or its absence. **Return to default** previews removal of the active override. **Use inherited order** previews the lower-priority list that would take over. Confirm removal only after checking the resulting winners. A list saved in alphabetical order is still an explicit list.

## Build

The public package is a self-contained Windows x64 executable:

```powershell
.\scripts\publish-win-x64.ps1 -Version 2.0.0
```

The script writes the release outside the repository and verifies the package manifest and ZIP contents. Release settings live in `release/2.0.0.json`.

## Credits

Conflict Studio was inspired by [rfuzzo's Archive Conflict Checker](https://www.nexusmods.com/cyberpunk2077/mods/11126). Please endorse the original tool. Conflict Studio is a separate implementation and does not copy its code or assets.

Cyberpunk 2077 belongs to CD Projekt Red. Thanks to psiberx and the Cyberpunk modding community for the frameworks and documentation that make tools like this possible.
