# Helping out

Thanks for looking under the hood.

## Something is broken

Look in the [help center](https://www.mintmic.com/help) first. If it isn't there, open an issue with:

- what you did, what you expected and what happened
- your Windows version, your mic and how it's connected
- the app that was listening, like Discord or OBS

Please don't post recordings of your voice. Nobody needs them to find a bug.

## You want to change something

1. For anything bigger than a small fix, open an issue first, so nobody works for nothing.
2. Keep one change per pull request, and say why it's better.
3. Run `dotnet test tests\MintMic.Tests`. After a change in `native`, run `native\build.ps1` too, which tests, builds and copies the parts.
4. If it changes the sound, say what you measured before and after.

## Things that stay the way they are

- Voices never leave the PC, and recordings are never saved to a file.
- Profiles are data. They can't load files or run anything, and every value has a safe range.
- MintMic never touches a game. It only reads the names of running apps, and only if you turned on automatic switching.
- Added delay and processor use matter. If a change costs some, say how much.

By sending a change you agree that it's under the same license as the rest, the GNU GPL 3.0.
