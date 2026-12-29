# Built by packaging/build-packages.sh from a release archive, which passes the me_* macros. The files are
# Unity's prebuilt player: no stripping, debuginfo or dependency scan (it would list the bundled libraries).

%global debug_package %{nil}
%global __os_install_post %{nil}
%global _build_id_links none
%define _binary_payload w6T.xzdio

Name:           mate-engine-wayland
Version:        %{me_version}
Release:        %{me_release}
Summary:        %{me_summary}
License:        LicenseRef-MateEngine-Pro-License
URL:            %{me_url}
BuildArch:      x86_64
AutoReqProv:    no

# By soname, so the same package works on Fedora and openSUSE.
Requires:       libgtk-3.so.0()(64bit)
Requires:       libglib-2.0.so.0()(64bit)
Requires:       libayatana-appindicator3.so.1()(64bit)
Requires:       libpulse.so.0()(64bit)
Requires:       libxkbcommon.so.0()(64bit)
Requires:       libwayland-client.so.0()(64bit)
Requires:       libvulkan.so.1()(64bit)
Requires:       libGL.so.1()(64bit)
Requires:       libgomp.so.1()(64bit)
Requires:       bash
# Its name before release 6.
Provides:       mate-engine-hyprland = %{version}-%{release}
Obsoletes:      mate-engine-hyprland < 5.0.1
Suggests:       xdg-desktop-portal

%description
A desktop pet with custom VRM avatars, a fork of the unofficial MateEngine Linux port. It is a native
Wayland client (a wlr-layer-shell surface, no window rules needed) for Hyprland, KDE Plasma 6, Cinnamon and niri.

%install
mkdir -p %{buildroot}
cp -a %{me_root}/. %{buildroot}/

%files
/opt/%{name}
%{_bindir}/%{name}
%{_bindir}/mate-engine-hyprland
%{_datadir}/applications/%{name}.desktop
%{_datadir}/icons/hicolor/128x128/apps/mateengine-wayland.png
%license %{_datadir}/licenses/%{name}
