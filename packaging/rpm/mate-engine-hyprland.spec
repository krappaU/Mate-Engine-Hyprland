# Built by packaging/build-packages.sh from a release archive, which passes the me_* macros. The files are
# Unity's prebuilt player: no stripping, debuginfo or dependency scan (it would list the bundled libraries).

%global debug_package %{nil}
%global __os_install_post %{nil}
%global _build_id_links none
%define _binary_payload w6T.xzdio

Name:           mate-engine-hyprland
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
Requires:       libX11.so.6()(64bit)
Requires:       libXext.so.6()(64bit)
Requires:       libXrender.so.1()(64bit)
Requires:       libXdamage.so.1()(64bit)
Requires:       libXcursor.so.1()(64bit)
Requires:       libXrandr.so.2()(64bit)
Requires:       libXcomposite.so.1()(64bit)
Requires:       libXi.so.6()(64bit)
Requires:       libXinerama.so.1()(64bit)
Requires:       libXss.so.1()(64bit)
Requires:       libXxf86vm.so.1()(64bit)
Requires:       libxkbcommon.so.0()(64bit)
Requires:       libwayland-client.so.0()(64bit)
Requires:       libvulkan.so.1()(64bit)
Requires:       bash
Suggests:       xdg-desktop-portal
Suggests:       glx-utils
Suggests:       xdpyinfo

%description
A desktop pet with custom VRM avatars, a fork of the unofficial MateEngine Linux port. On Hyprland it runs
as a native Wayland client (a wlr-layer-shell surface, no window rules needed); elsewhere it runs on X11 or
XWayland.

%install
mkdir -p %{buildroot}
cp -a %{me_root}/. %{buildroot}/

%files
/opt/%{name}
%{_bindir}/%{name}
%{_datadir}/applications/%{name}.desktop
%{_datadir}/icons/hicolor/128x128/apps/mateengine-hyprland.png
%license %{_datadir}/licenses/%{name}
