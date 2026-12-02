# WPE WebKit runtime for Fuju.WebView.WPE

Fedora, Ubuntu and the Flatpak runtimes package no WPE WebKit 2.54, which Fuju.WebView needs on Linux. This directory
builds one that an application carries beside its executable (`wpe/`); Fuju.WebView loads it before the system's.

```sh
sh wpe/build.sh    # wpe/out/<rid>/, for the host's architecture; needs the build host's glibc or later
```

`src/Fuju.WebView.WPE` packs it; a project that imports `src/Fuju.WebView.WPE/build/Fuju.WebView.WPE.targets` from a
checkout instead copies the runtime from `wpe/out/` to its output and publish directories.

- `versions.env`: the pinned release and its SHA-256.
- `patches/0001-relocatable-runtime.patch`: release builds only look under their configured prefix. The patch finds
  the helper processes relative to `libWPEWebKit-2.0.so.1` (`dladdr`), mounts that directory into the bubblewrap
  sandbox, and runs without the sandbox, with a warning, where `bwrap` or `xdg-dbus-proxy` is missing. The injected
  bundle and inspector resources need no patch: Fuju.WebView sets `WEBKIT_INJECTED_BUNDLE_PATH` and
  `WEBKIT_INSPECTOR_RESOURCES_PATH`.
- `build.sh`: download, verify, patch, configure (unused features off), build, install to a staging prefix.
  `WPE_JOBS` limits parallelism (2–3 GB of memory per job); the build host needs the `-dev` packages of the libraries
  in `package.sh`'s lists, `cmake`, `ninja-build`, `gperf`, `ruby`, `unifdef` and `patchelf`.
- `package.sh`: the engine (its soname only), injected bundle, helper processes and inspector resources, plus every
  library they load that is not on its `system_libraries` list (ICU, libxml2, libjpeg… whose sonames differ between
  distributions), with RPATHs relative to each file; `manifest.txt` records what is bundled and what is expected.
