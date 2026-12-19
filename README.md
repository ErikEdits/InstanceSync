# InstanceSync

Keeps your Minecraft instances in sync – across every launcher on your PC.

InstanceSync finds the instances of all your launchers, shows what each one holds and keeps the things you tick
the same everywhere. Add a schematic in one instance and it shows up in all the others. Delete a server
in one and it is gone in the others too. It runs quietly in the system tray.

**Mods are never synced.** Every instance keeps its own mods, versions and libraries.

*Deutsch: siehe [unten](#deutsch).*

## What it can sync

| Item | What it is |
| --- | --- |
| Schematics | `schematics` folder (Litematica, Create, WorldEdit) |
| Server list | `servers.dat`: servers are added, renamed, removed and reordered entry by entry, and icons are kept |
| Settings | `options.txt`, by category: key bindings, video, sound, controls, chat, skin, language, active resource packs, everything else |
| Resource packs, shader packs, screenshots | the folders of the same name |
| Xaero's maps, JourneyMap | waypoints and map data |
| Worlds | `saves`, **only while the instance is closed** and no world is open |
| Config | `config` folder (off by default; only useful for instances with the same mods) |
| Your own folders | any other folder in the instances, e.g. `axiom`, `replay_recordings` or `kubejs` |

## Supported launchers

Found automatically:

- Minecraft Launcher (`.minecraft`, custom game folders from the launcher profiles, isolated versions)
- Modrinth App, CurseForge, Prism Launcher, PolyMC, MultiMC, ATLauncher, GDLauncher, FTB App, Technic, X Minecraft Launcher
- LabyMod launcher. Instances that play in `.minecraft` are shown there.
- NoRisk Client
- Lunar, Feather, Badlion, TLauncher, SKLauncher, Salwyrr, HMCL and PCL. Their own folders are searched too.

Anything that is not found can be added as a folder by hand.

## Safety

- **Nothing is lost.** Every deleted or replaced file goes to InstanceSync's own trash first and stays there for
  30 days (configurable). It can be restored with one click.
- **Preview first.** A change to the selection is applied only after a preview shows exactly what will be copied,
  replaced or deleted.
- **Mass-deletion guard.** If many things disappear from one instance at once, for example because a folder was
  emptied by mistake, nothing is deleted elsewhere until you decide: restore everywhere or delete everywhere.
- **Running games are respected.** `options.txt` and `servers.dat` are only written while that instance is
  closed. Worlds are only touched while the instance is closed and no world is locked.
- `options.txt` and `servers.dat` are backed up once before the first change.
- Conflicts: if the same file was changed in two instances, the newer one wins and the older one goes to the trash.

## Install

Download `InstanceSync-Setup-x.y.z.exe` from the releases and run it. No admin rights are needed. It installs
to `%LOCALAPPDATA%\Programs\InstanceSync` and can start with Windows. Uninstall it from the Windows settings.

Your settings, the sync state, the trash and the log are kept in `%APPDATA%\InstanceSync`.

## Build

Requirements: .NET 10 SDK and, for the installer, [Inno Setup 6](https://jrsoftware.org/isdl.php).

```powershell
powershell -ExecutionPolicy Bypass -File build.ps1
```

This runs the self test, publishes one self-contained `publish\InstanceSync.exe` and builds
`dist\InstanceSync-Setup-<version>.exe`.

The self test only works on fake instances in a temporary folder:

```powershell
dotnet run --project tests/InstanceSync.SelfTest
```

For development the app can be pointed at a fake PC:

- `INSTANCESYNC_FAKE_ROOT` = a folder that stands in for `%APPDATA%` / the user folder
- `INSTANCESYNC_HOME` = a separate data folder

`dotnet run --project tests/InstanceSync.SelfTest -- --make-demo <folder>` creates such a fake PC with example
instances.

## License

[MIT](LICENSE) © 2026 ErikEdits

---

## Deutsch

InstanceSync hält deine Minecraft-Instanzen synchron, über alle Launcher hinweg: Vanilla, Modrinth, CurseForge,
LabyMod, NoRisk, Prism und weitere.

- Du hakst die Instanzen an und wählst, was abgeglichen wird: Schematics, Server, Einstellungen, Resourcepacks,
  Welten und so weiter.
- Was in einer Instanz dazukommt, kommt überall an. Was gelöscht wird, verschwindet überall.
- Gelöschtes und Ersetztes landet 30 Tage im eigenen Papierkorb.
- Welten werden nur abgeglichen, wenn die Instanz geschlossen ist.
- Mods werden nie synchronisiert. Jede Instanz behält ihre eigenen.
- Das Programm läuft im Hintergrund im Tray und kann mit Windows starten.
- Die Oberfläche gibt es auf Deutsch und Englisch.
