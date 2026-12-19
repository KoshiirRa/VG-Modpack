# Mod Manager package registry

The public catalog and validator live in [VG-Mod-Registry](https://github.com/KoshiirRa/VG-Mod-Registry). The Mod Manager can fetch the [raw v1 catalog](https://raw.githubusercontent.com/KoshiirRa/VG-Mod-Registry/main/catalog.v1.json). Package binaries are hosted in GitHub Releases.

## Local ownership and restart behavior

Store the local ownership manifest at `BepInEx/config/MainMenuMods/installed-packages.v1.json`. Record the package ID, release version, owned paths relative to `BepInEx/plugins/`, and the expected hash for each file. Use a package-ID folder such as `BepInEx/plugins/VG-Modpack/echomonitor/`. Treat a matching manually installed plugin elsewhere as a conflict so the player can resolve it before installing a second copy.

Stage downloads outside the plugins folder and verify the catalog size and hash before queuing changes. Apply install, update, and uninstall before plugin discovery on restart. Recheck file ownership and collisions at apply time. An update keeps the DLL's enabled or disabled state. Uninstall removes only files the manager owns with matching contents. Configuration files and saves remain with the player.
