# Notes for AI coding agents

Guidance for AI assistants (and humans) working on this repository. See [README.md](README.md) for what the project
is.

## Project in one paragraph

A Unity 6000.2.6f2 desktop pet (fork of the unofficial MateEngine Linux port), Linux only, Wayland only (made for
Hyprland; KDE Plasma 6, Cinnamon and niri are supported too, COSMIC and Wayfire run without knowing about windows, GNOME can't). It is a
native Wayland client: Unity renders into its own window, which is kept in a hidden special workspace (outside Hyprland it has none), and a
C plugin shows the frames on a wlr-layer-shell surface. X11 support was removed after 5.0.0-hyprland5.

## Where things are

| Path | What |
|---|---|
| `Plugins/WaylandLayer/` | `libMEWayland.so`: layer-shell presenter, input, screencopy (C, libwayland-client). `libMEPreload.so` (`mepreload.c`): preloaded by `launch.sh`, works around a crash in Unity's Wayland backend, and outside Hyprland keeps Unity from making a window. `make`, `make test`, `make install` (copies stripped builds to `Assets/Plugins/x86_64/`). |
| `Assets/MATE ENGINE - Scripts/APIs/Wayland/` | Unity side of the presenter: `WaylandLayerHost` (capture, readback, surface state), `LayerInput` and the `MEInput` facade (use it instead of `UnityEngine.Input`), `MEWayland` (P/Invoke), screencopy and portal screenshots. |
| `Assets/MATE ENGINE - Scripts/APIs/Hyprland/` | hyprctl socket integration: windows, workspaces, layers, events (`HyprlandManager`, `HyprlandDispatcher`, `HyprlandEventReader`). |
| `Assets/MATE ENGINE - Scripts/APIs/WindowManager.cs` | Window management facade: her own surface through `WaylandLayerHost`; other windows, the pointer and workspaces through an `IWindowManagerImplementation`: `HyprlandManager`, `KWinManager`, `CinnamonManager` or `NiriManager`. Works without one, for her surface only. |
| `Assets/MATE ENGINE - Scripts/APIs/DesktopWindowManager.cs` | Everything a desktop that can list its windows needs (stacking, visibility, workspaces per monitor, screen bottoms, docks); a new desktop is a subclass that calls `Publish` and, if it can, `SetPointer`. |
| `APIs/ScriptedWindowManager.cs`, `KWinManager.cs`, `CinnamonManager.cs`, `Assets/Resources/KWinScript.txt`, `CinnamonScript.txt` | KDE and Cinnamon: a script runs inside the desktop, reports over D-Bus (`org.mateengine.Desktop`) and long-polls (`Next`) for what to do; the subclasses only load it (KWin's scripting, `org.Cinnamon.Eval`). Its name has the process id in it: "More avatars" runs several processes, each with its own script. `KWinScreenshot.cs`: the ambient light's colours. |
| `APIs/NiriManager.cs` | niri: its socket's event stream. |
| `Assets/MATE ENGINE - Scripts/AvatarHandlers/AvatarWindowHandler.cs` | Sitting on windows, per-pose seat rules, switching the sit pose, the occluder that hides what's behind the window. `AvatarWindowHandler.Moves.cs` (same class): walking along what she sits on, jumping (or floating) to another seat or a monitor's bottom by herself; `AvatarAutoMove` decides when and where. `AvatarWindowHandler.Bed.cs`: her bed (the macaron, the Sitting state) floating somewhere with her. `AvatarWindowHandler.Ground.cs`: her soles kept on the edge she stands on, whatever the idle or gesture. `AvatarWindowHandler.Spawn.cs`: where she starts (standing on the bottom of the screen, in the middle). `AvatarWindowHandler.Preview.cs`: the Animations page's previews. `AvatarWindowHandler.Stand.cs`: put down standing near an edge, she steps onto it (and stays on a window that moves). `AvatarWindowHandler.Push.cs`: pushing away a floating window dropped over her. `AvatarWindowHandler.Lean.cs`: leaning on a window's side. `AvatarWindowHandler.Fall.cs`: falling when nothing holds her; `.Catch.cs`: jumping at the cursor and hanging from it; `.Stalk.cs`: looking up at it and crouching before that; `.Leap.cs`: leaping from her seat; `.Follow.cs`: running after a dragged window; `.Squeeze.cs`: braced between two windows; `.Dance.cs`: standing up for a dance. `.Props.cs` and `SitProps.cs`: what she holds in some sit poses (a keyboard, a drink). `.Eat.cs`: eating and drinking what is brought to her mouth. Radial menu items added at runtime: `Settings/RadialMenuItems.cs`. |
| `Assets/MATE ENGINE - Scripts/VRMLoader/` | Loading VRM/DLC avatars, texture optimization, the avatar library. |
| `Assets/MATE ENGINE - Scripts/Tools/SteamWorkshop.cs` | Finds Steam Workshop downloads (app 3625270) through `libraryfolders.vdf`, no Steam API; the library (`AvatarLibraryMenu`), `MEModHandler` and the dance player list them. Steam owns those files: hide, never delete. |
| `Assets/MATE ENGINE - Scripts/MMD/` | Upstream's MMD support (x5.0): `Pmx*` build an avatar from a `.pmx` (`VRMLoader.LoadPmx`), `Vmd*` play a `.vmd` in the dance player. Ours: `MmdWorkshop` (which files are MMD, songs from the mods and the Workshop), `MmdEncoding` (Shift-JIS from a table in `Resources/MmdShiftJis.bytes`: the Linux player has no code page 932, the editor does, so test in a player build), file names without regard to case in `PmxTextures`, `PmxRig.StandsFor`. |
| `Assets/MATE ENGINE - Scripts/AI/` | AI chat and reactions: the chat engine setting (`ChatEngineSelector`), chat commands and buttons, reactions written by the chat's engine (`AIReactions`, used by `AvatarHandlers/AvatarRandomMessages.cs`; none while the engine is "ask"; `BuiltInAI` starts LLMUnity for them, whose objects are in the chat panel, and shares its one slot with the chat), cursor gestures, bubble placement, the reaction settings page and radial menu item. The system prompt is per model (`AIPrompt`: in the settings, `ZomeAI_prompt.txt` for models without one, which starts as the template in `AIPrompt`; the scene's prompt is not used; `{name}` is the avatar's name); read it through `AIPrompt.Current`. Reactions go into the history of the chat with a role of their own (`Ollama.ReactionRole`, `LLMCharacter.ReactionRole`; the model gets them with the user's next message), and the last chat lines into the reactions (`RecentTalk`). A changed prompt leaves a mark in the history (`PromptRole`): what is before it isn't sent anymore. The Ollama client is in `Assets/ollama-unity/`. |
| `Assets/MATE ENGINE - Scripts/Settings/SettingsMenuOrder.cs`, `SettingsMenuTidy.cs`, `SettingsMenuLayout.cs` | The settings menu. `SettingsMenuOrder`: which section each row is in, in what order, and the distances: it lays the whole menu out at runtime, so positions in the scene don't matter, and a new row has to be named there. `SettingsMenuTidy` adds the rows the scene doesn't have (copies of existing ones), tooltips, and removes upstream's buttons. |
| `launch.sh`, `install.sh`, `build.sh` | Launcher (native Wayland, Hyprland's runtime rules), installer for release archives, CLI build. |
| `Assets/Editor/CliBuilder.cs`, `PostBuildCopy.cs` | Batch build entry point; copies `launch.sh`/`install.sh` next to the build. |
| `Tools/steam-clips.py` | For owners of the Steam version: writes its window animations from their own copy to `Assets/Private` (see below; README "If you own the Steam version"). The script is ours and public, what it writes never is. |
| `docs/images/` | The README's pictures: taken in a nested Hyprland with a build without the private clips, bundled avatars only. |
| `packaging/`, `.github/workflows/` | Releases: `release.yml` (run by hand with a version) builds the player with GameCI and creates the release, `build-packages.sh` makes the .deb and .rpm from the archive, `aur/` has the PKGBUILD, `nix/` the Nix package (published as the branch `nix`). Release steps in `packaging/README.md`. |

## Building

```bash
make -C Plugins/WaylandLayer install          # only after changing the plugin; the stripped .so is committed
~/Unity/Hub/Editor/6000.2.6f2/Editor/Unity -batchmode -quit -nographics -projectPath "$PWD" \
    -executeMethod CliBuilder.Build --output /some/dir/outside/the/repo/MateEngineX.x86_64 -logFile build.log
```

- A batch build takes ~5 minutes (much longer after shader changes). It fails if the Unity editor has the project
  open, and the user may be building or running the app themselves: check for running `Unity` processes first.
- Build outside the repository: `PostBuildCopy` writes `launch.sh` and `install.sh` next to the executable.
- The file dialog plugin (`libStandaloneFileBrowser.so`) is not committed; see README "Building from source". Without
  it the build works but the VRM import dialog does not.
- There are no unit tests. Errors show up as `error CS` lines in the build log; the reliable check is running the app.

## Testing on Hyprland: never on the user's live session

The user works on the same machine. Never dispatch, change focus, switch workspaces, move windows or take
screenshots on their real Hyprland session. Read-only queries (`hyprctl -j clients/monitors/layers/getoption`) are
fine.

Test in a nested Hyprland instead:

1. Write a minimal config in a scratch directory (outputs, `input.follow_mouse`, animations off). Before starting it,
   add a runtime rule to the user's session that sends the nested window (class `aquamarine`) to a hidden special
   workspace, unfocused (agree on this with the user).
2. Start `Hyprland -c <config>` with `HYPRLAND_NO_SD_VARS=1`, then `hyprctl output create headless <NAME>` (on the
   nested instance) for outputs to test on.
3. Point every command at the nested instance: `HYPRLAND_INSTANCE_SIGNATURE` and `WAYLAND_DISPLAY` set to its values,
   checked before each command. Unset `DISPLAY`.
4. Run the app with an isolated profile: private `XDG_CONFIG_HOME`, `XDG_DATA_HOME`, `XDG_CACHE_HOME`,
   `XDG_RUNTIME_DIR` (keep the path short: Unix socket paths are limited to 108 bytes) and D-Bus session
   (`dbus-run-session`), and no PulseAudio/PipeWire, so the user's settings, tray and audio stay untouched.
5. Check behavior with `hyprctl -j clients/layers/monitors` and `grim -o <output>` on the nested instance. Drive input
   with a small wlr-virtual-pointer / virtual-keyboard client.
6. Clean up: kill the app and the nested Hyprland by verified PID (check the command line first; the user may run
   their own MateEngineX), never by name. The private D-Bus session can activate real services (gvfs, portals, the
   accessibility bus; the GTK file dialog even started a Nextcloud client through cloud providers): find leftovers by
   the isolated `XDG_CONFIG_HOME` in `/proc/<pid>/environ` and stop those.
7. Never run GUI test programs (e.g. the file dialog plugin's `build/main`) outside the nested environment: they
   open windows on the user's desktop.

### Other desktops

In Docker, never on the user's desktop: an Arch image with the compositor, the render node passed in, `--network none`. `kwin_wayland
--virtual`; `wayfire` with `WLR_BACKENDS=headless`; niri and `cosmic-comp` nested in a headless sway; `cinnamon --wayland --nested` in Xvfb,
with a `dbus-daemon` as system bus. Remove the file capabilities (`setcap -r`) of `kwin_wayland`, `sway` and the others, or they don't start.
Look at a real panel too (plasmashell): a window that shows nothing can still have a taskbar button. In COSMIC's nested mode the first
movement of a new virtual pointer is lost: move twice before a click.

## Useful environment variables

`MATEENGINE_LAYER_DEBUG=1` (input, presenter, sitting and reaction bubble logs; frames the partial readback cut off), `MATEENGINE_LAYER_FPS`, `MATEENGINE_LAYER_FULL_READBACK=1`,
`MATEENGINE_SIT_POSE=<index>`, `MATEENGINE_REACTIONS_FAST=1` (AI reactions: idle lines every ~6 s, away after 15 s),
`MATEENGINE_AUTOMOVE_FAST=1` ("Move on her own": a pose change or a trip every ~10 s; an idle gesture every 10-20 s), `MATEENGINE_WORKSHOP_DIR=<dir>[:<dir>]`, `MATEENGINE_PRELOAD_DEBUG=1` (what `libMEPreload.so` hides from Unity, in the log), `MATEENGINE_WINDOWLESS=0` (outside Hyprland: Unity gets its window), `MATEENGINE_LAYER_PLACEMENT=0|1|2` (`MEW_PLACE_*` in `mewayland.h`), `MATEENGINE_WALK=<part of a clip name>` (always
that clip of the Walk blend tree, and its gait, on trips along an edge: e.g. `feminine`, `Run_`, `Back_`, `Step`), `MATEENGINE_JUMP=<name>` (always that jump, e.g. `short`), `MATEENGINE_HANG=1` (she goes to hang under a top bar whenever there is one), `MATEENGINE_PEEK=1` (she goes to peek from a screen's side edge whenever she can), `MATEENGINE_LEAN=1` (she goes to lean on a window's side whenever there is one), `MATEENGINE_FOLLOW=1` (she follows every window dragged past her), `MATEENGINE_CATCH=1` (she jumps at the cursor whenever it is moved about above her), `MATEENGINE_PRIVATE_CLIPS=0` (as in a build without the private clips), `MATEENGINE_JUMP=leap` (always the leap), `MATEENGINE_BED=1` (every move is lying down on her bed or floating on with it). Per-process VRAM is in
`/proc/<pid>/fdinfo/*` (`drm-memory-vram`, amdgpu); RAM in `/proc/<pid>/smaps_rollup` (`Pss`).

## Things that bite

- Call Unity APIs only on the main thread. `HyprlandManager`'s loop and event handlers run on worker threads: use the
  thread-safe setters of `WaylandLayerHost`, and Newtonsoft (not `JsonUtility`) for JSON there.
- Hyprland 0.57 gives special workspaces no `id` in `hyprctl -j` output and sends their name in place of the id in
  `movewindowv2`: compare workspaces by name.
- `hyprctl` reports a window's client area; its border and hyprbars title bar are above it.
- On Hyprland layer surfaces show only on their own output: the plugin keeps one per output the avatar overlaps. How her surface moves
  differs by compositor (`mew_set_placement`): KWin and Muffin show it beyond its output, so one is enough. Smithay (niri, COSMIC) and
  Wayfire tell the pointer's position relative to where a surface was when the button went down, so dragging a moving surface flings her off
  the screen: there a see-through surface covers the output, and she is a subsurface of it.
- Outside Hyprland Unity has no window: `libMEPreload.so` answers its lookups of libdecor's functions with stand-ins and gives it a Vulkan
  surface without a window. An empty window is not enough, Plasma and Cinnamon show a taskbar button for it. Vulkan only. Mesa 25.2 (Ubuntu
  24.04, Mint 22) offers no sRGB formats for such a surface, and Unity then draws nothing without an error: it adds them. Test on Ubuntu's
  Mesa too, not only on Arch's. Unity makes no window without `libGL.so.1`, also with Vulkan (it crashes then): the packages depend on it.
- Cinnamon draws its panels itself: they are no windows, the script reports them as docks. A window being closed stays in
  `get_window_actors()` until its animation ends, without a signal then; "Show desktop" doesn't minimize (`showing_on_its_workspace`).
  Workspaces have no id, so the script puts a key on them that outlives it. Nothing tells about pointer movement: it is polled.
- niri: a window being dragged has no workspace and no position, and gets both back when dropped (`DroppedAt`, what starts a push there).
  26.04 gives no position for tiled windows, later versions only for those in view. Windows can only be moved by a distance (a position
  would count from the space bars leave, which it doesn't tell). A monitor that moves or changes its scale sends no event: monitors come
  from the presenter (`WaylandLayerHost.OutputsChanged`).
- Tmds.DBus crashes the player on a proxy method that returns a tuple, `Task<(bool, string)>`: use `Task`, or one value.
- Cinnamon and niri give her the keyboard when she is clicked and leave it there: without a text field in use she lets it go after 0.5 s
  (`UpdateSurfaceModes`).
- KWin gives a layer surface the keyboard as soon as it may have it, and leaves it there: she asks only while a text field is focused, and the
  script activates the window that had it before (`refocus`).
- The avatar's Unity window is 1536x1024 (by default); UI must fit inside it, or it gets cut off. `APIs/WindowRoom.cs`
  grows it upwards (bottom in place, camera and canvases compensated so nothing zooms) for a tall avatar or an open
  menu that doesn't fit on screen, and downwards (`WindowRoom.Below`) when a menu finds no room above, as while she
  hangs: don't size the window, the camera's ortho size or CanvasScaler references elsewhere without it in mind, and
  don't take the window's bottom for a fixed point. The window size setting (Normal, Big, Small) is a zoom.
- Scene and prefab YAML can be edited by hand (fileID/guid references), carefully; keep `.meta` files with moved assets.
- The avatars' animator controller is `AvatarAnimatorControllerV2 1.controller` (the scene's VRM loader uses it). Its Walk and jump states come from `Assets/Editor/AddMoveStates.cs`
  (`-executeMethod AddMoveStates.Run`; running it again changes nothing): Walk is a blend tree of the `Walk_*` clips
  in `Assets/MATE ENGINE - Animations/Walks`, one per `WalkIndex`, in the order of their names; each jump (`JumpKinds`)
  is `<name>Start`, `<name>Air` and `<name>Land` playing the clips in `Animations/Jumps`. It also adds Idle -> WindowSit on `isWindowSit` (WindowSit was only
  reached from Drag): she sits down where she walked to. And it writes `Assets/Resources/AnimationCatalog.json`, which
  clip each index of the walk, sit pose and idle blend trees plays, and the jumps with their timings: the Animations
  settings page (`AnimationPrefs`, `Settings/AnimationSettingsMenu.cs`) turns clips off per model by name. Run it after
  changing those blend trees or the jump clips.
- The walks, runs, steps to the side, walking backwards (all in the Walk blend tree; `AvatarWindowHandler.Gait`, picked
  by distance in `PickGait`) and the gestures (the Gesture state, mirrored to point at the mouse pointer; while she
  sits, a wave plays on the "Gesture Layer", masked to her right arm by `RightArmMask.mask`, faded in and out by
  `AvatarWindowHandler.Gestures.cs`) are converted from the Bandai Namco Research Motion Dataset 1 (CC BY-NC 4.0:
  non-commercial, credited in `NOTICE.txt`, keep it that way) by `Assets/Editor/BvhWalks.cs`. The BVH files are not in
  the repository: clone the dataset, then `-executeMethod BvhWalks.Run -bvhDir <dataset-1>/data [-contents walk,run,...]
  [-styles feminine,happy,...]` and `AddMoveStates.Run` if the set of clips changed. Clips keep their GUIDs when
  converted again. A loop with a high loop cost (in the log; above ~1) jerks at its seam: leave it out.
- `AddMoveStates` also adds the upstream sit poses, idles and dances the controller didn't use to its blend trees
  (`SitExtras`, `IdleExtras`, `IdleExtrasX5`, `DanceExtras`; upstream X5's `PET_IDLE_16`-`21` are `PET_IDLE_X5_*` here,
  because `ME_02` has other clips of those names and everything goes by clip name), except the ones that are broken on every model (`SitDropped`, taken out again if a tree has them;
  the poses after them move up one index); the pose and idle counts come from the catalog, not the scene's `totalWindowSitAnimations` and
  `totalIdleAnimations`. Every sit pose needs a seat rule in `AvatarWindowHandler.BuildSeatRules` (what rests on the
  edge), or it keeps the seat of the pose before it; `MATEENGINE_SIT_POSE=<index>` with `MATEENGINE_LAYER_DEBUG=1`
  logs how far each body part is below the edge.
- `PET_SIT_SMOOTHIE_01` (POSE 9 on the Animations page) is no pose she takes by herself: use `SitPosesOn` to pick one. She goes into it
  when a drink from the food menu (middle click) is brought to her mouth while she sits (`TakeDrink`). A pose switch started in
  `LateUpdate` needs `StepFrame` one frame later than one started in `Update`, or it goes on to a random pose.
- Eating (`AvatarWindowHandler.Eat.cs`, `EatMotion.cs`): there are no clips for it, upstream has none either. Her arm is moved by code in
  `LateUpdate`, after the head tracking, the pose blend and the keyboard's placing (which reads her fingertips), before the cloth. All
  directions are measured on the model (bind poses, finger bones, the mouth from what the "A" expression moves), so test changes on several
  VRMs. She only eats in the Idle and WindowSit states, upright, with an arm she doesn't lean on. `AvatarFoodController.Feeding` keeps head
  pats and hand holding quiet meanwhile. The base layer's Eat and Drink states are upstream's, empty, and unused.
- Idles: `AvatarAnimatorController.UpdateIdleSwitch` goes through the ones that are on in a random order, each from its
  start (the blend tree's clips share one normalized time), with `AvatarWindowHandler.BlendFromPose` in between: never
  lerp `IdleIndex`, that plays every clip on the way. A clip that shouldn't be cut off in the middle (a full turn, a
  jump) needs its range in `AnimationPrefs.Performance`; idle gestures and trips wait for it too. `MATEENGINE_IDLE=<part
  of a clip name>` plays only those, in order.
- Upstream's `AvatarAnimatorControllerV3.controller` has the same GUID as our `AvatarAnimatorControllerV2 1.controller`:
  don't copy it in; add clips through `AddMoveStates`.
- The jump clips are KayKit Character Animations' jump (Jump_Start, Jump_Idle, Jump_Land) and its two whole jumps cut
  at take-off and touch-down (JumpShort_*, JumpLong_*) (CC0, Kay Lousberg), imported by `Assets/Editor/KayKitJumps.cs`
  (`-executeMethod KayKitJumps.Run -fbx <pack>/Animations/fbx/Rig_Medium/Rig_Medium_MovementBasic.fbx`; the pack is not
  in the repository), arms lowered. Their height is in the pose (root height baked) except in the whole jumps' air
  part, so the window carries her along the arc only between take-off and landing (phases 40-43 in
  `AvatarWindowHandler.Moves.cs`); the whole jumps' air plays faster or slower (`JumpAirSpeed`) to last the flight.
- Hanging (`AvatarWindowHandler.Hang.cs`): under a bar along the top of a monitor (`WindowManager.GetTopBars`; on
  Hyprland the layers there, which the window list leaves out), by herself or when put down just under one. The clip
  is Mesh2Motion's ledge hang (CC0), converted by `Assets/Editor/GlbClips.cs` (it reads meshopt-compressed GLB): get
  `ledge-hang.glb` from github.com/Mesh2Motion/mesh2motion-app (static/assets/human/animations), then
  `-executeMethod GlbClips.Run -glbDir <its folder>` and `AddMoveStates.Run`. The window keeps her palms on the bar's
  edge while the clip plays.
  Only bars that reserve space count (`HyprlandManager._TopBars`): an auto-hiding one's layer keeps its size while it is
  hidden, so Hyprland can't tell whether it shows. Upside down (phases 51-53) she jumps out of the screen, turns over out of
  sight and comes down to her hips, as in the Steam version. The radial menu's pose item switches between the two
  (`SwitchHangPose`; back to her hands: phases 54-55).
  A bar that floats a little under the screen's top: Hyprland only tells its layer, which includes the margin, so the plugin
  finds the bar's upper edge in a capture of it (`top_edge` in `mewayland.c`), and her legs show in the strip over it.
- Hiding at a side edge (`AvatarHideHandler`): the Hide Left and Hide Right states play one clip of upstream's (x5.0),
  `PET_HIDE_SHOW_LOOP_RIGHT`, mirrored for the left (`AddMoveStates`); don't add its left twin (20 MB of the same
  curves). Her hands move in it: the point of hers kept on the edge is fixed once she is in the pose, so the window
  stays still. Don't follow the live hand bones there.
- Pushing windows (`AvatarWindowHandler.Push.cs`, on Hyprland, KDE, Cinnamon and niri, setting `pushWindows`): upstream's
  peek and push clips (x5.0) and distances. Only niri tells when a drag ends; elsewhere it is inferred from the
  window list (a floating window of the same size that moves with the pointer, then stays put for 0.4 s). It moves the
  user's windows, so keep the checks: floating only, on the workspace shown, and only while the window is where she last
  put it. The clips' states come from `AddMoveStates.AddPushStates`.
- Leaning (`AvatarWindowHandler.Lean.cs`) plays two clips of the Steam version (`PET_WINDOW_LEAN`, `PET_WINDOW_STUMBLE`),
  which its author doesn't allow publishing. They live in `Assets/Private/Resources/PrivateClips`, which git ignores:
  **never commit, attach or release anything from `Assets/Private`**, or a build made with it (`PostBuildCopy` puts
  `PRIVATE_CLIPS_DO_NOT_PUBLISH` next to such a build, and `build-packages.sh` refuses it). The controller only knows empty
  placeholder clips (`Animations/Slots/SLOT_*`, from `AddMoveStates.AddLeanStates`); `PrivateClips.FillSlots` puts `PET_*` of
  the same name in their place when a model loads, with an `AnimatorOverrideController`. Those can't be nested: make
  another one with `PrivateClips.Override`. She also leans when a window's side comes to her: `WatchLeanWindows` notes the
  sides that moved or appeared, `LeanOnMoved` waits until they stay put (further than ~90 px she walks there). Without the clips the feature and its setting aren't there: test both builds.
- Falling (`AvatarWindowHandler.Fall.cs`) is a trip (phases 70-71). Whatever takes her surface away calls `BeginFall`, or `LoseGround`
  during a trip: don't end a trip with `EndTrip(false)` when its window is gone, or she hovers. A closed window is noticed
  first in `FollowSnapped` (the window list is refreshed 15 times a second). Without the private clips she falls with the jump's
  air clip and lands on her feet; leaping, squeezing and hanging upside down (`Window Jump/Hop`, `Window Brace`, `Screen Hang`,
  states from `AddMoveStates.AddDesktopStates`) aren't there then.
- She falls whenever nothing holds her (`UpdateAirborne`), so something new that keeps her in the air must be a trip or be named in
  `InTheAir`, or she drops out of it.
- The cursor (`AvatarWindowHandler.Catch.cs`, trip phases 89-92) is read with `WindowManager.GetDesktopPointer`: her surface's own
  pointer events are off while it moves along with the pointer. Her hands stay below the tip, so clicks go to what is under it.
- Squeezing scales her model's `localScale` in `LateUpdate` and takes it back at the start of the next `Update`
  (`RestoreScale`), so nothing that measures her sees it.
- The mod list (`MEModHandler`) has an empty slot per mod; its card exists only near the visible part. Change a mod's state with
  `SetMod`, not through its toggle, which may not exist.
- Her window and the camera change size a frame apart (`WindowRoom`), so what is measured on her in that frame is off:
  skip it (`SizeDiffers`), don't act on it. Her place on screen comes from `DrawnWindowRect`, which allows for that.
- `Walk_Bouncy` is upstream's walk (x5.0's `Happi Walk L`, turned to face forward). It is made in place, with no speed of its
  own: such clips need theirs in `AvatarWindowHandler.InPlaceSpeeds` (the log's "the foot on the ground" tells it).
- `.me` avatars and mods are made on Windows: their shaders have code for Direct3D only. Such a shader is magenta here, or counts as
  supported because of its fallback (`Unlit/Texture`: flat, no transparency, no shadow). `BundleShaders` gives their materials the app's
  shader of the same name, so those must be in the build: `m_AlwaysIncludedShaders` in `GraphicsSettings.asset`. That compiles every
  variant: never add `lilToonMulti*` there (hundreds of billions, Unity runs out of memory). A grey face can be the avatar's own
  setting (lilToon's rim shade), which the fallback didn't show.
- Hearts (`AvatarHeartEffects`, upstream's, made at runtime instead of in the scene; pictures and sounds in
  `Resources/MateEngineHearts`): head pats and, on the big screen, stroking her face with the button held. They replace
  the scene's particle objects for the head regions and follow the particles setting.
- Clothes (VRM 0 spring bones): `SpringBoneRelease` (in the VRM package) frees a skirt strip that got caught on the wrong side of
  a leg's collider, which the solver never does by itself: fast for half a second after her body or legs moved quickly, or the skirt
  floats down for a second or two when she is dropped, and gently otherwise, or a strip without a good place shakes in a still pose.
  `AvatarGravityController` gives cloth on raised arms some weight, or a shoulder cape stands up like wings while she hangs, and
  skirts a least damping (VRoid's swing for a second without it). Don't give skirts weight: one without colliders hangs through her
  legs when she sits.
- `IKFix` pins the feet to the animation's IK goals in practically every state (the Eat Layer's IK pass rests in a
  state named "Idle", which it checks). Clips without IK goal curves (the converted walks, anything made by script)
  have their goals at the body's center: the legs fold up. It skips the Walk and Gesture states; do the same for new
  such states.
- MMD models: the hips are an object of our making without any mesh on it, and the legs' mesh often hangs on copies of
  the leg bones (`足D`...) that get their pose only at the end of the frame (`PmxRig`, order 22500). What measures her
  mesh asks `PmxRig.AvatarBone` which bone a mesh bone stands for.
- The menus' font falls back on the fonts in `MATE ENGINE - Fonts/Asia Fonts`, then on a Japanese font of the system's
  (`Tools/FontFallback.cs`). A TextMeshPro label whose line is taller than it stays empty, so the fallbacks get the line
  metrics of the menus' font there: do the same for any font added.
- The dance player's rows fade by their height in the window (`FadeByScreenOrWorld.shader`): `Settings/ListEdgeFade.cs`
  keeps that on the list. The chat bubbles' materials use the same shader with fixed heights. Those count from the top
  on Vulkan (the projection is flipped there); `_FadeFromBottom` makes them count from the bottom everywhere.
- Dances start from standing: `AvatarWindowHandler.Dance.cs` gets her off her seat, bar or bed first. The Custom Dance
  state's time is the `customDanceTime` parameter (the player's clock: speed, seeking); an MMD dance is applied over it
  in `VmdPlayback`, only while that state shows.
- `AvatarGravityController` pushes the hair against window movement (meant for dragging); it ignores the window
  while she walks (`AvatarWindowHandler.Walking`).
- Unity's own Wayland backend (SDL inside `UnityPlayer.so`) frees a monitor's record when its `wl_output` goes away
  but keeps it in its output list, and crashes when another `wl_output` appears (monitors that drop off in deep
  sleep and come back). `launch.sh` preloads `libMEPreload.so`, which hides `wl_output` removals from it; run the
  player through `launch.sh`. To test: `hyprctl output remove` a headless output of the nested instance, wait a
  minute, create it again (the player without the fix crashed then).
- A Wayland protocol error ends the plugin's whole connection (Hyprland sends one for a screen capture of a monitor
  that just went away). `WaylandLayerHost` connects again and makes a new surface; it only stops, and the app falls
  back to Unity's own window, when that keeps failing.

## Version

The project was `Mate-Engine-Hyprland` until release 5 (`5.0.0-hyprland5`); the packages from 6 on (`5.0.0-wayland6`) replace the
`mate-engine-hyprland` ones and keep that command. What is named after Hyprland in the code (`APIs/Hyprland`, settings like
`allowHyprlandMonitorSitting`) is about Hyprland or in people's settings files: leave it.

`bundleVersion` (`X5.0`, shown in the app) and the first part of release versions (`5.0.0-wayland6`) name the upstream
version the fork has caught up with; see `packaging/README.md`. What was backported and what was left out is listed in
the README: keep that list up to date. `packaging/aur/PKGBUILD`, `.SRCINFO` and `packaging/nix/package.nix` name the last
published release (they have its checksum): change them only after a release.

## Commits

- Small, focused commits with messages that say why. The user decides when to commit, push or publish anything.
- Don't commit what Unity regenerates: lilToon's `Shader/*.shader` and `Editor/CurrentRP.txt`,
  `ProjectSettings/QualitySettings.asset` churn, `addressables_content_state.bin`, `Library/`, build output in the
  repo root.
- Rebuild and commit `Assets/Plugins/x86_64/libMEWayland.so` and `libMEPreload.so` (via `make install`) whenever
  `mewayland.c` or `mepreload.c` changes.
- Commits written with an AI assistant carry a `Co-Authored-By:` trailer naming it.
