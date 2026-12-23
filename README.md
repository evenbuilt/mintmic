<p align="center">
  <a href="https://www.mintmic.com">
    <picture>
      <source media="(prefers-color-scheme: dark)" srcset=".github/banner-dark.png">
      <img src=".github/banner-light.png" width="100%" alt="MintMic. Make your mic sound better in one click.">
    </picture>
  </a>
</p>

<p align="center">
  <a href="LICENSE"><img alt="License: GPL-3.0" src="https://img.shields.io/badge/license-GPL--3.0-46e0b9?style=flat-square&labelColor=07201d"></a>
  <img alt="Windows 10 and 11" src="https://img.shields.io/badge/Windows-10%20%7C%2011-46e0b9?style=flat-square&labelColor=07201d">
  <img alt="C# and Rust" src="https://img.shields.io/badge/C%23%20%2B%20Rust-46e0b9?style=flat-square&labelColor=07201d&label=made%20with">
  <a href="https://www.mintmic.com/guides"><img alt="Guides" src="https://img.shields.io/badge/guides-mintmic.com-46e0b9?style=flat-square&labelColor=07201d"></a>
  <a href="https://buymeacoffee.com/mintmic"><img alt="Buy us a coffee" src="https://img.shields.io/badge/support-buy%20us%20a%20coffee-46e0b9?style=flat-square&labelColor=07201d"></a>
</p>

MintMic is a free mic tuner for Windows. It listens to you for a few seconds, sets your mic up for your voice and takes the background noise out. Discord, OBS and your games get the result through a virtual mic.

This is the app and its sound engine: everything that touches your voice.

![The MintMic dashboard: input and output meters, before and after, mode, and sliders](.github/dashboard.png)

## What it does

- **Auto-Tune.** Four seconds of quiet and one spoken line. MintMic measures your room and your voice, then sets the low cut, equalizer, level, noise removal and limiter. It tunes the mic, never your pitch.
- **Honest before and after.** Both takes play at the same loudness, because louder always sounds better.
- **Four modes.** Gaming, Streaming, YouTube and Podcast. Each mic keeps its own tuning for each.
- **Studio finish.** One slider from natural to broadcast: one steady level, no mud, no sharp edges.
- **Extras, only if you want them.** Mic coach, echo reduction, studio noise removal, and Singing and Rap modes with reverb, delay and doubling. The installer asks.
- **Every stage, if you want it.** Low cut, hum removal, noise removal, noise gate, an equalizer with up to 10 points you can drag, de-esser, studio finish, compressor and limiter.
- **Profiles.** With shortcuts, automatic switching when a game opens, and `.mintmic` files to share.
- **Quiet in the background.** Close the window and it stays by the clock. `Ctrl + Alt + M` mutes you everywhere at once.

## How it works

```mermaid
flowchart LR
  mic([Your mic]) --> engine
  subgraph engine [mintmic-engine, Rust]
    direction LR
    cut[Low cut<br>Hum removal] --> noise[Noise removal<br>RNNoise] --> gate[Noise gate] --> eq[Equalizer] --> dyn[De-esser<br>Studio finish<br>Compressor] --> lim[Volume<br>Limiter]
  end
  engine --> cable([CABLE Output])
  cable --> apps([Discord, OBS, games])
  app[MintMic window, C# and WPF] -. settings .-> engine
```

The window only sets things up. The sound runs in a small Rust program of its own, so it keeps going when the window is closed.

| Measured on our own PC | |
|---|---|
| Delay the engine adds, noise removal on | 24.9 ms at most, over 10 minutes |
| Processor | 0.7% of one core on average |
| Breaks in the sound | 0 in the same 10 minutes |

The virtual mic's driver adds its own delay on top, about 106 ms with VB-CABLE's default settings.

## Private by design

Your voice is worked on in memory, on your PC. Nothing is uploaded, there's no account and no telemetry, and this edition doesn't connect to the internet at all. Profiles hold numbers and a few words. An imported file with anything unknown, missing or out of range is refused.

## Get it

The installer comes from [mintmic.com](https://www.mintmic.com/download). You also need [VB-CABLE](https://vb-audio.com/Cable/) by VB-Audio, a free virtual mic. MintMic walks you through adding it.

Stuck? The [help center](https://www.mintmic.com/help) goes step by step.

## Build it

You need Windows 10 or 11 and the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).

```powershell
powershell -ExecutionPolicy Bypass -File .\publish.ps1     # makes publish\MintMic.exe
dotnet test tests\MintMic.Tests
```

The built Rust parts are in the repository, so you only need [Rust](https://rustup.rs) to change them. After a change, `native\build.ps1` tests them, builds them and puts them in place. `build-installer.ps1` makes the installer and needs [Inno Setup 6](https://jrsoftware.org/isinfo.php).

| Folder | What's in it |
|---|---|
| `src/MintMic` | The app: tuning, profiles, settings, the window |
| `native/mintmic-engine` | The sound engine between your mic and the virtual mic |
| `native/mintmic-voice` | Echo reduction, noise gate, de-esser, studio finish, compressor, effects, volume, limiter |
| `tests` | Tests for the measuring, the sound, profiles and settings |
| `installer` | The installer |

The download on mintmic.com is built from this source plus one part that isn't in this repository: the Community tab, where people share profiles. Its server isn't here either. What you build yourself does everything else the same.

## Help out

Bug reports and pull requests are welcome. [CONTRIBUTING.md](CONTRIBUTING.md) says how, and [SECURITY.md](SECURITY.md) where to send anything that shouldn't be public.

MintMic is free. If it helps you, you can [buy us a coffee](https://buymeacoffee.com/mintmic). It's optional and unlocks nothing.

## License

The code is under the [GNU GPL 3.0](LICENSE). The MintMic name and logo aren't part of that: please give your own version its own name.

MintMic stands on the work of others: [RNNoise](https://github.com/xiph/rnnoise) through [nnnoiseless](https://github.com/jneem/nnnoiseless), [DeepFilterNet](https://github.com/Rikorose/DeepFilterNet), [noise-suppression-for-voice](https://github.com/werman/noise-suppression-for-voice), [NAudio](https://github.com/naudio/NAudio), [Inter](https://rsms.me/inter/) and [Lucide](https://lucide.dev). Every license is in [LICENSES.txt](LICENSES.txt).

<p align="center"><sub>Made by <a href="https://evenbuilt.com">Evenbuilt</a></sub></p>
