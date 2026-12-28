# Installs the release archive, like the other packages: Unity's player can't be built with Nix.
#
# It runs in an FHS environment (buildFHSEnv) instead of being patched: the player, its plugins and the LLM libraries load
# most of what they need by name at runtime, and the file dialog is a program inside a library, which patchelf can't reach.
# hyprctl comes from the user's own Hyprland, so that it always fits the one that runs.
{
  lib,
  stdenvNoCC,
  fetchurl,
  patchelf,
  buildFHSEnv,
}:

let
  pname = "mate-engine-wayland";
  version = "5.0.0-wayland6";

  app = stdenvNoCC.mkDerivation {
    pname = "${pname}-app";
    inherit version;

    src = fetchurl {
      url = "https://github.com/krappaU/Mate-Engine-Wayland/releases/download/X${version}/MateEngineX-Wayland_${version}.tar.gz";
      hash = "sha256-eoVQ9Hlp9Lvzndl8CTXwX2fM/Vauy457sgIquTBk95c=";
    };

    nativeBuildInputs = [ patchelf ];

    dontConfigure = true;
    dontBuild = true;
    # as Unity built it
    dontFixup = true;

    installPhase = ''
      runHook preInstall
      mkdir -p $out/opt $out/share/licenses/${pname}
      cp -r Payload $out/opt/${pname}
      chmod 755 $out/opt/${pname}/launch.sh $out/opt/${pname}/MateEngineX.x86_64
      # release 6 has the file dialog's library marked as needing an executable stack, which glibc 2.41 and later refuse
      patchelf --clear-execstack $out/opt/${pname}/MateEngineX_Data/Plugins/libStandaloneFileBrowser.so
      cp -r LICENSE NOTICE.txt "Third Party Licenses" $out/share/licenses/${pname}/
      install -Dm644 ${./mate-engine-wayland.desktop} $out/share/applications/${pname}.desktop
      install -Dm644 Payload/MateEngineX_Data/Resources/UnityPlayer.png \
        $out/share/icons/hicolor/128x128/apps/mateengine-wayland.png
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
    ];

  runScript = "${app}/opt/${pname}/launch.sh";

  extraInstallCommands = ''
    ln -s ${app}/share $out/share
    # the command before release 6, for configs that start it
    ln -s ${pname} $out/bin/mate-engine-hyprland
  '';

  passthru = { inherit app; };

  meta = {
    description = "MateEngine desktop pet with custom VRM support, for Wayland desktops";
    homepage = "https://github.com/krappaU/Mate-Engine-Wayland";
    license = {
      fullName = "MateEngine Pro License";
      url = "https://github.com/krappaU/Mate-Engine-Wayland/blob/main/LICENSE";
      free = false;
    };
    sourceProvenance = [ lib.sourceTypes.binaryNativeCode ];
    platforms = [ "x86_64-linux" ];
    mainProgram = pname;
  };
}
