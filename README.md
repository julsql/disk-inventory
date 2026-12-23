# Inventaire des disques

Monorepo : app macOS (`mac/`, Swift) et app Windows (`windows/`, C# / WPF), mêmes fonctions.

Inventorie des disques externes (nom, chemin, taille, dates, SHA-256, EXIF, vidéo/audio) dans une
base SQLite, pour repérer copies, doublons et fichiers non sauvegardés, même disque débranché.
L'inventaire ne modifie aucun fichier. Seule la copie, lancée à la demande, écrit sur le disque de
destination : elle ne touche jamais à la source et n'écrase rien.

## Dossiers du Mac et statistiques

« Scanner un dossier de ce Mac… » inventorie un dossier comme un disque. Les dossiers d'un même Mac
ne comptent pas comme des copies les uns des autres ; la bibliothèque du dossier personnel et les
fichiers restés dans iCloud sont ignorés. L'onglet « Statistiques » montre la répartition par type et
format, la redondance et les doublons.

## Copier vers un autre disque

Sélectionner des fichiers ou des dossiers (vue « Dossiers »), puis « Copier vers… ». La copie est
relue et comparée par SHA-256, reprend là où elle s'est arrêtée après un débranchement, et liste les
fichiers qui n'ont pas pu être copiés (vues « Copies » et « Problèmes »). Seuls les fichiers
inventoriés sont copiés : ni les fichiers système ignorés, ni les liens symboliques, ni les
vignettes de Photos (régénérées par Photos).

Vues : tous les fichiers (filtres, nombre de copies, arborescence par dossier), comparaison de deux
disques, non copiés, doublons, recherche, fichiers illisibles ou corrompus.

Doublons : dossiers au contenu identique, dossiers dont chaque fichier existe aussi ailleurs, puis
fichiers isolés, avec tous leurs emplacements. Par défaut seuls les exemplaires d'un même disque
comptent ; les copies entre disques (sauvegardes) s'ajoutent sur demande.

Depuis cette vue, un exemplaire peut être mis à la corbeille. La suppression est refusée si le
dossier a changé depuis le scan, ou si un de ses fichiers n'a pas d'autre exemplaire vérifié sur un
disque branché.

- Partage : boutons Exporter / Importer / AirDrop (Mac) ou Partager (Windows). Le fichier
  `.inventaire` (une base SQLite) s'échange entre Mac et Windows. Il contient les chemins et les
  coordonnées GPS des photos.

| | macOS | Windows 10 (2004) / 11, x64 |
|---|---|---|
| Installer | `Inventaire-X.Y.Z-mac.zip` de la dernière release | `Inventaire-X.Y.Z-windows-setup.exe` de la dernière release |
| Construire | `mac/scripts/build-app.sh --install` | `windows\build.ps1` (Inno Setup 6) |
| Tests | `cd mac && swift test` | `cd windows && dotnet test` |
| Terminal | `swift run -c release diskinv scan [--verify] /Volumes/Disque` | `dotnet run -c Release --project src/diskinv -- scan [--verify] E:\` |
| Base | `~/Library/Application Support/DiskInventory/` | `%LOCALAPPDATA%\DiskInventory\` |

Sans certificat de signature, SmartScreen avertit à la première installation Windows
(« Informations complémentaires » → « Exécuter quand même »).

Un disque exFAT ou FAT32 est reconnu comme le même sur Mac et PC. Un disque NTFS scanné des deux
côtés apparaît deux fois (et compte à tort comme deux copies).

Les textes anglais sont dans `mac/assets/en.lproj/`, partagés avec Windows ; ceux propres à
Windows dans `windows/assets/en.strings`.

Ignorés : `.DS_Store`, `._*`, Spotlight, corbeilles, Time Machine, vignettes Photos, liens
symboliques. Les fichiers vides n'entrent pas dans les comparaisons.

## Publier une version

Sur GitHub : Releases → « Draft a new release » → créer le tag `X.Y.Z` (sans `v`), rédiger la
description, publier. GitHub Actions teste et compile les deux apps, puis attache le zip Mac
(Apple Silicon et Intel, signé et notarisé) et l'installeur Windows à la release. Les apps
installées affichent ensuite la description au lancement, avec un bouton pour mettre à jour.

Une seule fois :

1. Créer le certificat : Xcode → Settings → Accounts → Manage Certificates → « + » →
   Developer ID Application.
2. L'exporter en `.p12` : Trousseaux d'accès → Mes certificats → clic droit → Exporter.
3. Créer un mot de passe d'application sur account.apple.com.
4. `./scripts/setup-secrets.sh chemin/vers/certificat.p12`, puis supprimer le `.p12`.

Windows (facultatif) : secrets `WINDOWS_PFX` (certificat de signature en base64) et
`WINDOWS_PFX_PASSWORD`. Une app signée n'accepte ensuite que des mises à jour signées pareil.

## Rapports de crash

Au lancement suivant un crash (lu dans les rapports macOS ou le journal Windows), l’app affiche la pile d’appels et propose de l’envoyer au
développeur (`https://grafana.julsql.fr/crash-report`, alerte mail Grafana).
