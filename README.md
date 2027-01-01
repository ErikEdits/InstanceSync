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
| Resource packs, shader packs, screenshots | the folders of the same name; packs follow the one-version rule below |
| Xaero's maps, JourneyMap | waypoints and map data |
| Worlds | `saves`, **only the worlds you tick** (or all of them), and only while the instance is closed and no world is open |
| Config | `config` folder (off by default; only useful for instances with the same mods) |
| Your own folders | any other folder in the instances, e.g. `axiom`, `replay_recordings` or `kubejs` |

## One version per pack

Resource packs and shader packs are recognised by their name without the version number:
`LIGHT-Shaders-1.9.1.zip` and `LIGHT-Shaders-1.9.2.zip` are the same pack.

- An instance that already has some version of a pack gets no second version of it.
- An instance that has no version of it gets only one: the one made for its Minecraft version if the names say so
  (`Pack 1.21.11.zip` for a 1.21.11 instance), otherwise the newest.
- For updates and for instances with a fixed Minecraft version, packs on Modrinth are also linked by their Modrinth
  project, so `Faithful 64x - December 2025 Release.zip` and `Faithful 64x - Release 15.zip` are one pack too.
- Names without a version number (`Anime Pack.zip`) that are not on Modrinth are always their own pack.
  `Faithful 32x` and `Faithful 64x` stay two packs.

### Updates

When an instance gets a **newer** version of a pack (an update in the Modrinth App, or a new file you put there),
the instances with an older version of that pack get the update too:

- The same Minecraft version, or an instance without a fixed version (`.minecraft`): the new file itself.
- Another Minecraft version: the new version's version for that Minecraft version, loaded from Modrinth and checked
  against Modrinth's hashes. If Modrinth has none, that instance keeps its pack. Own packs (not on Modrinth) come if
  their `pack.mcmeta` allows that version.
- Newer means: a later release on Modrinth, or a higher version number in the name. Going back to an older version,
  or the Modrinth App switching a pack to the version for its own Minecraft version, stays in that instance; nothing
  is deleted in the others.
- The old file goes to the InstanceSync trash, a pack switched on in the game stays switched on (the new version in
  its place), and the run can be undone in the log. An instance whose game is running gets the update once it is
  closed.
- Taking a pack out of an instance still takes it out everywhere.
- Switch off *Pass on pack updates* in the settings to keep every instance's version.

**Clean up** lists instances that already hold several versions of one pack. What stays, in this order: the version
switched on in the game (`options.txt`, Iris/Oculus/OptiFine settings), the version the Modrinth App wants for that
instance, the version made for the instance's Minecraft version, the newest one. The others can be moved to the
trash with one click, only in that instance. The clean-up is in the log and can be undone.

## Packs for other Minecraft versions

When a resource or shader pack goes into an instance with another Minecraft version (for example from a 1.21.11
instance into a 26.3 one), InstanceSync checks whether it fits:

- **Packs on Modrinth**: the target gets the version made for its Minecraft version. If the same file fits both,
  it is copied as it is. Otherwise the right version is loaded from Modrinth and checked against Modrinth's hashes.
  If Modrinth has no version for that Minecraft version, the pack does not come.
- **Own packs** (not on Modrinth): their `pack.mcmeta` decides. They are copied if it allows that Minecraft version,
  or if nothing can tell (no `pack.mcmeta`, shader packs). With the switch *Also copy own packs …* in the settings
  they are copied in any case.
- Instances with the same version get the file as it is. Instances without a fixed version (`.minecraft`, which plays
  a different version per profile) get every pack as it is.
- A loaded version stays in its instance; it is not copied back into the others. Removing it (or the pack it stands
  for) removes the pack everywhere, as usual.
- The same Modrinth pack under two names comes only once.
- For this, InstanceSync sends the hashes of the pack files, the Minecraft version and the loader to the Modrinth API
  (like the Modrinth App does). Nothing else is sent. If Modrinth cannot be reached, these packs wait for the next
  sync. The answers are kept in `%APPDATA%\InstanceSync\modrinth-cache.json`.
- The whole check can be switched off in the settings.
- A pack from Modrinth that is made for another Minecraft version than its instance (for example copied by an older
  InstanceSync) is swapped during the sync for the version for the instance's Minecraft version, only in that
  instance: the new file is checked against Modrinth's hashes, the old one goes to the trash, a pack switched on in
  the game stays switched on. Packs without such a version on Modrinth stay. Nothing is deleted in the other
  instances, and the swap can be undone in the log. The switch *Swap packs for another Minecraft version* turns this
  off.
- **Clean up** lists these packs as well (also the ones Modrinth has no version for). Ticked ones are replaced the
  same way with one click.
- When settings are synced with the *packs* category, the version of a pack for another Minecraft version counts as
  the same pack: every instance keeps its own version switched on.

## Modrinth App: "the updated filename belongs to another content item"

