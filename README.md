# Nexus Manager for PC

Manage a Nexus USB game drive on Windows, macOS or Linux. Browse installed games, preview compression savings, prepare your own game packages, install HATS packs and format USB drives.

[Download the Windows installer](https://github.com/TR4UNEXUS/Nexus-Manager-PC/releases/latest/download/Nexus-Manager-PC-win-x64-Setup.exe)

## Changes in 0.1.53

- In Direct Play, open Browse SMB / NFS and choose Scan on PC. Pick the same server folder on your computer to scan NSP and XCI files.
- Choose one game or Link all. Manager groups the base game, newest matching update and DLC, then refreshes the library once.
- The PC handles large checks for rebuilt games and shows progress and speed. The games stay on the server.
- Update Switch Manager to 0.2.94 and keep both apps open while linking. You can still scan from the Switch if the folder isn’t available on your PC.

## Changes in 0.1.52

- The HATS Installer now recognises NX5.1 ZIP files and shows the full names of the Xenosphere and CardsNX editions.
- Before updating your card, Manager checks that the files required by your edition are present.
- For rebuilt network games, update the Switch to Nexus HATS NX5.1 and Nexus Manager 0.2.93. Open Manager on the Switch to verify and relink the game.

## Changes in 0.1.51

- You can now delete Direct Play games from the USB library on your PC. This removes the selected game’s package files from the USB drive, including compressed originals. Keep a backup of any files you want to use again.
- Manager checks which files other games still need and keeps those files. A changed game header is less likely to block removal of unrelated games.
- Removing a linked game also clears its pending import. Open Nexus Manager on Switch with the drive connected to update HOME.
- If the drive disconnects during removal, use Recover library before trying again.
- Direct Play now supports up to 1,024 packages per game, including the base game, updates and DLC. Use Switch Manager 0.2.92 for larger collections.

## Changes in 0.1.49

- All five NX5 editions now update their bundled services, including RoomCircuit and the network reader. CardsNX updates with its matching pack.
- The installer checks for missing boot files before it changes the card. It backs up recognised old pack files that are no longer needed.
- USB game links, excluded games and ports, emuMMC and saved fan settings stay in place.
- A linked Direct Play game appears once in the library. Separate installations stay visible.
- Clearer messages explain ticket conflicts and why shared files need protection during deletion.

## Linux and macOS

The Linux and Mac editions share the same Nexus desktop interface. Choose the macOS **Apple Silicon** installer for an M-series Mac, or **Intel** for an Intel Mac. Linux installers are available as Debian packages for **amd64** and **arm64**. Each installer includes the .NET runtime and the offline compression engine.

Download the installer for your computer and open it.

- [Mac with Apple silicon](https://github.com/TR4UNEXUS/Nexus-Manager-PC/releases/latest/download/Nexus-Manager-macOS-Apple-Silicon.pkg)
- [Mac with Intel](https://github.com/TR4UNEXUS/Nexus-Manager-PC/releases/latest/download/Nexus-Manager-macOS-Intel.pkg)
- [Linux x86-64](https://github.com/TR4UNEXUS/Nexus-Manager-PC/releases/latest/download/Nexus-Manager-linux-amd64.deb)
- [Linux ARM64](https://github.com/TR4UNEXUS/Nexus-Manager-PC/releases/latest/download/Nexus-Manager-linux-arm64.deb)

On Ubuntu you can also run `sudo apt install ./Nexus-Manager-linux-amd64.deb` from the download folder. The Mac packages use ad-hoc app signing. They require approval in System Settings if Gatekeeper asks.

Select your mounted game drive and your local prod.keys. The app encrypts a local copy using macOS Keychain or your Linux desktop keyring. If your keyring is unavailable, you can choose to remember just the original file’s location. Choose **Connected Switch** for Wi-Fi pairing, FTP or a USB cable. **Drive tools** includes the formatter and library recovery. The formatter verifies the identity of external media and requests system permission before writing. Drives that do not expose a stable hardware identity can still be used for game transfers.

![Nexus Manager for PC showing installed USB games, their sizes, and estimated compression savings](docs/screenshots/usb-library.png)

Open the installer, then start **Nexus Manager for PC** from the Windows Start menu. From version 0.1.9, Manager checks GitHub when it opens. When a newer release is available, choose **Yes** to download, install and reopen Manager. For a manual check, choose **File → Check for updates**. If you use an older version, run the Windows installer once to get the updater.

The original PC install and sync workflow requires **Nexus HATS NX1** and **Switch Nexus Manager 0.2.33** or later. Use Switch Manager **0.2.40 or later** for compressed game replacements. For the game-folder workflow below, use **Nexus HATS NX2**, **Nexus Manager for PC 0.1.19** and **Switch Manager 0.2.54** or later.

## Changes in 0.1.48

- Fixed a crash when connecting to a paired Switch with older punctuation in game or homebrew names.
- Kept accented letters, Japanese text and emoji visible when a name mixes different kinds of text.
- A missing Direct Play file list or unreadable artwork no longer prevents the rest of the library from opening.

## Changes in 0.1.47

- Direct Play can now compress a game on your computer before copying it to USB or sending it to a paired Switch over Wi-Fi. Turn on **Compress for Direct Play (beta)** to try it.
- Choose a base game with its matching update and DLC to make one verified, playable NSP. Keep your originals for future updates.
- For SMB or NFS, use **Save compressed folder… (beta)** to save to a share mounted on your PC. Then select the new game folder in the **SMB / NFS Explorer** and link it to HOME.
- Updated the bundled hacBrewPackLZ compressor to 1.5.7.

## Changes in 0.1.46

- In the paired SMB and NFS explorer, select an NSZ or XCZ to create a playable NSP or XCI in the same NAS folder. The original stays in place. This needs Switch Manager 0.2.88 and write access to the share.
- File listings now label NSP, XCI, NSZ and XCZ packages. After conversion, scan the folder to link the game and its matching updates and DLC to HOME.

## Changes in 0.1.45

Browse SMB and NFS shares from a paired Switch. Select a game folder to link its base game, updates and DLC to HOME. With Nexus HATS NX4, you can keep the link on microSD and play from your server without a USB drive.

## Changes in 0.1.42

You can delete a healthy USB game even if another game has a damaged file, when Manager can tell which game owns it. Shared files stay on the drive. If Manager cannot check ownership, it tells you which file needs attention.

On Windows, select the game in the upper USB library list and choose **Delete game**. The confirmation includes its updates and DLC.

PC installs accept modified packages with an invalid NCA header signature when their game data matches the package manifest. If the certificate is missing, the Switch may need permission it already holds to launch the game.

## Changes in 0.1.41

Send USB game mods with more than 1,536 files from **Mods → Send mod folder**. The game assets stay on the USB drive.

Large mods need the large-USB-mod builds of Switch Manager and Nexus USB firmware. Desktop Manager checks the connected Switch and the size of the file list before uploading. If an update is needed, it tells you before the transfer starts.

## Changes in 0.1.40

Drop NSP, NSZ, XCI or XCZ files, or a whole folder, onto Direct Play to send games to a paired Switch. Manager finds games in subfolders, skips duplicate files and adds successfully linked games to HOME.

With Switch Manager 0.2.73, the Switch shows the current game or file, transfer speed, progress and its place in the queue. You can also back up and restore game saves over Wi-Fi, view the files inside a save and see how much space each one uses. Manager remembers game icons so your library loads faster the next time.

## Changes in 0.1.36

Windows shows when it is checking a Direct Play file on the PC and when it is sending it to the Switch over Wi-Fi. Pair with Switch Manager 0.2.70 to use the updated transfer. For trimmed XCI files that previously finished uploading but failed to appear on HOME, use Nexus HATS NX3. You can link the copy already on USB.

## Changes in 0.1.35

Fixed an error that stopped some trimmed XCI games from installing or opening in Direct Play. Manager now reads these files as they are and still checks that all the game data fits inside the image.

## Changes in 0.1.34

On a paired Switch, the Mods tab shows the names and purposes of recognized system tools. You can browse SD and USB, manage mods and review cleanup candidates. This version also fixes installs and Direct Play conversion for some XCZ files. Use Switch Manager 0.2.68 for the new identification features.

## Manage a paired Switch over Wi-Fi

Use Nexus Manager 0.2.73 on the Switch and 0.1.40 on your computer. Open **Library & storage → Connect a PC** on the Switch to pair once. Next time, open Manager on both devices on the same network.

In **Switch connected → Direct Play**, choose **Upload games to USB**. The PC converts NSZ to NSP and XCZ to XCI. NSP and XCI can be sent as supplied. The Switch adds the completed games to HOME. Keep the USB drive connected while playing.

Use the separate **Switch games**, **NROs**, **Ticket Manager** and **USB browser** tabs to browse the connected library. Under **NROs**, check the displayed path before confirming removal of an app file or its folder.

## Keep each game in its own USB folder

1. Open **Install games** on the PC, select the USB game drive and choose **Direct Play USB**.
2. Drop your game files or folders into the queue and choose **Copy to USB**. Manager groups the base game, updates and DLC under `Games\<game name>\` on the USB drive. For each NSZ, it writes a regular NSP directly to USB and checks the finished file. If the NSZ is on your PC, it stays there. Only the NSP needs to travel with you.
3. Connect the drive and open **Nexus Manager** from the Switch HOME menu. Manager reads the PC import record and adds the game to HOME, including compatible updates and DLC. Keep its USB folder in place. Use **Install Games → Import from PC** to retry. For games copied by an older PC version, select the existing USB packages and choose **Copy to USB** once to create their import record.

**How much space does it take?** An NSZ is a compressed package. The NSP takes its full unpacked size on USB. You can link that NSP without building a game index or installing a second copy of the game. An individual NSP larger than 4 GiB minus one byte needs an exFAT USB drive.

**Already have the NSZ on USB?** You can choose **Link game folder** on the Switch to convert it there. Leave enough free space for the complete NSP alongside the original NSZ. Keep the drive connected until conversion and linking finish. If you previously linked a game from its NSZ with an older Manager, keep its NSZ and index. An existing HOME entry can still point to those files.

## Install from PC

1. Connect the exFAT or FAT32 USB game drive to the PC. Open NexusManagerPC.exe and choose your own local prod.keys once. The app saves an encrypted copy of the selected prod.keys for the current Windows account. You may remove the original drive afterward. Choose prod.keys again to replace it. The USB library opens automatically when the drive is detected. If several game drives are connected, select the one you want.
2. Open **Install games**, drop files or folders onto the window, or choose **Add folder**. Manager scans subfolders for NSP, NSX, NSZ, XCI and XCZ packages and skips duplicates. Review the queue and choose **Review and install**. Each new content file is checked against the package and read back before publication. Existing matching files are reused. FAT32 requires every individual content file to fit its 4 GiB limit.
3. Safely eject the drive in Windows. Connect it to your Switch and open Switch Manager from HOME, or start its NRO in full-memory mode.
4. Switch Manager 0.2.40 detects prepared games on startup. For manual import, choose **Installed games → Import from PC → Add games to HOME**. After the import finishes, fully restart the Switch before launching a newly added game. The Switch registers the existing USB files and imports eligible original tickets through its ticket service. Games requiring permissions need either a ticket already accepted on that system or a valid original ticket/certificate pair for it. Personalised permissions remain subject to the console's own checks.

In **HATS Installer**, select a GitHub release pack or choose **Open local ZIP…** to add a pack from your PC. Full editions have **(Full)** in their name. The app remembers the last local ZIP on this PC. If it shows **View only**, the message below the controls explains why.

Select your Switch SD card and a PC backup folder, then choose **Install selected pack**. GitHub downloads come from TR4UNEXUS/Nexus-USB-HATS. Both install options back up replaced files and protect your USB game mappings, games and mods. The separate FAT32 action erases a card after confirmation.

In **USB Formatter**, choose a USB drive. **Keep files** lets you inspect its partitions, convert a supported exFAT layout or recover an interrupted conversion. **Erase & format** creates a fresh exFAT drive and asks for confirmation. Windows may ask for administrator permission for the disk operation. Progress and results appear in the tab.

Manager checks and installs each queued package independently. If one fails, it continues with the next. For compression, the base game, selected update and DLC are processed together. At the end, Manager shows which packages failed, the step and the reason. It saves the report under `%LOCALAPPDATA%\NexusManagerPC\Logs`. Successful packages leave the queue so you can retry the remaining files. Cancelling, disconnecting the destination drive or a USB recovery problem stops the queue.

New files are staged per package. Earlier completed packages and files already on the drive are kept. Reconnecting the same drive after an interruption lets Manager clean up staging or finish an already verified commit.

An XCI may have its private cartridge certificate removed. Only game files in its secure partition are imported. An NSP or NSZ can also omit the ticket certificate. Files are still prepared. If those game files require a ticket, the Switch needs its existing permission or an original ticket and certificate from your backup. Content whose bytes disagree with its manifest is rejected.

## Manage USB games

The **USB library** opens in a resizable Windows window. Each row shows a small game icon, installed version, update count, DLC count, size and file status. Select a game to see its individual base game, updates and DLC, with the title ID, version and size of each. Drag the divider to adjust the details area. The library checks required file presence and sizes. It excludes optional update-delivery fragments, as Switch Manager does. Open a component reporting a file issue to see the affected filenames.

Select one or more games and choose **Delete selected**. After confirming, reconnect the drive to the Switch and open **Nexus Manager 0.2.38 or later** from HOME. Manager picks up the deletion, updates the HOME icon and removes tickets for deleted content once it verifies that no installed copy needs them. Other installed copies and saves are kept. To retry, open **Installed games → Import from PC**. An older PC deletion record can update HOME but carries no ticket list. Reopen the PC's USB library after an interrupted deletion to finish recovery.

## Compress games

Manager automatically scans savings when it opens a connected USB library. You can browse the library or switch tabs while it runs. If an update or DLC lacks a usable permission backup, Manager tries the base game alone and labels the result **Base only**. If the base also cannot be read, its estimate is unavailable. Scanning never asks you to select an NSP.

Select games in **USB library → Scan savings** to see their current size, estimated compressed size and the percentage and bytes you could save. Clear the selection to scan the whole list. Manager samples the installed files on USB. **Install games → Scan savings** previews the packages in your queue, even before connecting a drive. Package estimates include the selected update and DLC. The actual free space gained can differ when games share files. One progress bar follows the scan, preparation, compression, verification and USB installation.

The **Compression** column updates when the library opens. **Nexus compressed** identifies games compressed by PC Manager 0.1.7 or later, and earlier replacements whose PC receipt still matches the installed files. **Nexus base** means a separate update was installed alongside that base. **Compressed** identifies a base game with the bundled compressor’s mark and compressed data. **Compressed base** means a separate update is also installed. **Compressed data** means the format is compressed but the source is unconfirmed. **Compressor mark** identifies a rebuilt base with no detected compressed base data. **No marker** and **Unknown** make no claim about which app produced the game.

For a new USB install, select **Install games → Compress before installing**. Add the base game, its matching update and any DLC together. NSP, NSX, NSZ, XCI and XCZ are accepted. Protected files need the original ticket and certificate. Manager builds and verifies a smaller package on the PC before writing to USB. Allow free space on the PC for the working files.

For an installed USB game, select **USB library → Compress game** and confirm the drive. Manager uses temporary space on the PC for the original and compressed packages. It stages and checks the new files on USB before replacing the installed copy, then clears its working files. Allow free space on USB for the compressed copy as well. If the drive disconnects, reopen the USB library on the same PC and drive to finish recovery. Open **Switch Manager 0.2.40 or later** with the drive connected. The PC writes a verified change record to USB. On startup, Switch Manager uses it to update the USB map and HOME registration. Drives compressed with earlier PC versions can use their existing records. If the drive lacks a usable permission backup, Manager asks you to select your original package.

Compression merges the selected update into the rebuilt base game. Keep your original packages so you can rebuild with future updates. A separate update for the original base can prevent the compressed game from starting. The upstream compressor requires compatible signature patches and Switch system software 12.0.0 or newer. [hacBrewPackLZ documentation](https://gitlab.com/ismaellozanoperezserrano/hacbrewpacklz/-/blob/694868b4e048dff84884ee9746e44d0d8392c41f/README.md)

Direct Play compression is available as an opt-in beta. Select a base game with its update and DLC, then choose **Compress for Direct Play (beta)** before copying to USB or uploading over Wi-Fi. The PC expands NSZ to NSP and XCZ to XCI in temporary storage, then builds and verifies a playable LZ4 NSP. The finished NSP contains standard NCA members, which Nexus maps directly from the package. Allow temporary space on the PC for the expanded file and the compressed copy. Use a fresh destination and keep the original packages for later updates. For SMB or NFS, choose **Save compressed folder… (beta)** and select a share mounted on your PC. Link the resulting game folder through the SMB / NFS Explorer.

## Games already on your USB drive

Open **USB library**, select the games and choose **Create Switch import**. Connect the drive to your Switch and open Nexus Manager 0.2.55. To start the process manually, choose **Install Games → Import from PC**. Creating an import record leaves the game files in place. Games that require a ticket still need their original permission data.

Select a game to see its artwork, description (when available), size, updates and DLC. Manager first reads artwork from the game. The built-in English catalogue provides descriptions and can look up missing covers on Nintendo’s image server. Downloaded covers are cached on the PC. [TitleDB catalogue](https://github.com/blawar/titledb)

Copying a newer update removes an older standalone update once the replacement is verified. Packages containing a base game or DLC and files the Switch still links to are kept. The USB filename update for NX2 supports names such as **Pokémon™ @ Home®** on FAT32 and exFAT.

## Support Nexus

The yellow Buy Me a Coffee button at the top of the Windows app opens my support page in your browser.

If Nexus has been useful to you, consider [buying me a coffee](https://www.buymeacoffee.com/TechRepairs4u). Your support gives me more time to build new features and test fixes. Thanks for supporting my work!

<a href="https://www.buymeacoffee.com/TechRepairs4u"><img src="https://cdn.buymeacoffee.com/buttons/v2/default-yellow.png" alt="Buy Me a Coffee" width="217" height="60"></a>

## Build and test

The desktop app targets .NET 8. The separate compression engine needs the .NET 10 SDK at build time. Run `.\Windows\Publish.ps1 -OutputDirectory .\publish` to build both executables. If the .NET 10 SDK is installed separately, pass its executable with `-CompressionDotnet`. To build the installer, also pass `-InstallerCompiler` with the path to Inno Setup 6's ISCC.exe.

For an app update, increase the version in Windows/NexusManagerPC.csproj, build the installer and attach **Nexus-Manager-PC-win-x64-Setup.exe** to the matching stable GitHub release (for example, `v0.1.9`). Set that release as latest. Manager checks the release version, download size and GitHub SHA-256 digest before starting setup.

Run `dotnet run --project Tests -c Release` for transfer and ticket-framing tests. For the full synthetic library test, generate input with `python Tests/make_fixture.py <empty-directory>` (requires Python cryptography). Pass the generated fixture.keys, fixture.nsp and shared.nsp to the test runner in that order. Test files hold random test keys and synthetic data. An actual console is needed to validate ticket acceptance and HOME behaviour.

LibHac 0.19.0 reads package metadata. Windows USB device identification is shared with Nexus HATS Desktop.

