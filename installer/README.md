# The installer

`build-installer.ps1` in the project folder builds `installer\out\MintMicSetup.exe`.

## VB-CABLE inside the installer

By default VB-CABLE is not inside. MintMic then shows people how to get it when it first starts.

VB-CABLE's own license says: "It is not allowed to integrate the VB-CABLE package in another software installation procedure without Author agreement." So the all-in-one version needs VB-Audio's agreement first. Once you have it:

1. Save their written answer as `installer\vb-cable\agreement.pdf` (or `.eml`, `.txt`).
2. Download VB-CABLE from https://vb-audio.com/Cable/ and extract the whole zip, unchanged, into `installer\vb-cable\package`.
3. Run `build-installer.ps1 -WithVbCable`.

The build checks that the driver is signed by Microsoft and its setup by VB-Audio. The installer calls VB-CABLE's setup with `-i -h` to install and `-u -h` to remove. Ask VB-Audio to confirm these options: they aren't in its readme.

The installer names VB-CABLE, VB-Audio, www.vb-cable.com and that it is donationware, as the license asks.

## Signing

`build-installer.ps1 -Certificate <thumbprint>` signs the engine, the app, the installer and the uninstaller with a code signing certificate from your Windows certificate store, and adds a timestamp.

## Trying it

`build-installer.ps1 -Test` builds a separate "MintMic Test" that installs for you only and keeps out of the way of the real one. For automated runs only: its window opens off-screen.
