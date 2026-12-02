# Android signing

Android rejects an in-app update when the new APK is signed with a different
certificate than the installed app. Signing keys therefore must never be
generated per run, committed to the repository, or stored in an expiring Actions
cache.

## Required repository secrets

Add these under **Settings → Secrets and variables → Actions**:

| Secret | Value |
| --- | --- |
| `ANDROID_KEYSTORE_BASE64` | Base64 of the release `.keystore` file |
| `ANDROID_KEYSTORE_PASSWORD` | Store password |
| `ANDROID_KEY_ALIAS` | Key alias |
| `ANDROID_KEY_PASSWORD` | Key password |
| `ANDROID_CERT_SHA256` *(optional)* | Expected APK certificate SHA-256; CI rejects a different certificate |

Generate the key once, outside the repository:

```bash
keytool -genkeypair \
  -keystore android-release.keystore \
  -storepass 'CHANGE_ME' \
  -keypass 'CHANGE_ME' \
  -alias songrequest \
  -keyalg RSA -keysize 4096 -validity 10000 \
  -dname "CN=SongRequest, OU=Mobile, O=CodeRebelsAlliance, C=DE"

base64 -w0 android-release.keystore > android-release.keystore.b64
```

Then set the secrets with `gh secret set` or through the repository settings.
Keep `android-release.keystore` outside the repository and backed up securely;
losing it means an installed app cannot receive an in-place update signed by the
same key.

## CI behaviour

- `pull_request` builds without secrets use a temporary debug key; those APKs
  are validation artifacts and are never published as releases.
- Pushes and manual release builds **require** the release secrets. If they are
  missing, the job fails before a release can be created instead of silently
  rotating the signing key.
- The built APK is always checked with `apksigner`; when `ANDROID_CERT_SHA256`
  is set, the certificate must match exactly.

Existing installs signed with an older CI-generated key may need one manual
install (uninstall first if Android refuses). After that, all releases signed
with the same key update in place.
