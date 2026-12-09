# AUR package: mate-engine-hyprland-bin

Binary package built from the GitHub release archive. Installs to `/opt/mate-engine-hyprland` with a
`mate-engine-hyprland` command, a desktop entry and an icon. It doesn't conflict with the upstream `mateengine`
package (different paths), but both share the same settings folder (`~/.config/unity3d/Shinymoon/MateEngineX`).

## Publishing

1. Fill in the `# Maintainer:` line in `PKGBUILD`.
2. Check it builds: `makepkg -f` (and `namcap PKGBUILD *.pkg.tar.zst` if you have namcap).
3. Push to the AUR:
   ```bash
   git clone ssh://aur@aur.archlinux.org/mate-engine-hyprland-bin.git
   cp PKGBUILD .SRCINFO mate-engine-hyprland.desktop mate-engine-hyprland-bin/
   cd mate-engine-hyprland-bin && git add -A && git commit -m "Initial import" && git push
   ```

## Updating for a new release

1. Set `_version` (the release archive's version, e.g. `3.2.0_6-hyprland2`) and `pkgver` (the same with `-`
   replaced by `.`), reset `pkgrel=1`.
2. `updpkgsums` (from `pacman-contrib`), then `makepkg --printsrcinfo > .SRCINFO`.
3. `makepkg -f`, commit and push.
