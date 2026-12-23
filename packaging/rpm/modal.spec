# Built by .github/workflows/release.yml: rpmbuild -bb --define "pkgver <ver>" --define "stage <dir laid out as />"
Name:           modal
Version:        %{pkgver}
Release:        1
Summary:        Minecraft: Java Edition launcher
License:        AGPL-3.0-only
URL:            https://github.com/Modal-Launcher/modal
BuildArch:      x86_64
AutoReqProv:    no
Requires:       glibc, libstdc++, zlib, openssl-libs, libicu, fontconfig, libX11, libICE, libSM, libXi, libXcursor, libXrandr, libXext
Recommends:     bubblewrap
Recommends:     xdg-dbus-proxy

# Modal is a .NET single-file bundle: stripping or post-processing it would cut off the bundled app.
%global debug_package %{nil}
%global __os_install_post %{nil}
%global _build_id_links none

%description
Modal is a launcher for Minecraft: Java Edition. Play with mods, modpacks and your own skins.

%install
cp -a %{stage}/. %{buildroot}/

%files
%defattr(-,root,root,-)
/opt/modal
/usr/bin/modal
/usr/share/applications/modal.desktop
/usr/share/mime/packages/modal-module.xml
/usr/share/icons/hicolor/256x256/apps/modal.png
