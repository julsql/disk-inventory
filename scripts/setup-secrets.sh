#!/usr/bin/env bash
# Enregistre dans GitHub les secrets de signature : ./scripts/setup-secrets.sh certificat.p12
set -euo pipefail

p12="${1:?usage : $0 certificat.p12}"
[[ -f "$p12" ]] || { echo "Fichier introuvable : $p12" >&2; exit 1; }

read -rsp "Mot de passe du .p12 : " p12_password; echo
read -rp "Identifiant Apple (e-mail) : " apple_id
read -rp "Team ID (developer.apple.com > Membership) : " team_id
read -rsp "Mot de passe d'application : " app_password; echo

secret() { env -u GITHUB_TOKEN gh secret set "$1" --repo julsql/disk-inventory; }
base64 -i "$p12" | secret DEVELOPER_ID_P12
printf '%s' "$p12_password" | secret DEVELOPER_ID_P12_PASSWORD
printf '%s' "$apple_id" | secret APPLE_ID
printf '%s' "$team_id" | secret APPLE_TEAM_ID
printf '%s' "$app_password" | secret APPLE_APP_PASSWORD
