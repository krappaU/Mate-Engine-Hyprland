# Mate Engine for Wayland

**A desktop pet that lives on your Linux desktop.** She sits on your windows, jumps between them, hangs from your bar,
dances, and answers when you talk to her. Bring your own character: VRM and MMD models both work.

![Three avatars on a Hyprland desktop: one sits on a window, one rests on her macaron bed, one lies on another window](docs/images/desktop.webp)

This is a fork of [Mate-Engine-Linux-Port](https://github.com/Marksonthegamer/Mate-Engine-Linux-Port), the unofficial
Linux port of shinyflvre's [MateEngine](https://github.com/shinyflvre/Mate-Engine) (a free alternative to Desktop Mate).
It is a **native Wayland client**: no XWayland, no window rules, and clicks go through everything but her. It is
made for Hyprland, also knows its way around KDE Plasma 6, Cinnamon and niri, and runs with fewer tricks on
[some other desktops](#other-desktops). GNOME is not supported for now. X11 is not supported anymore: the last version for it is [5.0.0-hyprland5](https://github.com/krappaU/Mate-Engine-Wayland/releases/tag/X5.0.0-hyprland5).

It is not affiliated with or endorsed by the MateEngine project or the upstream Linux port.

<details>
<summary><b>Contents</b></summary>

- [Quick start](#quick-start)
- [What she does](#what-she-does)
- [Models, dances and mods](#models-dances-and-mods)
- [Talking to her](#talking-to-her)
- [On Hyprland](#on-hyprland)
- [Other desktops](#other-desktops)
- [Why it is made this way](#why-it-is-made-this-way)
- [MateEngine's versions](#mateengines-versions-and-this-fork)
- [If you own the Steam version](#if-you-own-the-steam-version)
- [Options](#options)
- [Building](#building-from-source)
- [Known issues](#known-issues)
- [Credits](#credits-and-license)

</details>

> [!NOTE]
> **Made with AI assistance.** Most of the code this fork adds on top of the upstream Linux port was written by an AI
> coding assistant, [Claude Code](https://claude.com/claude-code) by Anthropic, directed, reviewed and tested by the
> maintainer. Commits written with it carry a `Co-Authored-By: Claude` trailer.

## Quick start

> [!NOTE]
> Up to release 5 (`5.0.0-hyprland5`) this was *Mate Engine for Hyprland*, and its packages, files and command had
> `hyprland` in place of `wayland` in their names. From release 6 on they are named as below. The new packages take the
> place of the old ones, the `mate-engine-hyprland` command keeps working, and your settings and avatars stay.

**Debian, Ubuntu**: download `mate-engine-wayland_<version>_amd64.deb` from
[Releases](https://github.com/krappaU/Mate-Engine-Wayland/releases) and install it with
`sudo apt install ./mate-engine-wayland_<version>_amd64.deb`.

**Fedora, openSUSE**: download `mate-engine-wayland-<version>.x86_64.rpm` and install it with
`sudo dnf install ./mate-engine-wayland-<version>.x86_64.rpm` (openSUSE: `sudo zypper install`).

Both install to `/opt/mate-engine-wayland` with a `mate-engine-wayland` command and a "Mate Engine (Wayland)"
launcher entry, and are removed like any other package.

**Any distribution**: download `MateEngineX-Wayland_<version>.tar.gz`, unpack it and run `install.sh` from the
unpacked folder. It installs to `/opt/MateEngineX` and adds a `mateengine`
command and a "Mate Engine" launcher entry (`install.sh --uninstall` removes them).

**Arch Linux**: download one file and build the package with it. It isn't on the AUR for now.

```bash
mkdir -p mate-engine-wayland && cd mate-engine-wayland &&
curl -O https://raw.githubusercontent.com/krappaU/Mate-Engine-Wayland/main/packaging/aur/PKGBUILD &&
makepkg -si
```

It needs `base-devel`, fetches the release and what it depends on, and installs like the packages above, next to the
upstream `mateengine` package if you have it. To update, do the same again; to remove it,
`sudo pacman -R mate-engine-wayland-bin`. To build from your own checkout instead, see
[Building from source](#building-from-source).

**NixOS, Nix**: `nix run github:krappaU/Mate-Engine-Wayland/nix` tries it without installing. To install it, see
[`packaging/nix`](packaging/nix).

Then start it from your launcher. To start it with Hyprland, run `mate-engine-wayland` (or `mateengine`, if you used
`install.sh`) from your config.

- **Drag** her with the left button, onto a window to seat her.
- **Right-click** her for the menu: settings, dances, chat, alarm, bed and more.
- **Middle-click** her for a cake or a smoothie (with Food System on in the settings), and bring it to her mouth.
- Turn on **Move on her own** in that menu, and she finds her own places.

![The radial menu around an avatar](docs/images/menu.webp)

### Requirements

- Hyprland (tested with 0.57, Lua config), KDE Plasma 6 on Wayland (tested with KWin 6.8), Cinnamon 6 on Wayland, niri, or one of the
  [other desktops](#other-desktops).
- Vulkan drivers.
- `gtk3 glib2 libayatana-appindicator libpulse dbus wayland libxkbcommon`.
- `pipewire-pulse` (or PulseAudio) for the dancing feature.

## What she does

![She gets up, jumps to another window and sits down there](docs/images/jump.webp)

**By herself**, with "Move on her own" on, every few minutes:

- She walks along what she is on: a window's top edge, a bar or the bottom of the screen. She runs when it's far.
- She jumps to another window, or takes another pose where she sits.
- She hangs by her hands from the bar at the top of the screen.
- She hides behind a side edge of the screen and peeks out.
- She floats about on her bed, a giant macaron.

She only goes where you can see her, and stays put while a menu is open or she is talking, dancing or sleeping. How often she
moves is set separately for sitting and standing.

**With you and your windows:**

- **Put her** on a window or a bar to sit, with her feet near an edge to stand, just under the bar to hang, or against an
  outer side of the screen to hide. **Let go of her in the air** and she falls until she lands on something.
- **Move a window** and she stays on it. **Close it** and she falls to the next one below, or to the bottom of the screen.
  Catch her on the way if you can.
- **Drag a window past her** while she stands at the bottom of the screen, and now and then she runs after it and jumps on.
- **Drop a floating window over her** and she peeks out, pushes it a little aside and waves.
- **Move the cursor about just above her head** and now and then she looks up at it, crouches like a cat, and jumps. If she
  catches it, she hangs from it wherever it goes. Hold still at an edge to put her down there, or shake her off. After a while
  she lets go by herself. (Not on niri, which doesn't tell where the cursor is.)
- **Pat her head** for hearts. On the big screen, hold the left button and stroke her face.
- **Come back to the computer** and she waves.

Leaning on windows, getting squeezed between two of them, hanging upside down and leaping from her seat need animations that
can't be published. See [If you own the Steam version](#if-you-own-the-steam-version).

**All of it can be turned off.** The behaviors have switches in Settings > On her own and Settings > Window Feature. The Animations page (Settings > Movement) plays every walk,
jump, sit pose, gesture, idle and dance on her, and turns off those that don't suit a model, for that model only.

![The settings menu next to an avatar on a window, while another one hangs from the bar](docs/images/settings.webp)

## Models, dances and mods

- **VRM models**: import a `.vrm`, or start with the bundled avatars. Textures are compressed and the bundled avatars load only
  when picked: one VRM avatar went from about 650 to 310 MB of VRAM, and from 1.3 to 0.7 GB of RAM.
- **MMD models**: pick a `.pmx` in the same import dialog, keeping it in its folder with its textures. Its physics work.
- **Dances**: the dance player has playback speed, seeking, search and favourites. MMD dances (`.vmd`) are added with Load Mod in
  the mod list and play on any avatar; music (`.mp3`, `.ogg`, `.wav`) and a separate facial motion are taken from the same
  folder. Camera motions are not used. She gets up from her seat first.
- **Steam Workshop**: if you own MateEngine on Steam, the models and mods you subscribed to show up by themselves. Steam doesn't
  need to be running, and libraries on other drives are found. Removing an item in the app only hides it: unsubscribe in Steam to
  delete it. (Flatpak and Snap Steam folders are checked too, but untested.)
- **Voice packs** are switched one at a time, since they replace the same sounds.

Japanese names in the menus need a font for them on the system, such as Noto Sans CJK.

## Talking to her

She can chat, and comment on what happens, through [Ollama](https://ollama.com), OpenAI,
[llama-swap](https://github.com/mostlygeek/llama-swap) (an OpenAI-compatible proxy for local llama.cpp servers) or the
built-in LLMUnity engine. Ollama, llama-swap and LLMUnity run on your own machine; OpenAI uses its API. Each avatar can
have her own character: the system prompt is kept per model.

<details>
<summary><b>Chat, Ollama parameters and reactions in detail</b></summary>

- **AI chat**: the engine (LLMUnity, Ollama, OpenAI, llama-swap or ask) is a setting (Settings > AI > Chat engine)
  instead of a question every time. Buttons and commands under the input: Stop (or Esc), Retry, Undo, Clear, and
  `/help`, `/model`, `/engine` (`/engine openai`, `/engine llamaswap`, ...); Shift+Enter makes a new line. The remote
  chat says when the engine can't be reached or a model is missing, turns "thinking" off for Ollama models that think,
  and honors `OLLAMA_HOST`. OpenAI and llama-swap use the OpenAI-compatible Chat Completions API: Settings > AI has a
  base URL (empty uses `https://api.openai.com/v1` or `http://127.0.0.1:8080/v1`) and an optional API key, sent as a
  Bearer token and stored in `settings.json`. With OpenAI, what you write and the chat before it go to OpenAI, and with
  reactions on also what they are about, such as the app and title of the window you work in (YOUR WINDOW in Settings >
  AI > Reaction settings turns that off) and of the one she sits on. "Ask" lets you choose between Ollama and LLMUnity
  when the chat opens. The parameters field in Settings > AI (titled OLLAMA PARAMETERS, OPENAI PARAMETERS or LLAMA-SWAP
  PARAMETERS for the active engine) adds request parameters to that engine's chat and reactions, one per line or as
  JSON: for Ollama ([API docs](https://github.com/ollama/ollama/blob/main/docs/api.md)) `keep_alive = 30m`, `num_ctx =
  8192`, `temperature = 0.7`; for OpenAI and llama-swap `temperature = 0.7`, `max_tokens = 2000`, etc. (`name = null`
  leaves one out). Each remote engine keeps its own model, endpoint and parameters. The system prompt (Settings > AI) is
  kept per model: each avatar can play its own character. A model without a prompt of its own uses the shared one
  (`ZomeAI_prompt.txt`): a general template to start from, with the avatar's name filled in (`{name}`, which works in
  your own prompts too). Editing the prompt gives the current model its own. A changed prompt counts from the next
  message or reaction, and she starts over with it: what was said before stays in the chat, but the model doesn't get it
  anymore.
- **The built-in engine** (LLMUnity) needs its model, which the releases don't include: `llama-3.2-3b-instruct-q4_k_m.gguf`,
  in `MateEngineX_Data/StreamingAssets` of the installation.
- **Reactions written by the AI** (Settings > AI > Reactions): with event-based messages on, the avatar's lines come
  from the chat engine you picked (Ollama, OpenAI, llama-swap or the built-in one), in the character of the chat's
  system prompt. While Chat engine is set to "Ask", there are only the preset lines. A remote engine can use another
  model for them than for the chat (Settings > AI > Reaction model; a small one is fast enough); the built-in engine is
  started by the first reaction, with preset lines until its model is loaded. She comments:
  - when dragged (once per drag), dancing, napping, fed, or put down on a window (with the pose and the window's app
    and title); poses taken while still held wait until she is let go;
  - for cursor gestures in any pose, once the cursor has stayed on her for a moment: head pats, the cursor resting
    in front of her face, tickling her feet, holding hands, and pokes (a quick click on her head or body);
  - an idle line now and then (50% every 30 s, in any pose), with the time of day, pose and window;
  - with those, the app and title of the window you work in (the focused one), unless "Your window" is off in the
    Reaction settings;
  - a welcome back after 5 minutes without input (no idle lines meanwhile).

  Requests are rate-limited (one at a time, 3 s apart, cooldowns per kind); the preset line is shown when the AI is
  busy, slow or off. The bubble shows beside her face, on the side and above or below where it fits on the monitor;
  a bubble replaced by a new one drifts away and fades. The timings and chances are in Settings > AI > Reaction
  settings, with how many of her last lines go with each request; after she mentions the time it is left out of the
  prompt for that many lines. A radial menu item pauses and resumes the reactions.

  Chat and reactions know of each other: what she says by herself is in the chat too, so you can answer it, and
  her reactions know what you chatted about in the last half hour.

</details>

## On Hyprland

There is nothing to set up. If you had rules for an old version under XWayland (float, no focus, special workspace, keep-on-top hooks,
hitbox scripts), remove them.

- **Click-through to the pixel**: the empty space around her never catches clicks.
- **Real windows, real edges**: she sits on a window's visible top, border and hyprbars title bar included, and hides what is
  behind that window.
- **Workspaces**: she belongs to the workspace, or the window, you put her on, and follows that window to other workspaces. A
  setting shows her on all of them.
- **Monitors**: she can stand across two, and be dragged between them. Unplugging one, or waking from deep sleep, doesn't crash
  the app.
- **Layers**: "Always on top" puts her over your windows, otherwise she is below them.
- **Ambient light** from your desktop falls on her.
- **Keyboard**: typing, copying and pasting work in her chat and text fields.

## Other desktops

| | She | Your windows |
|---|---|---|
| **KDE Plasma 6** (Wayland) | all of it | sits on them, follows them, pushes them, hangs from a top panel |
| **Cinnamon 6** (its Wayland session) | all of it | the same as on KDE |
| **niri** | all of it, but she doesn't see bars and docks: she stands on the bottom of the screen and hangs from its top edge | sits on them, falls when you pull them away, pushes them. Up to 26.04 that is floating windows only; niri's development version also tells where the tiled ones are |
| **COSMIC**, **MATE** on Wayfire | shows, can be dragged, menus, chat, stands on the bottom of the screen | she doesn't know where they are: no sitting on them |
| **GNOME** | not supported | it has no wlr-layer-shell, which she is shown with |

- **KDE Plasma**: there is nothing to set up. While she runs, a small script in KWin tells her about your windows and the
  pointer; it goes when she quits. She takes the keyboard only while you type to her, and gives it back to your window after.
- **Cinnamon**: nothing to set up either, she does it with a script in Cinnamon, like on KDE. Tested with 6.8.
- **niri**: nothing to set up. A window isn't anywhere for niri while you drag it, so she can't ride along or run after it. When
  the column she sits on scrolls out of view, she drops down and stays with you. Tested with 26.04 and the development version.
- All of these were tested in nested test sessions, not in daily use. **COSMIC** and **MATE** were only tried out, with one screen; for
  MATE that was its compositor, Wayfire, not the whole desktop. Reports are welcome.
- Other compositors with wlr-layer-shell may work the same way.

## Why it is made this way

- **A layer surface instead of a window.** Under XWayland a pet is a transparent window that has to be floated, pinned, kept out
  of focus and cut to shape with rules and scripts. A wlr-layer-shell surface is none of the compositor's windows, so none of that
  is needed. Unity can't make one, so a small C plugin (`Plugins/WaylandLayer`) shows Unity's frames on it, and Unity's own window
  stays in a hidden special workspace. `launch.sh` adds the rules for that at runtime; your config is not touched. On other
  desktops Unity has no window at all.
- **Only the part she covers is copied.** That and an integration that no longer polls every millisecond took one idle avatar from
  about 2 CPU cores to 0.5.
- **She moves only floating windows.** Pushing a tiled one would rearrange your layout.
- **She goes somewhere, not just around.** Upstream's stroll in a random direction was left out: here she picks a place, and
  walks or jumps there.
- **Animations from free sources.** Walks, jumps and the hang come from open motion data (see
  [Credits](#credits-and-license)), so the releases can include them.
- **Local AI first.** Ollama, llama-swap and the built-in engine stay on your machine; OpenAI is there too if you
  want it. Upstream's other cloud chat providers were left out, at least for now.

## MateEngine's versions, and this fork

| | Code | Here |
|---|---|---|
| MateEngine X3.2, Linux port | public | what this fork started from |
| MateEngine `x5.0` branch | public, upstream's newest public code | caught up with, except for the list below |
| MateEngine 2, the current Steam version | closed | nothing from it is in this repository or its releases |

The version number names the upstream code the fork has caught up with: X5.0.

**The Steam version is a different program now.** MateEngine went on as a closed-source app on Steam, so its new features can't be
merged. Some of what it does was written anew for this fork: falling, following windows, leaning, squeezing, leaping and
hanging upside down. What that means:

- The code for these is here, but the Steam version's animations are not: their author doesn't allow publishing them.
- In a released build she falls and follows windows with animations that are free to share. Leaning, squeezing, leaping
  and hanging upside down are left out, together with their settings.
- The Steam version's new avatars are not included either.
- New Steam updates don't show up here by themselves.

<details>
<summary><b>What came from upstream's x5.0, and what was left out</b></summary>

Backported, some of it reworked for Wayland and for how she moves here:

- 30 idles, 4 dances, a sit pose and the bouncy walk.
- Pushing windows away (here floating ones only, on Hyprland, KDE, Cinnamon and niri).
- Hiding at a side edge of the screen, with its peeking animation.
- Hearts for head pats, and for stroking her face on the big screen.
- MMD models (`.pmx`) as avatars, with their physics, and MMD dances (`.vmd`), on any avatar.
- The dance player's playback speed and seeking, and the search in the mod list.
- Fixes: a slowly loading model no longer replaces one picked after it, an empty settings file no longer breaks
  loading, and turns and jumps in the idles are not cut off.

Left out, at least for now:

- Groq and Claude as chat providers (OpenAI is supported through its API).
- Uploading to the Steam Workshop.
- The new icons and settings layout.
- Upstream's walking, a stroll in a random direction: "Move on her own" does more.

</details>

## If you own the Steam version

You can add its window animations to **a build of your own**. That turns on:

- **Leaning**: put her down beside a window, tiled ones too, or bring its side near her, and she leans on it. Pull it away and she
  stumbles.
- **Getting squeezed**: slide two windows together with her between them.
- **Hanging upside down**: drag her to the top of the screen and let go.
- **Leaping** straight from her seat onto another window.
- The Steam version's own animations for falling and landing.

The released packages can't be changed afterwards: the animations are built into the app, so you need Unity.

1. Install MateEngine from your Steam library. It is a Windows program, so Steam may need Steam Play (Proton) turned on for it.
   It doesn't have to run, only its files are needed.
2. Get this repository and do steps 1 and 2 of [Building from source](#building-from-source).
3. Get the animations out of your copy. This needs only Python 3, and changes nothing in the game's folder:
   ```bash
   python3 Tools/steam-clips.py
   ```
   If it doesn't find the game, give its folder: `python3 Tools/steam-clips.py /path/to/steamapps/common/MateEngine`.
4. Build the player (step 4 there), or the Arch package with `PKGBUILD.local`. The new switches are in Settings > Window Feature
   (leaping: on the Animations page).

> [!IMPORTANT]
> **Keep the animations, and any build made with them, to yourself.** They belong to MateEngine's author, who doesn't allow
> publishing them. They go to `Assets/Private`, which git ignores. Such a build has a file named `PRIVATE_CLIPS_DO_NOT_PUBLISH`
> next to the executable, and the packaging script refuses it.

The script reads the game's files as they were in December 2026. A later Steam update may change them; the script then stops with a
message instead of writing broken animations. To go back to a build without them, move `Assets/Private` and
`Assets/Private.meta` out of the project and build again.

## Options

`launch.sh` and the app read these environment variables:

| Variable | Default | |
|---|---|---|
| `MATEENGINE_LAYER_FPS` | Unity's frame rate | cap the rate frames are sent to the compositor |
| `MATEENGINE_LAYER_DEBUG` | off | `1`: log input, presenter, window-sitting and reaction bubble decisions |
| `MATEENGINE_LAYER_FULL_READBACK` | off | `1`: read back whole frames (if part of a menu ever goes missing) |
| `MATEENGINE_SIT_POSE` | random | `0`-`22`: always use that window-sit animation |
| `MATEENGINE_WORKSHOP_DIR` | found through Steam | more Workshop folders (`<library>/steamapps/workshop/content/3625270`), `:`-separated |

More of them, for testing (forcing a walk, a jump, hanging, peeking or the bed), are in [AGENTS.md](AGENTS.md).

She is rendered with Vulkan; `launch.sh` passes `-force-vulkan` (pass `-force-glcore` to use OpenGL instead).

## Building from source

1. Install Unity **6000.2.6f2** with Unity Hub (the editor is expected in `~/Unity/Hub/Editor/6000.2.6f2/Editor/`).
2. Build the file dialog plugin (not committed, as upstream asks contributors to build it themselves). Needs `gcc`,
   `cmake` and GTK 3 headers:
   ```bash
   make -C Plugins/StandaloneFileBrowser
   mkdir -p "Assets/MATE ENGINE - Packages/StandaloneFileBrowser/Plugins/Linux/x86_64"
   cp Plugins/StandaloneFileBrowser/build/libStandaloneFileBrowser.so "Assets/MATE ENGINE - Packages/StandaloneFileBrowser/Plugins/Linux/x86_64/"
   ```
3. Optionally rebuild the layer-shell plugin (a stripped build is committed in `Assets/Plugins/x86_64`). Needs
   `wayland-scanner`, `wayland-protocols`, and the `wayland-client` and `xkbcommon` headers:
   ```bash
   make -C Plugins/WaylandLayer install
   ```
4. Build the player, either in the Unity editor (executable name `MateEngineX.x86_64`), or from a terminal:
   ```bash
   ./build.sh /path/to/output/MateEngineX.x86_64
   ```
   Build into a folder outside the project: the build copies `launch.sh` and `install.sh` next to the executable.
5. Run `launch.sh` from the output folder.

On Arch Linux, `PKGBUILD.local` does steps 4 and 5 as a package: it builds the player from the checkout and installs it
to `/opt/mate-engine-wayland`, in place of `mate-engine-wayland-bin`. Steps 1 and 2 come first; set `UNITY_EDITOR` if
the editor is somewhere else.

```bash
cd packaging/aur && makepkg -fsi -p PKGBUILD.local
```

`Plugins/WaylandLayer/test` has a standalone test program for the plugin (`make -C Plugins/WaylandLayer test`).

## Known issues

- Floating windows are assumed to have a hyprbars title bar when the plugin is loaded (a per-window `no_bar` rule
  can't be queried), so the avatar sits ~20 px too high on floating windows without one. Give those windows the tag
  `nobar` with a window rule and turn on "No title bar on 'nobar' windows" (Settings > Window Feature).
- She hangs only from a bar that touches the top of the screen and reserves its space: not from a floating bar with a gap
  above it, or one that hides by itself.
- Every extra avatar ("Open Avatar 1-8") is a whole separate copy of the app: each takes roughly 0.5 CPU core at
  60-90 fps, 260-320 MB of VRAM and 0.7 GB of RAM.
- Mods: only voice packs have been tested (they load, Windows-built Workshop ones included). Upstream lists mods as
  not working correctly, so other kinds may not.

## Credits and license

- [MateEngine](https://github.com/shinyflvre/Mate-Engine) by shinyflvre (Johnson Jason) and contributors.
- [Mate-Engine-Linux-Port](https://github.com/Marksonthegamer/Mate-Engine-Linux-Port) by Marksonthegamer: the Linux
  port this fork builds on. Its README (including 简体中文) covers the features shared with upstream.
- Walk, run, step and gesture animations: adapted from the [Bandai Namco Research Motion Dataset](https://github.com/BandaiNamcoResearchInc/Bandai-Namco-Research-Motiondataset)
  by Bandai Namco Research Inc., [CC BY-NC 4.0](https://creativecommons.org/licenses/by-nc/4.0/) (non-commercial use
  only).
- Jump animations: from [KayKit Character Animations](https://kaylousberg.itch.io/kaykit-character-animations) by Kay
  Lousberg ([www.kaylousberg.com](https://www.kaylousberg.com)), [CC0](https://creativecommons.org/publicdomain/zero/1.0/).
- Hanging animation: from [Mesh2Motion](https://github.com/Mesh2Motion/mesh2motion-app),
  [CC0](https://creativecommons.org/publicdomain/zero/1.0/).

Licensed under the MateEngine Pro License v2.0 (see [LICENSE](LICENSE)): free of charge, source available, no
selling. The parts taken from upstream's x5.0 are under its v2.1
([license](Third%20Party%20Licenses/MateEngine%20x5.0/LICENSE.md)). Third-party components are listed in [NOTICE.txt](NOTICE.txt) and `Third Party Licenses/`.
