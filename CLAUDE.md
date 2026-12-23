# Disk Inventory

Monorepo : `mac/` (Swift, SwiftUI) et `windows/` (C#, WPF). Même app, même schéma SQLite.

## Règles

- Toute feature (ajout, changement de comportement, correctif) est faite dans les deux apps,
  `mac/` et `windows/`, dans le même changement.
- La logique va dans `DiskCore` (les deux côtés), avec des tests unitaires équivalents.
- Les textes sont en français dans le code ; la traduction anglaise est dans
  `mac/assets/en.lproj/Localizable.strings` (partagée), ou `windows/assets/en.strings` pour les
  textes propres à Windows.
