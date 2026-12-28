# Releasing

## Publish a version

On every pull request and push to `main`, CI runs the tests and builds both apps, and starts the
Windows app to render each view.

To publish a version, on GitHub: Releases → "Draft a new release" → create the tag `X.Y.Z` (without
`v`), write the description, publish. GitHub Actions tests and builds both apps, then attaches the
Mac zip (Apple Silicon and Intel, signed and notarised) and the Windows installer to the release.
Installed apps then show the description at launch, with a button to update.

One-time setup:

1. Create the certificate: Xcode → Settings → Accounts → Manage Certificates → "+" →
   Developer ID Application.
2. Export it as `.p12`: Keychain Access → My Certificates → right click → Export.
3. Create an app-specific password on account.apple.com.
4. From `mac/`, run `./scripts/setup-secrets.sh path/to/certificate.p12`, then delete the `.p12`.

Windows (optional): `WINDOWS_PFX` (base64 signing certificate) and `WINDOWS_PFX_PASSWORD` secrets.
A signed app then only accepts updates signed the same way.

## Translations

The texts are written in French in the code. The English texts are in `mac/assets/en.lproj/`, shared
with Windows; the ones specific to Windows are in `windows/assets/en.strings`.