The Modrinth App keeps a record of every file in its instances. When a pack disappears (deleted by InstanceSync, by
hand, or moved to a trash), the record stays behind. An update that wants to write a file of that name then fails
with this error.

- **Repair Modrinth** (in the bar at the top when such records exist, and in the clean-up window) removes these
  records. Only for resource, shader and data packs, never mods, and only while the Modrinth App is closed. A copy of
  the removed records is kept in `%APPDATA%\InstanceSync\backups\modrinth`.
- When InstanceSync itself removes a pack from a Modrinth instance, it removes the record as well, as soon as the
  Modrinth App is closed.

## Supported launchers

Found automatically:

- Minecraft Launcher (`.minecraft`, custom game folders from the launcher profiles, isolated versions)
- Modrinth App, CurseForge, Prism Launcher, PolyMC, MultiMC, ATLauncher, GDLauncher, FTB App, Technic, X Minecraft Launcher
- LabyMod launcher. Instances that play in `.minecraft` are shown there.
- NoRisk Client
- Lunar, Feather, Badlion, TLauncher, SKLauncher, Salwyrr, HMCL and PCL. Their own folders are searched too.

Anything that is not found can be added as a folder by hand.

## Live log and undo

The log at the bottom of the window shows every run. Click **Log** (or **Show log** in the tray menu) to make it
fill the whole window; a second click makes it small again.

- While a sync runs: a progress bar, files and GB done, speed, time left, free space per drive and the full path of
  the file being copied. **Stop** halts it at once (between two files); the rest follows when you resume.
- Every run can be opened: what started it, how long it took, the average speed, which items and instances it
  touched, the biggest files, the free space before and after, notes and errors, and a list of every changed file
  with its full path (can be saved as a CSV file).
- **Undo** takes back one run, **Undo everything** takes back all of them. Copies made by InstanceSync are removed,
  replaced and deleted files come back, server lists and settings get their old state. A file you changed yourself
  since then is not deleted but moved to the trash. Afterwards the sync is paused, so nothing is copied again right
  away.

The log is saved in `%APPDATA%\InstanceSync\journal` and kept as long as the trash (30 days by default). When the
same old server list is overwritten in several instances, it is kept only once.

Server lists: messages name the servers, for example `"Freunde (play.example.org)" added – applied in 7 instance(s)`.
The advert server that the NoRisk Client adds to its own list (`advert.norisk.space`) stays in NoRisk and is not
copied to other instances; where it arrived with an older version it is removed again.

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
- **Free space check.** Nothing is copied if a drive would end up with less than 2 GB free. The preview shows the
  total size and what each drive needs.
- Files with the same content are not copied again; only their time stamp is aligned.
- **Big syncs ask first.** If a background run would copy more than 500 MB (configurable, 0 = never ask), it
  waits. A bar at the top shows the size, with **Preview** and **Copy now**. "Sync now" and applying a new
  selection do not ask, you started those yourself.
- **Windows notifications** after a background sync, on errors and when something waits for you. Runs close
  together become one message, and nothing is shown while the window is in front. Can be switched off.

## Install

Download `InstanceSync-Setup-x.y.z.exe` from the releases and run it. No admin rights are needed. It installs
to `%LOCALAPPDATA%\Programs\InstanceSync` and can start with Windows. Uninstall it from the Windows settings.

Your settings, the sync state, the trash and the logs are kept in `%APPDATA%\InstanceSync`.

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

