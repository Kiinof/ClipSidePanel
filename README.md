# ClipSidePanel

Application desktop Windows moderne et ultra-légère en **C# / WPF (.NET 8)** agissant comme un gestionnaire de presse-papiers multi-entrées avec panneau latéral sombre rétractable.

## Téléchargement direct

- **[Télécharger ClipSidePanel.exe (Windows x64 autonome)](https://github.com/kinof86/ClipSidePanel/raw/main/releases/ClipSidePanel.exe)** — Fichier unique avec le runtime .NET 8 inclus, prêt à lancer sans installation.

## Fonctionnalités

- **Écoute native zéro-CPU** : capture instantanée du texte, des liens et des images (`PNG` / `BitmapSource`) via Win32 `AddClipboardFormatListener` (aucun timer en boucle) avec prévention des boucles via `GetClipboardSequenceNumber` et déduplication automatique.
- **Protection stricte du focus (`WS_EX_NOACTIVATE` & `WS_EX_TOOLWINDOW`)** : masquée d'`Alt+Tab`, n'interrompt pas l'application active.
- **Collage direct intelligent** : suivi continu de la dernière fenêtre externe active (`SetWinEventHook`), restauration du focus (`SetForegroundWindow`) et simulation `Ctrl + V` via `SendInput`.
- **Raccourci global `Ctrl + Shift + V`** : affiche/masque le panneau sur le bord droit de l'écran où se trouve le curseur (`PerMonitorV2` multi-écrans & DPI).
- **Épinglage & déplacement libre** : épinglez le panneau pour le garder ouvert et déplacez-le librement via son en-tête.
- **Mode `||SPOILER||` pour les mots de passe** : les entrées sensibles (KeePass, Bitwarden, 1Password, navigateur...) sont masquées par un bloc noir cliquable pour révéler, re-masquées automatiquement à la fermeture et chiffrées sur disque avec **Windows DPAPI** (`CryptProtectData`).
- **Persistance locale** : sauvegarde atomique dans `%AppData%\ClipSidePanel\` (`history.json` + dossier `images/` en PNG, max 50 éléments non épinglés).
- **System Tray** : icône discrète avec menu contextuel (*Ouvrir*, *Pause de la capture*, *Lancer au démarrage de Windows*, *Quitter*).

## Architecture

```text
ClipSidePanel/
├── Core/       # MVVM léger (ObservableObject, RelayCommand), hash incrémental SHA-256, DPAPI, formatage temps relatif
├── Interop/    # Déclarations P/Invoke Win32, fenêtre HWND_MESSAGE, ActiveWindowTracker (SetWinEventHook)
├── Models/     # ClipContentType, ClipItem, ClipItemViewModel
├── Services/   # ClipboardService, HotkeyService, PasteSimulationService, ScreenPositionService, StorageService, HistoryManager, StartupRegistryService, TrayIconService
└── UI/         # SidePanelWindow (XAML + code-behind), SidePanelViewModel, Theme.xaml, ValueConverters
```

## Compilation & Publication (Windows / .NET 8)

```powershell
# Lancer en développement
dotnet run --project ClipSidePanel.csproj

# Compiler en Release
dotnet build ClipSidePanel.sln -c Release

# Publier un exécutable autonome (fichier unique, runtime .NET 8 inclus)
dotnet publish ClipSidePanel.csproj -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
  -p:EnableCompressionInSingleFile=true -o publish/win-x64
```
