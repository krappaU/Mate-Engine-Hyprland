#!/bin/bash
#
# Starts the player as a native Wayland client. (X11 is not supported anymore.)
#
# The player renders into its own window. On Hyprland the app keeps that floating in the hidden special workspace
# "special:mateengine"; what you see and click is a wlr-layer-shell surface owned by the MEWayland plugin: overlay
# layer when "always on top" is on, bottom layer when it is off. Its input region follows the model's pixels, so the
# space around the model is click-through. No window rules are needed.

dir="$(dirname "$(realpath "${BASH_SOURCE[0]}")")"
binary="$dir/MateEngineX.$(uname -m)"

if [[ -z "$WAYLAND_DISPLAY" ]]; then
  message="MateEngine runs on Wayland only, and this is not a Wayland session (WAYLAND_DISPLAY is not set). The last version that ran on X11 is 5.0.0-hyprland5."
  echo "$message" >&2
  command -v notify-send >/dev/null 2>&1 && notify-send "MateEngine" "$message"
  exit 1
fi

export SDL_VIDEODRIVER=wayland
export GDK_BACKEND=wayland
# only matters with -force-glcore: SDL otherwise picks an EGL config without alpha
export SDL_VIDEO_EGL_ALLOW_TRANSPARENCY=1
# Unity's Wayland backend crashes when a monitor comes back after being unplugged (or dropping off in deep
# sleep). This library hides monitor removals from it; see Plugins/WaylandLayer/mepreload.c.
preload="$dir/MateEngineX_Data/Plugins/libMEPreload.so"
[[ -f "$preload" ]] && export LD_PRELOAD="$preload${LD_PRELOAD:+:$LD_PRELOAD}"

# Let Unity's window open directly in the hidden workspace, unfocused, so it never flashes on screen.
# (The app moves it there by itself too; this only avoids the first frame on the current workspace.)
# The avatar's layer surfaces get no open/close animation: she appears and disappears with her workspace at once,
# and the part on another monitor doesn't fade in while she is dragged across.
if [[ -n "$HYPRLAND_INSTANCE_SIGNATURE" ]] && command -v hyprctl >/dev/null 2>&1; then
  if hyprctl systeminfo 2>/dev/null | grep -q "configProvider: lua"; then
    hyprctl eval 'hl.window_rule({ name = "mateengine-native", match = { title = "^(MateEngineX)$", xwayland = false }, float = true, workspace = "special:mateengine silent", no_initial_focus = true, no_focus = true, no_anim = true })' >/dev/null
    hyprctl eval 'hl.layer_rule({ name = "mateengine-layer", match = { namespace = "^(mateengine)$" }, no_anim = true })' >/dev/null
  else
    hyprctl keyword windowrule "float, workspace special:mateengine silent, noinitialfocus, nofocus, noanim, title:^(MateEngineX)\$, xwayland:0" >/dev/null
    hyprctl keyword layerrule "noanim, ^(mateengine)\$" >/dev/null
  fi
fi

# Vulkan by default: OpenGL looks different, and some shaders exceed its texture limits. The presenter copies
# Unity's back buffer, so any API works; keep one the caller asked for.
graphics=(-force-vulkan)
for arg in "$@"; do
  case "$arg" in
    -force-glcore*|-force-vulkan|-force-gles*|-force-opengl) graphics=() ;;
  esac
done

# Outside Hyprland there is no hidden place for Unity's window: with this there is none (see mepreload.c). Vulkan only.
if [[ -z "$HYPRLAND_INSTANCE_SIGNATURE" && " $* " != *" -force-gl"* && " $* " != *" -force-opengl"* ]]; then
  export MATEENGINE_WINDOWLESS="${MATEENGINE_WINDOWLESS:-1}"
  [[ "$MATEENGINE_WINDOWLESS" = 1 ]] && export SDL_VIDEO_WAYLAND_PREFER_LIBDECOR=1
else
  unset MATEENGINE_WINDOWLESS
fi

echo "\`\`\`"
"$binary" -force-wayland "${graphics[@]}" "$@" | grep -v "\[Vulkan init\] extensions: "
status=${PIPESTATUS[0]}
echo "\`\`\`"
exit "$status"
