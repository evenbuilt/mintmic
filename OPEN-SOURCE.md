# MintMic and Open Source

Last changed: December 23, 2026

**In short: the part of MintMic that touches your sound is open. You can read it, build it and change it.**

## What is open

- the Windows app: tuning, profiles, settings and everything you see
- the sound engine that runs between your mic and your apps
- the voice stages: echo reduction, noise gate, de-esser, studio finish, compressor, vocal effects, volume and limiter
- the format of .mintmic profile files

The source code is at github.com/evenbuilt/mintmic, under the GNU General Public License, version 3 (GPL-3.0). You may use, read, change and pass it on. If you pass on a changed version, its source has to be open under the same license.

## What is not

- the Community tab and the server behind it, where people share profiles
- this website
- the MintMic name and logo

The open source edition builds without the Community tab and does everything else the same.

## Built on the work of others

MintMic contains these. Every license is in the file Licenses.txt, which is installed with MintMic and can be downloaded from the website.

- **RNNoise** through **nnnoiseless** by Joe Neeman and others: noise removal in the sound engine. BSD 3-Clause
- **RNNoise plugin** by werman (noise-suppression-for-voice, version 1.22): only used with Equalizer APO. GNU GPL 3.0. Its source is at github.com/werman/noise-suppression-for-voice
- **DeepFilterNet** by Hendrik Schröter, with **tract** by Sonos to run it: the studio noise removal, only there if you chose it in the installer. MIT or Apache 2.0
- **RustFFT**, **windows-rs** and smaller Rust libraries: MIT or Apache 2.0
- **NAudio** by Mark Heath: finding and reading mics. MIT
- **.NET** and **WPF** by the .NET Foundation and contributors: what the app is written in. The source is under MIT, the ready-made Windows files under Microsoft's .NET Library license
- **Inter** by Rasmus Andersson and contributors: the font. SIL Open Font License 1.1
- **Lucide**: the icons. ISC and MIT

## Made by others, not part of MintMic

- **VB-CABLE** by VB-Audio (www.vb-cable.com) is the virtual mic. It is donationware with its own license and is not open source.

## Your rights

Nothing in the MintMic terms takes away a right that one of these licenses gives you. For the parts under the GNU GPL you can get the matching source code from the address above, or by writing to legal@mintmic.com.
