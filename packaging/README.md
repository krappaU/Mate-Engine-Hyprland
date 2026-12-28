# Packages

All packages are built from the release archive `MateEngineX-Hyprland_<version>.tar.gz`, not from source. Each
installs the build to `/opt/mate-engine-hyprland` with a `mate-engine-hyprland` command, a desktop entry and an
icon. None of them touches `/opt/MateEngineX` from `install.sh`.

| Package | Format | Made by |
|---|---|---|
| `mate-engine-hyprland_<v>-1_amd64.deb` | Debian, Ubuntu and derivatives | `build-packages.sh` (`dpkg-deb`) |
| `mate-engine-hyprland-<v>-1.x86_64.rpm` | Fedora, openSUSE (dependencies are by soname) | `build-packages.sh` (`rpmbuild`, `rpm/mate-engine-hyprland.spec`) |
| `mate-engine-hyprland-bin` | Arch: the `PKGBUILD` alone is enough (not on the AUR for now) | [`aur/`](aur) |
| `mate-engine-hyprland` | NixOS, Nix (in the Nix store, not `/opt`) | [`nix/`](nix) |

`<v>` is the release version with `-` turned into `+` (and `_` into `.`): `5.0.0-hyprland5` becomes `5.0.0+hyprland5`.

## Version numbers

`5.0.0-hyprland5` is the upstream MateEngine version whose code the fork has caught up with (`x5.0`), then the number of
the Hyprland release, which keeps counting when the first part changes. Releases 1 to 4 were `3.2.0_6-hyprland<n>`, after
the Linux port's release they were based on. When the first part changes, change `bundleVersion` in
`ProjectSettings/ProjectSettings.asset` too (`X5.0`, shown in the app).

## Making a release

In GitHub: Actions > **Release** > Run workflow, on `main` (or the branch to release), with the version (e.g.
`5.0.0-hyprland5`). `.github/workflows/release.yml` then

1. checks the version and drafts notes from the commits since the previous release,
2. builds the player with GameCI (Unity Personal license from the `UNITY_LICENSE`, `UNITY_EMAIL` and
   `UNITY_PASSWORD` secrets) and packs `MateEngineX-Hyprland_<version>.tar.gz`,
3. builds the `.deb` and `.rpm` and creates the release `X<version>` on the commit it built, with all of them and
   their `.sha256` files: a draft by default, to edit the notes and publish by hand.

Once it is published, update the Arch package ([`aur/README.md`](aur/README.md)) and the Nix one
([`nix/README.md`](nix/README.md)): both name a release and its checksum.

The first build imports the whole project, about 1.5 hours; later ones restore Unity's Library from the previous
release on the same branch. When the Personal license expires, the build fails at activation: activate it again in
Unity Hub and update the `UNITY_LICENSE` secret.

From a local build instead:

0. Not with `Assets/Private` in the project: its animations may not be published, and every build includes them (it
   then has a file `PRIVATE_CLIPS_DO_NOT_PUBLISH` next to the executable, which the command in step 2 and
   `build-packages.sh` refuse). Build from a clean clone, or move that folder away first.
1. Build (see the main README, "Building from source") into `<dir>/MateEngineX/Payload/MateEngineX.x86_64`; the
   build puts `launch.sh` next to it and `install.sh` in `<dir>/MateEngineX`.
2. Copy `LICENSE`, `NOTICE.txt`, `README.md` and `Third Party Licenses/` into `<dir>/MateEngineX`, then:
   ```bash
   test ! -e <dir>/MateEngineX/Payload/PRIVATE_CLIPS_DO_NOT_PUBLISH &&
   tar -C <dir> -czf MateEngineX-Hyprland_<version>.tar.gz MateEngineX &&
   sha256sum MateEngineX-Hyprland_<version>.tar.gz > MateEngineX-Hyprland_<version>.tar.gz.sha256
   ```
3. Publish a GitHub release (tag `X<version>`) with the archive and its `.sha256`. The Release packages workflow
   (`.github/workflows/packages.yml`) attaches the `.deb` and `.rpm` when it is published; for an existing release,
   run it by hand (Actions tab, "Run workflow").

To build the `.deb` and `.rpm` locally instead:

```bash
packaging/build-packages.sh MateEngineX-Hyprland_<version>.tar.gz out/
```

It needs `dpkg-deb` and/or `rpmbuild` and builds whichever it finds (Arch: `pacman -S dpkg rpm-tools`; Fedora:
`dnf install dpkg rpm-build`; Debian/Ubuntu: `apt install rpm`). It takes about two minutes (xz compression).
