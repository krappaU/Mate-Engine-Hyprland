# Installs the release archive, like the other packages: Unity's player can't be built with Nix.
#
# It runs in an FHS environment (buildFHSEnv) instead of being patched: the player, its plugins and the LLM libraries load
# most of what they need by name at runtime, and the file dialog is a program inside a library, which patchelf can't reach.
# hyprctl comes from the user's own Hyprland, so that it always fits the one that runs.
{
  lib,
  stdenvNoCC,
  fetchurl,
  buildFHSEnv,
}:

let
  pname = "mate-engine-hyprland";
  version = "5.0.0-hyprland5";

  app = stdenvNoCC.mkDerivation {
    pname = "${pname}-app";
    inherit version;

    src = fetchurl {
      url = "https://github.com/krappaU/Mate-Engine-Hyprland/releases/download/X${version}/MateEngineX-Hyprland_${version}.tar.gz";
      hash = "sha256-zSPq/nrtn76/9XaUiaPBZD+Zsoh1jC94YJdzUQpqNms=";
    };

    dontConfigure = true;
    dontBuild = true;
    # as Unity built it
    dontFixup = true;

    installPhase = ''
      runHook preInstall
      mkdir -p $out/opt $out/share/licenses/${pname}
      cp -r Payload $out/opt/${pname}
      chmod 755 $out/opt/${pname}/launch.sh $out/opt/${pname}/MateEngineX.x86_64
      cp -r LICENSE NOTICE.txt "Third Party Licenses" $out/share/licenses/${pname}/
      install -Dm644 ${./mate-engine-hyprland.desktop} $out/share/applications/${pname}.desktop
      install -Dm644 Payload/MateEngineX_Data/Resources/UnityPlayer.png \
        $out/share/icons/hicolor/128x128/apps/mateengine-hyprland.png
      runHook postInstall
    '';
  };
in
buildFHSEnv {
  inherit pname version;

  targetPkgs =
    pkgs: with pkgs; [
      alsa-lib
      cairo
      dbus
      gdk-pixbuf
      glib
      gtk3
      libayatana-appindicator
      libGL
      libpulseaudio
      libxkbcommon
      pango
      udev
      vulkan-loader
      wayland
      zlib
      libx11
      libxcb
      libxcomposite
      libxcursor
      libxdamage
      libxext
      libxi
      libxinerama
      libxrandr
      libxrender
      libxscrnsaver
      libxxf86vm
      # a transparent window in X11 mode
      mesa-demos
      xdpyinfo
    ];

  runScript = "${app}/opt/${pname}/launch.sh";

  extraInstallCommands = ''
    ln -s ${app}/share $out/share
  '';

  passthru = { inherit app; };

  meta = {
    description = "MateEngine desktop pet with custom VRM support, native Wayland on Hyprland";
    homepage = "https://github.com/krappaU/Mate-Engine-Hyprland";
    license = {
      fullName = "MateEngine Pro License";
      url = "https://github.com/krappaU/Mate-Engine-Hyprland/blob/main/LICENSE";
      free = false;
    };
    sourceProvenance = [ lib.sourceTypes.binaryNativeCode ];
    platforms = [ "x86_64-linux" ];
    mainProgram = pname;
  };
}
