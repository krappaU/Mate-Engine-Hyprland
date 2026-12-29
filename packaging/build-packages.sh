#!/bin/bash
#
# Builds the .deb and .rpm packages from a release archive.
#
#   packaging/build-packages.sh MateEngineX-Wayland_<version>.tar.gz [output dir]
#
# Both install what the AUR package installs: the build in /opt/mate-engine-wayland, a mate-engine-wayland
# command, a desktop entry and an icon. They don't touch /opt/MateEngineX from install.sh.
#
# Needs dpkg-deb for the .deb and rpmbuild for the .rpm (Debian/Ubuntu: apt install rpm; Fedora: dnf install
# rpm-build dpkg; Arch: pacman -S dpkg rpm-tools). Each package gets a .sha256 file next to it.
# Set PACKAGER="Name <email>" for the maintainer field, PKGREL to rebuild the same version (default 1).

set -euo pipefail

name=mate-engine-wayland
oldname=mate-engine-hyprland  # the packages before release 6: these take their place
here="$(dirname "$(realpath "${BASH_SOURCE[0]}")")"

archive="${1:?usage: $0 MateEngineX-Wayland_<version>.tar.gz [output dir]}"
outdir="$(realpath -m "${2:-.}")"
packager="${PACKAGER:-krappaU <krappaU@users.noreply.github.com>}"

# MateEngineX-Wayland_3.2.0_6-wayland1.tar.gz -> 3.2.0_6-wayland1 -> 3.2.0.6+wayland1
# ('_' isn't allowed in Debian versions, '-' in neither; the AUR package uses 3.2.0_6.wayland1)
release="$(basename "$archive")"
release="${release#MateEngineX-Wayland_}"
release="${release%.tar.gz}"
if [[ ! "$release" =~ ^[0-9][0-9._]*-wayland[0-9]+$ ]]; then
    echo "Can't read the version from '$(basename "$archive")' (expected MateEngineX-Wayland_<x.y.z_n>-wayland<n>.tar.gz)" >&2
    exit 1
fi
if tar -tzf "$archive" | grep 'PRIVATE_CLIPS_DO_NOT_PUBLISH$' >/dev/null; then
    echo "This build has animations that may not be published (Assets/Private): build without that folder." >&2
    exit 1
fi
version="${release//_/.}"
version="${version/-/+}"
pkgrel="${PKGREL:-1}"

have_deb=0; have_rpm=0
command -v dpkg-deb >/dev/null && have_deb=1
command -v rpmbuild >/dev/null && have_rpm=1
if (( !have_deb && !have_rpm )); then
    echo "Neither dpkg-deb nor rpmbuild is installed." >&2
    exit 1
fi

work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT

echo "Unpacking $(basename "$archive")"
tar -xzf "$archive" -C "$work"
src="$work/MateEngineX"
[[ -x "$src/Payload/MateEngineX.x86_64" ]] || { echo "No MateEngineX/Payload/MateEngineX.x86_64 in the archive" >&2; exit 1; }

# The file tree both packages install (licenses go to the place each format expects, below).
root="$work/root"
install -dm755 "$root/opt" "$root/usr/bin"
cp -a "$src/Payload" "$root/opt/$name"
chmod -R u+rwX,go+rX,go-w "$root/opt/$name"
chmod 755 "$root/opt/$name/launch.sh" "$root/opt/$name/MateEngineX.x86_64"
ln -s "/opt/$name/launch.sh" "$root/usr/bin/$name"
# the command before release 6, for configs that start it
ln -s "$name" "$root/usr/bin/$oldname"
install -Dm644 "$here/aur/$name.desktop" "$root/usr/share/applications/$name.desktop"
# hicolor, as "mateengine-wayland": icon themes have a "mate" icon, which "mate-engine-wayland" fell back to
install -Dm644 "$root/opt/$name/MateEngineX_Data/Resources/UnityPlayer.png" \
    "$root/usr/share/icons/hicolor/128x128/apps/mateengine-wayland.png"

install_licenses() {  # <dir>
    install -Dm644 "$src/LICENSE" "$1/LICENSE"
    install -Dm644 "$src/NOTICE.txt" "$1/NOTICE.txt"
    cp -r "$src/Third Party Licenses" "$1/"
    find "$1" -type d -exec chmod 755 {} + -o -type f -exec chmod 644 {} +
}

summary="MateEngine desktop pet with custom VRM support, for Wayland desktops"
description="A desktop pet with custom VRM avatars, a fork of the unofficial MateEngine Linux port. It is a
native Wayland client (a wlr-layer-shell surface, no window rules needed) for Hyprland, KDE Plasma 6, Cinnamon and niri."
url="https://github.com/krappaU/Mate-Engine-Wayland"
mkdir -p "$outdir"

if (( have_deb )); then
    deb="$work/deb"
    cp -a "$root" "$deb"
    install_licenses "$deb/usr/share/doc/$name"
    mkdir -p "$deb/DEBIAN"
    cat > "$deb/DEBIAN/control" <<EOF
Package: $name
Version: $version-$pkgrel
Architecture: amd64
Maintainer: $packager
Installed-Size: $(du -sk --exclude=DEBIAN "$deb" | cut -f1)
Depends: libc6, libgtk-3-0t64 | libgtk-3-0, libglib2.0-0t64 | libglib2.0-0, libayatana-appindicator3-1,
 libpulse0, libxkbcommon0, libwayland-client0, libvulkan1, libgl1, libgomp1
Provides: $oldname
Conflicts: $oldname
Replaces: $oldname
Suggests: pipewire-pulse, xdg-desktop-portal
Section: games
Priority: optional
Homepage: $url
Description: $summary
$(sed 's/^/ /' <<<"$description")
EOF
    debfile="$outdir/${name}_${version}-${pkgrel}_amd64.deb"
    echo "Building $(basename "$debfile")"
    dpkg-deb --root-owner-group -Zxz --build "$deb" "$debfile" >/dev/null
    rm -rf "$deb"
fi

if (( have_rpm )); then
    rpmroot="$work/rpm"
    cp -a "$root" "$rpmroot"
    install_licenses "$rpmroot/usr/share/licenses/$name"
    rpmbuild -bb --target x86_64 \
        --define "_topdir $work/rpmbuild" \
        --define "_rpmdir $outdir" \
        --define "_build_name_fmt %%{NAME}-%%{VERSION}-%%{RELEASE}.%%{ARCH}.rpm" \
        --define "me_version $version" \
        --define "me_release $pkgrel" \
        --define "me_root $rpmroot" \
        --define "me_summary $summary" \
        --define "me_url $url" \
        --define "packager $packager" \
        "$here/rpm/$name.spec" >"$work/rpmbuild.log" 2>&1 || { cat "$work/rpmbuild.log" >&2; exit 1; }
    echo "Building $name-$version-$pkgrel.x86_64.rpm"
fi

echo "Packages in $outdir:"
cd "$outdir"
for f in "${name}_${version}-${pkgrel}_amd64.deb" "$name-$version-$pkgrel.x86_64.rpm"; do
    [[ -f "$f" ]] || continue
    sha256sum "$f" > "$f.sha256"
    echo "  $f"
done
