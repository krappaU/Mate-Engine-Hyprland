# Arch package: mate-engine-wayland-bin

Binary package built from the GitHub release archive. Installs to `/opt/mate-engine-wayland` with a
`mate-engine-wayland` command, a desktop entry and an icon. It doesn't conflict with the upstream `mateengine`
package (different paths), but both share the same settings folder (`~/.config/unity3d/Shinymoon/MateEngineX`).

`PKGBUILD` downloads the release and the desktop entry, so users need only that one file (see the main README).
`PKGBUILD.local` builds from this checkout with Unity instead.

## Publishing on the AUR

Not done yet: new accounts are closed or take several steps of mail back and forth (December 2026).

1. Make an account on <https://aur.archlinux.org/register> (the [Arch news](https://archlinux.org/news/) say when it
   opens again).
2. Make an SSH key just for the AUR, and paste the line the second command prints into "SSH Public Key" in My Account:
   ```bash
   ssh-keygen -t ed25519 -f ~/.ssh/aur
   cat ~/.ssh/aur.pub
   ```
   and tell SSH to use it, in `~/.ssh/config`:
   ```
   Host aur.archlinux.org
     IdentityFile ~/.ssh/aur
     User aur
   ```
3. Clone the package, which doesn't exist yet: git warns that the repository is empty. The first connection asks about the
   server's key: compare it with the fingerprints on the AUR's home page.
   ```bash
   git -c init.defaultBranch=master clone ssh://aur@aur.archlinux.org/mate-engine-wayland-bin.git
   ```
4. Copy `PKGBUILD`, `.SRCINFO` and `LICENSE` into it (nothing else), then in the clone
   set the name and email its commits show (public, and hard to change later), commit and push:
   ```bash
   git config user.name krappaU
   git config user.email krappaU@users.noreply.github.com
   git add PKGBUILD .SRCINFO LICENSE
   git commit -m "Initial import: 5.0.0.wayland6"
   git push origin master
   ```
5. Say so in the main README, in `install.sh` (what it tells Arch users) and in the Arch line of the release notes
   (`.github/workflows/release.yml`).

`LICENSE` here (0BSD) is for these packaging files only, as the AUR recommends; the app has its own.

## Updating for a new release

For `5.0.0-wayland6`, the first release under the new name, `PKGBUILD` also needs:

- `pkgname=mate-engine-wayland-bin`, `_pkgname=mate-engine-wayland`, `_archive="MateEngineX-Wayland_${_version}.tar.gz"`,
  `Mate-Engine-Wayland` in the addresses, and the icon's name `mateengine-wayland`,
- `provides`, `conflicts` and `replaces`, and the link for the old command, as in `PKGBUILD.local`,
- the X11 libraries (`libx11`, `libxcomposite`...) and the "X11 mode" lines taken out, `libglvnd` added.

Then, as for every release:

1. Set `_version` (the release archive's version, e.g. `5.0.0-wayland6`) and `pkgver` (the same with `-`
   replaced by `.`), reset `pkgrel=1`. Set the same `pkgver` in `PKGBUILD.local`.
2. `updpkgsums` (from `pacman-contrib`), then `makepkg --printsrcinfo > .SRCINFO`.
3. `makepkg -f` to check that it builds, then commit and push: users download the file from `main`.
