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

1. Build (see the main README, "Building from source") into `<dir>/MateEngineX/Payload/MateEngineX.x86_64`; the
   build puts `launch.sh` next to it and `install.sh` in `<dir>/MateEngineX`.
2. Copy `LICENSE`, `NOTICE.txt`, `README.md` and `Third Party Licenses/` into `<dir>/MateEngineX`, then:
   ```bash
   tar -C <dir> -czf MateEngineX-Hyprland_<version>.tar.gz MateEngineX
   sha256sum MateEngineX-Hyprland_<version>.tar.gz > MateEngineX-Hyprland_<version>.tar.gz.sha256
   ```
3. Tag the commit `X<version>` and publish a GitHub release with the archive and its `.sha256`.
4. The `Release packages` workflow (`.github/workflows/packages.yml`) then builds the `.deb` and `.rpm` from the
   archive and attaches them, with `.sha256` files. To package an existing release, run the workflow by hand
   (Actions tab, "Run workflow") with its tag.
5. Update the AUR package ([`aur/README.md`](aur/README.md)).

To build the `.deb` and `.rpm` locally instead:

```bash
packaging/build-packages.sh MateEngineX-Hyprland_<version>.tar.gz out/
```

It needs `dpkg-deb` and/or `rpmbuild` and builds whichever it finds (Arch: `pacman -S dpkg rpm-tools`; Fedora:
`dnf install dpkg rpm-build`; Debian/Ubuntu: `apt install rpm`). It takes about two minutes (xz compression).