Uses [Microsoft.Data.Sqlite](https://github.com/dotnet/efcore) (MIT), [SQLitePCLRaw](https://github.com/ericsink/SQLitePCL.raw)
(Apache 2.0) and [SQLite](https://sqlite.org) (public domain) to read and repair the Modrinth App database.

---

## Deutsch

InstanceSync hält deine Minecraft-Instanzen synchron, über alle Launcher hinweg: Vanilla, Modrinth, CurseForge,
LabyMod, NoRisk, Prism und weitere.

- Du hakst die Instanzen an und wählst, was abgeglichen wird: Schematics, Server, Einstellungen, Resourcepacks,
  Welten und so weiter.
- Was in einer Instanz dazukommt, kommt überall an. Was gelöscht wird, verschwindet überall.
- Gelöschtes und Ersetztes landet 30 Tage im eigenen Papierkorb.
- Welten: Du wählst einzeln aus, welche Welten abgeglichen werden (oder alle). Das passiert nur, wenn die Instanz
  geschlossen ist.
- Live-Protokoll: Fortschrittsbalken, Tempo, Restzeit, freier Speicher und der volle Pfad der aktuellen Datei.
  Mit **Stopp** hält ein Abgleich sofort an.
- Jeder Durchlauf lässt sich aufklappen. Dort stehen jede geänderte Datei mit Pfad und die Details. Das Protokoll
  wird gespeichert. Ein Klick auf **Protokoll** (oder „Protokoll anzeigen“ im Tray-Menü) zeigt es über das ganze
  Fenster.
- Server-Liste: Die Meldungen nennen die Server („Freunde (play.example.org)“ hinzugefügt – in 7 Instanz(en)
  übernommen). Der Werbe-Server, den der NoRisk Client in seine eigene Liste setzt, bleibt dort und wird nicht in
  andere Instanzen kopiert.
- **Rückgängig** pro Durchlauf oder **Alles rückgängig**: Alles ist danach wie vorher. Was du seitdem selbst
  geändert hast, landet im Papierkorb statt gelöscht zu werden.
- Platzprüfung: Es wird nichts kopiert, wenn auf einem Laufwerk weniger als 2 GB frei bleiben würden.
- Eine Version pro Pack: Hat eine Instanz schon irgendeine Version eines Resource- oder Shaderpacks (z. B.
  LIGHT-Shaders 1.9.1), kommt keine zweite Version dazu. Eine Instanz ohne das Pack bekommt nur die neueste.
- **Aufräumen**: zeigt Instanzen, in denen schon mehrere Versionen eines Packs liegen. Es bleibt die im Spiel
  aktive, sonst die, die die Modrinth App will, sonst die für die Minecraft-Version der Instanz, sonst die neueste.
  Die anderen kommen auf Knopfdruck in den Papierkorb, nur in dieser Instanz. Rückgängig geht.
- **Updates**: Bekommt eine Instanz eine neuere Version eines Packs (z. B. ein Update in der Modrinth App), bekommen
  die Instanzen mit einer älteren Version das Update auch: bei derselben Minecraft-Version und bei `.minecraft` die
  neue Datei, bei einer anderen Minecraft-Version deren Version dafür von Modrinth (gibt es keine, bleibt das alte
  Pack). Die alte Datei kommt in den Papierkorb, ein aktives Pack bleibt aktiv, Rückgängig geht. Läuft das Spiel
  einer Instanz, kommt das Update, sobald es zu ist. Zurück auf eine ältere Version, oder die Modrinth App wechselt
  ein Pack auf die Version für ihre Minecraft-Version: Das bleibt in dieser Instanz, in den anderen wird nichts
  gelöscht. Abschaltbar in den Einstellungen („Pack-Updates weitergeben“).
- Packs für andere Minecraft-Versionen: Kommt ein Resource- oder Shaderpack in eine Instanz mit einer anderen
  Minecraft-Version, bekommt sie die Version dafür. Passt dieselbe Datei, wird sie kopiert. Sonst wird die passende
  Version von Modrinth geladen und geprüft. Gibt es auf Modrinth keine Version dafür, kommt das Pack nicht.
  Eigene Packs (nicht auf Modrinth) kommen, wenn ihre `pack.mcmeta` die Version erlaubt oder nichts dagegen sagt.
  Mit dem Schalter in den Einstellungen kommen sie immer. Instanzen mit derselben Version und `.minecraft`
  bekommen alles wie es ist. Eine geladene Version bleibt in ihrer Instanz. Wird sie gelöscht, verschwindet das Pack
  überall. Dafür gehen nur die Prüfsummen der Pack-Dateien, die Minecraft-Version und der Loader an die Modrinth-API.
- Packs von Modrinth, die für eine andere Minecraft-Version als ihre Instanz sind (z. B. von einer älteren
  InstanceSync-Version kopiert), werden beim Abgleich durch die passende Version von Modrinth ersetzt, nur in dieser
  Instanz. Die neue Datei wird geprüft, die alte kommt in den Papierkorb, ein aktives Pack bleibt aktiv. In den
  anderen Instanzen wird nichts gelöscht. Rückgängig geht. Abschaltbar in den Einstellungen. **Aufräumen** zeigt
  diese Packs auch (dazu die, für die es keine passende Version gibt) und ersetzt angehakte auf Knopfdruck.
- **Modrinth reparieren**: entfernt alte Einträge von Packs, die es nicht mehr gibt, aus der Datenbank der Modrinth
  App. Sie blockieren Updates mit „the updated filename belongs to another content item“. Nur Resource-, Shader- und
  Datapacks, keine Mods, und nur bei geschlossener Modrinth App. Entfernt InstanceSync selbst ein Pack aus einer
  Modrinth-Instanz, zieht es den Eintrag automatisch nach.
- Große Abgleiche fragen zuerst: Würde ein Abgleich im Hintergrund mehr als 500 MB kopieren (einstellbar, 0 = nie
  fragen), wartet er auf dein OK. Oben erscheint ein Balken mit **Vorschau** und **Jetzt kopieren**.
- Windows-Benachrichtigungen nach einem Abgleich im Hintergrund, bei Fehlern und wenn etwas auf dich wartet
  (abschaltbar).
- Mods werden nie synchronisiert. Jede Instanz behält ihre eigenen.
- Das Programm läuft im Hintergrund im Tray und kann mit Windows starten.
- Die Oberfläche gibt es auf Deutsch und Englisch.
