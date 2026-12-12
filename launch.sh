#!/bin/bash
#
# MATEENGINE_BACKEND=auto (default) | wayland | x11
#   auto: native Wayland on Hyprland, X11 (XWayland) everywhere else.
#
# Native Wayland (Hyprland): the player renders into its own window, which the app keeps floating in the hidden
# special workspace "special:mateengine". What you see and click is a wlr-layer-shell surface owned by the
# MEWayland plugin: overlay layer when "always on top" is on, bottom layer when it is off. Its input region
# follows the model's pixels, so the space around the model is click-through. No window rules are needed.

dir="$(dirname "$(realpath "${BASH_SOURCE[0]}")")"
binary="$dir/MateEngineX.$(uname -m)"
backend="${MATEENGINE_BACKEND:-auto}"

if [[ "$backend" == auto ]]; then
  if [[ -n "$WAYLAND_DISPLAY" && ( -n "$HYPRLAND_INSTANCE_SIGNATURE" || "$XDG_SESSION_DESKTOP" == Hyprland* || "$XDG_CURRENT_DESKTOP" == *Hyprland* ) ]]; then
    backend=wayland
  else
    backend=x11
  fi
fi

if [[ "$backend" == wayland ]]; then
  echo "Hyprland detected: running as a native Wayland client"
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
  if command -v hyprctl >/dev/null 2>&1; then
    if hyprctl systeminfo 2>/dev/null | grep -q "configProvider: lua"; then
      hyprctl eval 'hl.window_rule({ name = "mateengine-native", match = { title = "^(MateEngineX)$", xwayland = false }, float = true, workspace = "special:mateengine silent", no_initial_focus = true, no_focus = true, no_anim = true })' >/dev/null
      hyprctl eval 'hl.layer_rule({ name = "mateengine-layer", match = { namespace = "^(mateengine)$" }, no_anim = true })' >/dev/null
    else
      hyprctl keyword windowrule "float, workspace special:mateengine silent, noinitialfocus, nofocus, noanim, title:^(MateEngineX)\$, xwayland:0" >/dev/null
      hyprctl keyword layerrule "noanim, ^(mateengine)\$" >/dev/null
    fi
  fi

  # Vulkan by default: it renders like the XWayland build (OpenGL looks different and some shaders exceed its
  # texture limits). The presenter copies Unity's back buffer, so any API works; keep one the caller asked for.
  graphics=(-force-vulkan)
  for arg in "$@"; do
    case "$arg" in
      -force-glcore*|-force-vulkan|-force-gles*|-force-opengl) graphics=() ;;
    esac
  done

  echo "\`\`\`"
  "$binary" -force-wayland "${graphics[@]}" "$@" | grep -v "\[Vulkan init\] extensions: "
  echo "\`\`\`"
  exit "${PIPESTATUS[0]}"
fi

export GDK_BACKEND=x11

if [[ $XDG_SESSION_DESKTOP == "Hyprland"* ]]; then
  echo "Hyprland detected (X11 backend)"
  # hyprland seems to need these variables as well to create a transparent xwayland window
  export XDG_BACKEND=x11
  export SDL_VIDEODRIVER=x11
else
  echo "Unknown windowmanager"
fi

visual_id=$(glxinfo 2>/dev/null | grep -i "32 tc  0  32  0 r  y .   8  8  8  8 .  .   0 24  8" | head -n1 | awk '{print $1}')

if [ -z "$visual_id" ]; then
    visual_id=$(glxinfo 2>/dev/null | grep -i "32 tc  0  32  0 r  y" | head -n1 | awk '{print $1}')
fi

if [ -z "$visual_id" ]; then
    visual_id=$(xdpyinfo 2>/dev/null | grep -A 2 "visual id" | grep -B 5 "depth:.* .*32 planes" | grep "visual id" | awk '{print $3}' | head -n1)
fi

echo "Visual ARGB: $visual_id"

echo "\`\`\`"

export SDL_VIDEO_X11_VISUALID=$visual_id

SDL_VIDEO_X11_VISUALID=$visual_id "$binary" "$@" | grep -v "[Vulkan init] extensions: "

echo "\`\`\`"
