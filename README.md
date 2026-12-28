# Nix package: mate-engine-hyprland

The release archive in an FHS environment, for x86_64 Linux. The app's license is not a free one (non-commercial).

This folder is also the repository's `nix` branch, by itself: a flake in `main` would make Nix download the whole Unity
project.

## Using it

Try it:

```bash
nix run github:krappaU/Mate-Engine-Wayland/nix
```

If Nix says that `nix-command` or `flakes` is disabled, use
`nix --extra-experimental-features 'nix-command flakes' run github:krappaU/Mate-Engine-Wayland/nix`.

Install it on NixOS with flakes:

```nix
inputs.mate-engine-hyprland.url = "github:krappaU/Mate-Engine-Wayland/nix";

# in a module that gets `inputs`:
environment.systemPackages = [ inputs.mate-engine-hyprland.packages.x86_64-linux.default ];
```

Without flakes (allow unfree packages for this one):

```nix
environment.systemPackages = [
  (pkgs.callPackage "${builtins.fetchTarball "https://github.com/krappaU/Mate-Engine-Wayland/archive/nix.tar.gz"}/package.nix" { })
];
```

Good to know:

- `hyprctl` must be in your `PATH` for the native Wayland mode; it is when Hyprland is enabled in your configuration.
- To start it with Hyprland, run `mate-engine-hyprland` from your Hyprland config. The app's own "Start with X11" option
  doesn't work here: it starts the player outside the environment it needs.
- Outside NixOS, Nix programs may not find your graphics drivers: use [nixGL](https://github.com/nix-community/nixGL), or
  the archive's `install.sh` instead.

## Updating for a new release

For `5.0.0-wayland6`, the first release under the new name: `mate-engine-wayland` in `package.nix`, `flake.nix` and here,
the desktop entry from `../aur`, `Mate-Engine-Wayland` and `MateEngineX-Wayland_` in the archive's address, the icon
`mateengine-wayland`, and without what is there for X11. Then, as for every release:

1. In `package.nix`, set `version` and `hash` (`nix hash convert --hash-algo sha256 --to sri <the archive's SHA-256>`).
2. `nix flake update` now and then, for newer libraries.
3. From the top of the repository: build it, commit to `main`, then publish the folder as the `nix` branch.
   ```bash
   nix build "path:$PWD/packaging/nix"
   ```
   ```bash
   rev="$(git subtree split --prefix packaging/nix)" && [ -n "$rev" ] && git push origin "${rev}:refs/heads/nix"
   ```
   (The check matters: pushing an empty `$rev` would delete the branch.)

The desktop entry is a copy of the one in `../aur` (of release 5's, for now).
