# Halo Reloaded design preview

The [native launcher and installer](../README.md) runs on Windows, Linux and Mac. This folder contains a clickable offline demonstration of the Windows and Linux designs from Paper, using the launcher’s [artwork](../Art).

[Open the preview](index.html) in a browser. The tabs, platform switch and reset button sit outside the launcher. All versions, accounts, releases, file choices and job results are samples. The preview never reads a disc, downloads software, changes files or launches a game.

## Try the install flows

- Choose **Installer** to see the ODST screen with Disc 2 already installed. Click **Install DISC 1**, choose a sample source and click **Install**. **Try ODST Disc 2** demonstrates the wrong-disc message.
- For both games, choose **Installer → Install Options → Start with Halo 3**. Select the Halo 3 disc, then **Install Options → Also install ODST**. Add Disc 2 if desired. Cancel during the second game to keep the first available.
- Open **Menu** to try the release branches, automatic updates and install location. Select the player in the top left to try the profile picker.
- Open **Menu → Profiles** for Edit and Sync Profiles. **Get code** and **Enter code** demonstrate a sample transfer offline. Use the native launcher to copy a real profile.
- Select a game in **Launcher** to see its release offer, settings, local record and Play action. Test an interrupted update or use **Play → Try missing files** to see the setup-required path.
- The **Linux** and **Windows** controls switch sample paths and package formats. Each simulated library is independent. Reset restores both.

## Check and package the preview

From the repository root run the following commands with Node.js.

```sh
node design/check.cjs
node design/check.cjs ../halo-3 ../odst-reloaded
node design/bundle.cjs
```

The second command optionally compares sample launch arguments to local game manifests. Both checks verify the bundle contains all seven Paper images. The bundle command writes a portable `out/Halo-Reloaded.html` file.
