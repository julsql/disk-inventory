# Inventaire des disques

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

- App : télécharger le zip de la dernière release, ou `./scripts/build-app.sh --install`
- Terminal : `swift run -c release diskinv scan [--verify] "/Volumes/MonDisque"`
- Tests : `swift test`
- Partage : boutons Exporter / Importer / AirDrop (fichier `.inventaire`, une base SQLite). Il
  contient les chemins et les coordonnées GPS des photos.
- Base : `~/Library/Application Support/DiskInventory/inventory.sqlite`

Ignorés : `.DS_Store`, `._*`, Spotlight, corbeilles, Time Machine, vignettes Photos, liens
symboliques. Les fichiers vides n'entrent pas dans les comparaisons.

## Publier une version

Sur GitHub : Releases → « Draft a new release » → créer le tag `X.Y.Z` (sans `v`), rédiger la
description, publier. GitHub Actions teste, compile (Apple Silicon et Intel), signe, notarise et
attache l'app à la release. Les apps installées affichent ensuite la description au lancement,
avec un bouton pour mettre à jour.

Une seule fois :

1. Créer le certificat : Xcode → Settings → Accounts → Manage Certificates → « + » →
   Developer ID Application.
2. L'exporter en `.p12` : Trousseaux d'accès → Mes certificats → clic droit → Exporter.
3. Créer un mot de passe d'application sur account.apple.com.
4. `./scripts/setup-secrets.sh chemin/vers/certificat.p12`, puis supprimer le `.p12`.

## Rapports de crash

Au lancement suivant un crash, l’app affiche la pile d’appels et propose de l’envoyer au
développeur (`https://grafana.julsql.fr/crash-report`, alerte mail Grafana).
