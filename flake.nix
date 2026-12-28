{
  description = "MateEngine desktop pet, native Wayland on Hyprland";

  inputs.nixpkgs.url = "github:NixOS/nixpkgs/nixos-unstable";

  outputs =
    { self, nixpkgs }:
    let
      system = "x86_64-linux";
      pkgs = import nixpkgs {
        inherit system;
        # its license isn't a free one (non-commercial); this allows only this package
        config.allowUnfreePredicate = pkg: nixpkgs.lib.hasPrefix "mate-engine-hyprland" (nixpkgs.lib.getName pkg);
      };
    in
    {
      packages.${system} = rec {
        mate-engine-hyprland = pkgs.callPackage ./package.nix { };
        default = mate-engine-hyprland;
      };
    };
}
