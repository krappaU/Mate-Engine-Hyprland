# Mate Engine for Hyprland

A Hyprland-focused fork of [Mate-Engine-Linux-Port](https://github.com/Marksonthegamer/Mate-Engine-Linux-Port), the
unofficial Linux port of shinyflvre's [MateEngine](https://github.com/shinyflvre/Mate-Engine): a free desktop pet
(Desktop Mate alternative) with custom VRM support.

On Hyprland it runs as a **native Wayland client**: the avatar is a wlr-layer-shell surface instead of an XWayland
window, so it needs no window rules, clicks go through everything but the avatar itself, and it can sit on your windows.
On other desktops it runs as an X11 app (XWayland on Wayland desktops), like the upstream Linux port.

She can also move around by herself: she walks along your windows, jumps from one to another, hangs from the bar at the
top of the screen, peeks out from its side, and waves when you come back. With [Ollama](https://ollama.com) she comments
on what happens, in a character you write for each model.

![](Screenshot.png)

It started from the Linux port of MateEngine X3.2 and has since taken over much of upstream's newest public code, the
`x5.0` branch: see [What comes from upstream x5.0](#what-comes-from-upstream-x50).

This project is not affiliated with or endorsed by the MateEngine project or the upstream Linux port.

> [!NOTE]
> **Made with AI assistance.** Most of the code this fork adds on top of the upstream Linux port (the native Wayland
> presenter, the Hyprland integration, the fixes and optimizations listed below) was written by an AI coding assistant,
> [Claude Code](https://claude.com/claude-code) by Anthropic, directed, reviewed and tested by the maintainer. Commits
> written with it carry a `Co-Authored-By: Claude` trailer. If that matters to you, that's the information you need;
> the upstream project is linked above.

## What this fork adds

On Hyprland (native Wayland mode):

- **Layer-shell presenter**: a small C plugin (`Plugins/WaylandLayer`) shows Unity's frames on a wlr-layer-shell
  surface. "Always on top" puts it on the overlay layer, otherwise on the bottom layer. Unity's own window is kept
  in a hidden special workspace.
- **Pixel-exact click-through**: the input region follows the avatar's pixels; the empty space around it never
  catches clicks.
- **Multi-monitor**: the avatar can stand across two monitors and be dragged between them.
- **Workspaces**: the avatar belongs to the workspace it was dropped on (or the window it sits on), and follows that
  window to other workspaces, special workspaces included. A special workspace opened over it covers it. A setting
  shows it on all workspaces instead. It disappears and comes back with its workspace at once, without fading over
  the workspace animation (`launch.sh` adds a layer rule without animations for it).
- **Window sitting**: sits on a window's visible top edge (border and hyprbars title bar included), rests each sit
  and lie pose on the right body part, and hides what's behind the window it sits on.
- **Desktop ambient light** sampled with wlr-screencopy (xdg-desktop-portal as a fallback).
- **Keyboard input** to the avatar's UI (chat, text fields) through the layer surface, with copy and paste
  (Ctrl+C/X/V, Shift+Insert).
- **Sitting on the screen's bottom edge or a bar** keeps the whole radial menu (upstream's "taskbar" menu only had
  "jump off"), and menus stay on the monitor there.
- **Monitors coming and going**: a monitor that is unplugged and plugged back in, or drops off in deep sleep and
  comes back when it wakes, no longer crashes the app (a bug in Unity's Wayland backend; `launch.sh` preloads a small
  workaround), and the presenter reconnects after a compositor error.

What she does (the settings are in Window Feature):

- **Moving on her own** (also an item in the radial menu): every few minutes she does one of these. How often is set
  separately for sitting and standing.
  - Takes another pose where she sits.
  - Walks along what she is on: a window's top edge, a bar or the bottom of the screen. She runs when it's far, and
    steps sideways or backwards when it's very near. Her feet keep their place on the ground.
  - Jumps to another window, a bar or the bottom of the screen, and sits down or stands there.
    With every jump turned off she floats over instead.
  - Jumps up to a bar along the top of the screen, hangs from it by her hands, and drops again.
  - Hides behind a side edge of the screen and peeks out ("Peek from screen sides").
  - Lies down on her bed, the giant macaron, and floats slowly somewhere on the screen with it ("Rest on her bed").

  She only goes where she can be seen: windows on the workspaces shown, at a spot no other window covers, never
  maximized or fullscreen ones. She stays on her monitor unless "Move to other monitors" is on, and stays put while a
  menu is open or she is talking, dancing or sleeping. Grabbing her ends a trip.
- **Placing her**: drag her onto a window, a bar or the bottom of the screen to sit; put her down with her feet near the
  bottom of the screen or a window's top edge to stand on it; let go of her just under a bar at the top of the screen to
  hang from it. Dragged against an outer side of the screen, she hides there and peeks out. She stays on a window that moves, until it is
  closed, hidden, maximized or fullscreen. While she sits, a radial menu item switches to her next pose.
- **Pushing windows** (Hyprland, native Wayland): drop a floating window over her while she stands, and she peeks out from
  behind it, pushes it a little aside and waves. Tiled windows are never moved. Turn it off with "Push windows off her".
- **Leaning on windows**, tiled ones too: put her down standing beside a window, or move or resize one so that its side
  ends up near her, and she leans on it; pull it away and she stumbles. With "Move on her own" she also goes there herself.
  Only in builds with two animations of MateEngine's Steam version, which may not be published: the releases don't have it.
- **Falling**: close or minimize the window she sits or stands on, or move away the one she is jumping to, and she falls onto
  the next window under her, or lands on her feet at the bottom of the screen. Catch her on the way if you can.
- **Following windows**: drag a window past her while she stands at the bottom of the screen, and now and then she runs after it.
  Hold it still for a moment and she jumps onto it, even before you let go.
- **Getting squeezed**\*: slide two windows together with her between them; she braces against both and gets narrower.
- **Hanging upside down**\*: drag her to the top of the screen and let go; she jumps out of it and peeks in
  from above. She also goes there by herself.
- **Leaping**\* straight from her seat onto another window.

  \* These, and leaning, need animations of the Steam version that may not be published: a released build doesn't have them, and
  leaves them out. Each of these has its own switch in Window Feature (leaping: on the Animations page).
- **Hearts**: pat her head for hearts; on the big screen, hold the left button and stroke her face.
- **Gestures**: she waves when you come back to the computer, with one arm if she is sitting. Standing, she now and then
  bows, calls out, responds, or shows the way to the mouse pointer.
- **Animations page**: every walk (15 motion-captured styles and upstream's bouncy one), run, step, jump, sit
  pose (18), gesture, idle (55) and dance (17), and the hang, has a button that plays it on her. Those that don't suit a
  model can be turned off for that model.

Everywhere:

- Less CPU: the Hyprland integration no longer polls every millisecond, and the presenter only reads back, copies
  and uploads the part of the frame the avatar covers (one idle avatar went from ~2 cores to ~0.5).
- Less VRAM and RAM: custom VRM textures are compressed and get mipmaps, the bundled DLC avatars load only when
  picked, and decompressed shader data is capped (a VRM avatar went from ~650 to ~310 MB of VRAM and from ~1.3 GB
  to ~0.7 GB of RAM).
- **Steam Workshop**: if you own MateEngine on Steam, the models and mods you subscribed to show up in the avatar
  library and the mod list, read from Steam's download folder. Steam libraries are found through Steam's
  `libraryfolders.vdf`, so a library on another drive works; Steam doesn't need to be running. Flatpak and Snap
  Steam folders are checked too (untested).
  Removing a Workshop item in the app hides it (unsubscribe in Steam to delete it; picking its file in the import
  dialog brings it back). The library and the mod list rescan when opened, and have a Refresh button. Importing
  files by hand works as before.
- **AI chat**: the engine (LLMUnity, Ollama or ask) is a setting (Settings > AI > Chat engine) instead of a question
  every time. Buttons and commands under the input: Stop (or Esc), Retry, Undo, Clear, and `/help`, `/model`,
  `/engine`; Shift+Enter makes a new line. The Ollama chat says when Ollama can't be reached or a model is
  missing, turns "thinking" off for models that think, and honors `OLLAMA_HOST`. Settings > AI > Ollama parameters
  adds [request parameters](https://github.com/ollama/ollama/blob/main/docs/api.md) to the chat and the reactions, one
  per line (`keep_alive = 30m`, `num_ctx = 8192`, `temperature = 0.7`) or as JSON. The system prompt (Settings > AI)
  is kept per model: each avatar can play its own character. A model without a prompt of its own uses the shared one
  (`ZomeAI_prompt.txt`, the prompt from before); editing the prompt gives the current model its own.
- **Reactions written by Ollama** (Settings > AI > Reactions): with event-based messages on, the avatar's lines come
  from an Ollama model (Settings > AI > Reaction model; a small one is fast enough), in the character of the chat's
  system prompt:
  - when dragged (once per drag), dancing, napping, fed, or put down on a window (with the pose and the window's app
    and title); poses taken while still held wait until she is let go;
  - for cursor gestures in any pose, once the cursor has stayed on her for a moment: head pats, the cursor resting
    in front of her face, tickling her feet, holding hands, and pokes (a quick click on her head or body);
  - an idle line now and then (50% every 30 s, in any pose), with the time of day, pose and window;
  - with those, the app and title of the window you work in (the focused one), unless "Your window" is off in the
    Reaction settings;
  - a welcome back after 5 minutes without input (no idle lines meanwhile).

  Requests are rate-limited (one at a time, 3 s apart, cooldowns per kind); the preset line is shown when Ollama is
  busy, slow or off. The bubble shows beside her face, on the side and above or below where it fits on the monitor;
  a bubble replaced by a new one drifts away and fades. The timings and chances are in Settings > AI > Reaction
  settings, with how many of her last lines go with each request; after she mentions the time it is left out of the
  prompt for that many lines. A radial menu item pauses and resumes the reactions.
- **Settings menu**: the options of the old "Linux-specific settings" window are in Window Feature (those for the
  running session); the buttons linking to the upstream Linux port's issues and discussions are gone; the icon
  buttons have tooltips.
- **Voice packs** are switched one at a time: turning one on in the mod list turns the others off (they replace
  the same sounds).
- Fixes: Big Screen mode on a second monitor, the settings menu's side panels at the screen edge, dragging along
  screen edges, and a crash on exit.

## What comes from upstream x5.0

The version number, X5.0, names the upstream code this fork has caught up with: the `x5.0` branch of
[MateEngine](https://github.com/shinyflvre/Mate-Engine), its newest public code. Not everything in it was taken over.

Backported, some of it reworked for Wayland and for how she moves here:

- 30 idles, 4 dances, a sit pose and the bouncy walk.
- Pushing windows away (here floating ones only, on Hyprland).
- Hiding at a side edge of the screen, with its peeking animation.
- Hearts for head pats, and for stroking her face on the big screen.
- Fixes: a slowly loading model no longer replaces one picked after it, an empty settings file no longer breaks
  loading, and turns and jumps in the idles are not cut off.

Left out, at least for now:

- MMD models and dances (`.pmx`, `.vmd`), and the dance player's playback speed and seeking.
- Groq, OpenAI and Claude as chat providers, and the search in the mod list.
- The new icons and settings layout.
- Upstream's walking, a stroll in a random direction: "Move on her own" does more.

MateEngine 2, the current Steam version, is not open source, and nothing from it is in this repository or its releases.

## Installation

**Debian, Ubuntu**: download `mate-engine-hyprland_<version>_amd64.deb` from
[Releases](https://github.com/krappaU/Mate-Engine-Hyprland/releases) and install it with
`sudo apt install ./mate-engine-hyprland_<version>_amd64.deb`.

**Fedora, openSUSE**: download `mate-engine-hyprland-<version>.x86_64.rpm` and install it with
`sudo dnf install ./mate-engine-hyprland-<version>.x86_64.rpm` (openSUSE: `sudo zypper install`).

Both install to `/opt/mate-engine-hyprland` with a `mate-engine-hyprland` command and a "Mate Engine (Hyprland)"
launcher entry, and are removed like any other package.

**Any distribution**: download `MateEngineX-Hyprland_<version>.tar.gz`, unpack it and run `install.sh` from the
unpacked folder. It installs to `/opt/MateEngineX` and adds a `mateengine`
command and a "Mate Engine" launcher entry (`install.sh --uninstall` removes them).

**Arch Linux**: an AUR package (`mate-engine-hyprland-bin`) is prepared in [`packaging/aur`](packaging/aur). It
installs to `/opt/mate-engine-hyprland` with a `mate-engine-hyprland` command, next to the upstream `mateengine`
package if you have it. To build and install a package from your own checkout instead, see
[Building from source](#building-from-source).

### Requirements

- Hyprland for the native Wayland mode (tested with 0.57, Lua config). Any compositing X11 desktop works in X11 mode.
- Vulkan drivers.
- `gtk3 glib2 libayatana-appindicator libpulse dbus wayland libxkbcommon` and the X11 libraries the upstream port
  lists (`libx11 libxext libxrender libxdamage libxcursor libxrandr libxcomposite`).
- `pipewire-pulse` (or PulseAudio) for the dancing feature.

### Hyprland setup

None is needed in native mode: no window rules, no keybinds. If you had rules for the XWayland version (float, no
focus, special workspace, keep-on-top hooks, hitbox scripts), remove them. `launch.sh` adds one runtime rule that keeps
Unity's own (hidden) window out of sight.

### Options

`launch.sh` and the app read these environment variables:

| Variable | Default | |
|---|---|---|
| `MATEENGINE_BACKEND` | `auto` | `wayland` (native, Hyprland), `x11` (XWayland), or `auto`: native on Hyprland |
| `MATEENGINE_LAYER_FPS` | Unity's frame rate | cap the rate frames are sent to the compositor |
| `MATEENGINE_LAYER_DEBUG` | off | `1`: log input, presenter, window-sitting and reaction bubble decisions |
| `MATEENGINE_LAYER_FULL_READBACK` | off | `1`: read back whole frames (if part of a menu ever goes missing) |
| `MATEENGINE_SIT_POSE` | random | `0`-`22`: always use that window-sit animation |
| `MATEENGINE_WORKSHOP_DIR` | found through Steam | more Workshop folders (`<library>/steamapps/workshop/content/3625270`), `:`-separated |

More of them, for testing (forcing a walk, a jump, hanging, peeking or the bed), are in [AGENTS.md](AGENTS.md).

Native mode renders with Vulkan; `launch.sh` passes `-force-vulkan` (pass `-force-glcore` to use OpenGL instead).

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
to `/opt/mate-engine-hyprland`, in place of `mate-engine-hyprland-bin`. Steps 1 and 2 come first; set `UNITY_EDITOR` if
the editor is somewhere else.

```bash
cd packaging/aur && makepkg -fsi -p PKGBUILD.local
```

`Plugins/WaylandLayer/test` has a standalone test program for the plugin (`make -C Plugins/WaylandLayer test`).

## Known issues

- Floating windows are assumed to have a hyprbars title bar when the plugin is loaded (a per-window `no_bar` rule
  can't be queried), so the avatar sits ~20 px too high on floating windows without one. Give those windows the tag
  `nobar` with a window rule and turn on "No title bar on 'nobar' windows" (Settings > Window Feature).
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
