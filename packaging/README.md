# Packages

All packages are built from the release archive `MateEngineX-Hyprland_<version>.tar.gz`, not from source. Each
installs the build to `/opt/mate-engine-hyprland` with a `mate-engine-hyprland` command, a desktop entry and an
icon. None of them touches `/opt/MateEngineX` from `install.sh`.

| Package | Format | Made by |
|---|---|---|
| `mate-engine-hyprland_<v>-1_amd64.deb` | Debian, Ubuntu and derivatives | `build-packages.sh` (`dpkg-deb`) |
| `mate-engine-hyprland-<v>-1.x86_64.rpm` | Fedora, openSUSE (dependencies are by soname) | `build-packages.sh` (`rpmbuild`, `rpm/mate-engine-hyprland.spec`) |
| `mate-engine-hyprland-bin` | Arch (AUR) | [`aur/`](aur) |

`<v>` is the release version with `_` turned into `.` and `-` into `+`: `3.2.0_6-hyprland1` becomes
`3.2.0.6+hyprland1`.

## Making a release

In GitHub Actions (`.github/workflows/build.yml`, Unity Personal license from the `UNITY_LICENSE`, `UNITY_EMAIL` and
`UNITY_PASSWORD` secrets):

1. Push a tag `X<version>` (e.g. `X3.2.0_6-hyprland2`) on the commit to release.
2. The Build workflow builds the player, packs `MateEngineX-Hyprland_<version>.tar.gz`, builds the `.deb` and `.rpm`
   and makes a **draft** release with all of them and their `.sha256` files.
3. Write the release notes and publish the draft.
4. Update the AUR package ([`aur/README.md`](aur/README.md)).

Every push to `main` runs the same build without a release (the archive is a workflow artifact, kept 7 days), which
also keeps Unity's Library cache fresh: without it a build imports the whole project, about 1.5 hours. When the
Personal license expires, activate it again in Unity Hub and update the `UNITY_LICENSE` secret.

From a local build instead:

1. Build (see the main README, "Building from source") into `<dir>/MateEngineX/Payload/MateEngineX.x86_64`; the
   build puts `launch.sh` next to it and `install.sh` in `<dir>/MateEngineX`.
2. Copy `LICENSE`, `NOTICE.txt`, `README.md` and `Third Party Licenses/` into `<dir>/MateEngineX`, then:
   ```bash
   tar -C <dir> -czf MateEngineX-Hyprland_<version>.tar.gz MateEngineX
   sha256sum MateEngineX-Hyprland_<version>.tar.gz > MateEngineX-Hyprland_<version>.tar.gz.sha256
   ```
3. Publish a GitHub release (new tag `X<version>`) with the archive and its `.sha256`. Don't push the tag before:
   the Build workflow would build that tag too (it skips a tag that already has a release). The Release
   packages workflow (`.github/workflows/packages.yml`) attaches the `.deb` and `.rpm` when the release is published;
   for an existing release, run it by hand (Actions tab, "Run workflow").

To build the `.deb` and `.rpm` locally instead:

```bash
packaging/build-packages.sh MateEngineX-Hyprland_<version>.tar.gz out/
```

It needs `dpkg-deb` and/or `rpmbuild` and builds whichever it finds (Arch: `pacman -S dpkg rpm-tools`; Fedora:
`dnf install dpkg rpm-build`; Debian/Ubuntu: `apt install rpm`). It takes about two minutes (xz compression).
