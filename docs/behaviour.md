# How the inventory behaves

## Scanning

- Ignored: `.DS_Store`, `._*`, Spotlight and system folders, trashes, Time Machine backups, Photos
  thumbnails, symbolic links. Empty files are left out of comparisons.
- A folder of the Mac can be scanned like a disk ("Scan a folder of this Mac…"). Folders of the same
  Mac do not count as copies of each other; the home folder's Library and the files left in iCloud
  are ignored.
- An exFAT or FAT32 disk is recognised as the same one on Mac and PC. An NTFS disk scanned on both
  appears twice, and wrongly counts as two copies.

## Copying

"Copy to…" reads the copy back and compares it by SHA-256, resumes where it stopped after a disk was
unplugged, and lists the files that could not be copied ("Copies" and "Problems" views). Only
inventoried files are copied.

## Duplicates and deletion

The view lists folders with identical content, folders whose every file also exists elsewhere, then
single files. By default only the copies on the same disk count; copies across disks can be added.

Moving a copy to the trash is refused if the folder changed since the scan, or if one of its files has
no other verified copy on a connected disk. A disk's root is never deleted.

## Crash reports

At the launch following a crash (read from the macOS reports or the Windows event log), the app shows
the call stack and offers to send it to the developer. Nothing is sent without your agreement.
